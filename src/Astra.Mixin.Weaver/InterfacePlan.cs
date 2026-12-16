using System.Text.Json.Serialization;
using Mono.Cecil;

namespace Astra.Mixin.Weaver;

/// <summary>One interface method and the private method that implements it in the output.</summary>
public sealed record InterfaceSlot(string Method, string Implementation);

public sealed record InterfaceReport(string Mod, string Id, string TargetAssembly, string TargetType,
    string ContractAssembly, string Contract, InterfaceSlot[] Slots)
{
    [JsonRequired] public string? Prefix { get; init; }
}

internal static partial class Planner
{
    internal sealed partial class MemberPlan
    {
        private readonly List<TypeDefinition> _contracts = [];
        private readonly Dictionary<TypeDefinition, string?> _prefixes = [];
        private readonly Dictionary<MethodDefinition, List<MethodDefinition>> _slots = [];
        public IEnumerable<TypeDefinition> Contracts => _contracts;
        public List<InterfaceReport> Interfaces { get; } = [];

        // Use the compiler's MethodImpl records for explicit implementations first.
        // Implicit implementations are ordinary public instance methods, including
        // accessors, with an exact signature. Never bind by name alone.
        private void BindInterfaces()
        {
            var markers = _source.CustomAttributes.Where(Is<MixinInterfaceAttribute>).ToArray();
            var direct = markers.Where(a => a.ConstructorArguments.Count == 0).ToArray();
            if (_target.IsAbstract && _target.IsSealed || direct.Length != 0 && !_source.HasInterfaces)
                throw Error("AM180", _source, "MixinInterface without a contract requires a C# interface list and a non-static host.");
            if (direct.Length > 1 || direct.Any(a => Has(a, "Prefix")) || direct.Length == 0 && _source.HasInterfaces)
                throw Error("AM274", _source, "Use one parameterless MixinInterface for declared C# interfaces, and a separate contract and Prefix for each soft implementation.");

            var active = new HashSet<TypeDefinition>();
            void Bind(TypeReference reference, string? prefix)
            {
                if (reference is TypeSpecification || reference.Resolve() is not { } contract ||
                    !contract.IsInterface || contract.HasGenericParameters || !contract.IsPublic ||
                    contract.HasFields)
                    throw Error("AM180", _source, $"'{reference.FullName}' must be a public top-level, non-generic interface " +
                        "without fields.");
                if (!active.Add(contract))
                    throw Error("AM180", contract, "Cyclic interface inheritance.");
                if (_prefixes.TryGetValue(contract, out var previous) && previous != prefix)
                    throw Error("AM274", contract, "Inherited interface reached with different prefixes or mixed implementation modes.");
                if (_prefixes.TryAdd(contract, prefix))
                {
                    foreach (var parent in contract.Interfaces) Bind(parent.InterfaceType, prefix);
                    _contracts.Add(contract);
                    foreach (var slot in contract.Methods)
                    {
                        if (!slot.IsPublic || slot.IsStatic || !slot.IsAbstract || !slot.IsVirtual ||
                            slot.HasGenericParameters || slot.CallingConvention != MethodCallingConvention.Default ||
                            slot.IsSpecialName && !slot.IsGetter && !slot.IsSetter && !slot.IsAddOn && !slot.IsRemoveOn ||
                            !SafeType(slot.ReturnType) || slot.Parameters.Any(p => !SafeType(p.ParameterType)))
                            throw Error("AM180", slot, "Expected an abstract instance method, property or event accessor with a by-value signature.");

                        IEnumerable<MethodDefinition> candidates;
                        if (prefix != null)
                        {
                            // Keep the existing Stats_get_Total() convention. Also accept the
                            // compiler-generated get_Stats_Total() for a Stats_Total property.
                            string? accessor = slot.IsSpecialName ? slot.Name.Insert(slot.Name.IndexOf('_') + 1, prefix) : null;
                            candidates = _source.Methods.Where(m => !m.IsVirtual && !m.IsAbstract &&
                                (m.Name == prefix + slot.Name && !m.IsSpecialName ||
                                 m.Name == accessor && m.SemanticsAttributes == slot.SemanticsAttributes));
                        }
                        else
                        {
                            var implemented = _source.Methods.Where(m => m.Overrides.Any(o => o.Resolve() == slot)).ToArray();
                            candidates = (implemented.Length != 0 ? implemented :
                                _source.Methods.Where(m => m.IsPublic && m.Name == slot.Name))
                                .Where(m => m.IsVirtual && m.IsFinal && m.IsNewSlot);
                        }
                        var matches = candidates.Where(m => !m.IsStatic &&
                            !m.HasGenericParameters && m.HasBody && Matches(m.ReturnType, slot.ReturnType) &&
                            ParametersMatch(m, 0, slot.Parameters)).ToArray();
                        if (matches.Length != 1)
                            throw Error("AM181", slot, $"Expected one concrete instance implementation of '{prefix}{slot.Name}' " +
                                $"with the exact contract signature, found {matches.Length}. " +
                                string.Join(", ", matches.Select(m => m.FullName).Order(StringComparer.Ordinal)));
                        if (!_slots.TryGetValue(matches[0], out var declarations))
                            _slots.Add(matches[0], declarations = []);
                        declarations.Add(slot);
                    }
                }
                active.Remove(contract);
            }
            foreach (var implemented in _source.Interfaces) Bind(implemented.InterfaceType, null);
            var roots = new HashSet<TypeDefinition>();
            foreach (var marker in markers.Except(direct))
            {
                string? prefix = Option<string>(marker, "Prefix");
                if (marker.ConstructorArguments is not [{ Value: TypeReference contract }] ||
                    string.IsNullOrWhiteSpace(prefix) || contract is TypeSpecification ||
                    contract.Resolve() is not { } root || !roots.Add(root))
                    throw Error("AM274", _source, "Specify a distinct non-generic interface and a non-empty Prefix.");
                Bind(contract, prefix);
            }

        }

        private void DescribeInterfaces()
        {
            var names = _newMethods.ToDictionary(x => x.Method, x => x.Name);
            var bindings = _slots.SelectMany(entry => entry.Value.Select(slot =>
                (Slot: slot, Name: names[entry.Key]))).ToDictionary(pair => pair.Slot, pair => pair.Name);
            foreach (var contract in _contracts)
                Interfaces.Add(new(Scope(_source), _id, Scope(_target), _target.FullName, Scope(contract), contract.FullName,
                    contract.Methods.Select(m => new InterfaceSlot(m.FullName, bindings[m])).ToArray())
                { Prefix = _prefixes[contract] });
        }
    }
}
