using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

public enum ConstructorKind { Root, Delegating, Static }

/// <summary>A field store in execution order. The hash represents its template initializer body.</summary>
public sealed record InitializerReport(string Mod, string Id, int Priority, string Field, string BodySha256);

/// <summary>Original constructor and chain edge, with the field stores to insert on entry.</summary>
public sealed record ConstructorReport(string TargetAssembly, string TargetType, string Method, ConstructorKind Kind,
    string? Calls, bool Synthesized, bool BeforeFieldInit, string BodySha256, InitializerReport[] Initializers);

internal static partial class Planner
{
    internal sealed class LifecyclePlan
    {
        private readonly Dictionary<TypeDefinition, MethodDefinition> _created = [];
        private readonly List<(MethodDefinition Method, Initializer[] Initializers)> _edits = [];
        public List<ConstructorReport> Reports { get; } = [];

        private static MixinException Invalid(MemberReference member, string why) =>
            new("AM192", $"{member.FullName}: {why}");

        public MethodDefinition Static(TypeDefinition type)
        {
            if (_created.TryGetValue(type, out var generated)) return generated;
            var candidates = type.Methods.Where(m => m.Name == Constructors.Static).ToArray();
            if (candidates.Length != 0)
            {
                if (candidates is not [{ IsConstructor: true, IsStatic: true, HasParameters: false } existing] ||
                    !Valid(existing))
                    throw Invalid(type, "Expected one parameterless managed static constructor.");
                return existing;
            }
            // Keep this detached until the entire graph passes validation. Multiple
            // selectors and initializers share the same original ret and fingerprint.
            var method = new MethodDefinition(Constructors.Static, MethodAttributes.Private | MethodAttributes.Static |
                MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, type.Module.TypeSystem.Void)
                { DeclaringType = type };
            method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            _created.Add(type, method);
            return method;
        }

        private static bool Valid(MethodDefinition method) =>
            method.IsConstructor && method.HasBody && method.Body.Instructions.Count != 0 &&
            !method.HasGenericParameters && !method.IsPInvokeImpl && method.IsStatic != method.HasThis &&
            method.ReturnType.MetadataType == MetadataType.Void &&
            method.CallingConvention == MethodCallingConvention.Default;

        public void Prepare(List<MemberPlan> merges, Hook[] hooks, AuditCollector? audit, ResolvedProfile? profile)
        {
            var initializers = merges.SelectMany(m => m.Initializers)
                .OrderByDescending(i => i.Owner.Priority)
                .ThenBy(i => profile?.Rank(Scope(i.Owner.Source)) ?? 0)
                .ThenBy(i => i.Owner.Id, StringComparer.Ordinal)
                .ToLookup(i => (Target: i.Owner.Target, i.Constructor.IsStatic));
            var affected = initializers.Select(g => g.Key).Union(hooks.Where(h => h.Target.IsConstructor)
                .Select(h => (Target: h.Target.DeclaringType, h.Target.IsStatic)))
                .OrderBy(k => Scope(k.Target), StringComparer.Ordinal)
                .ThenBy(k => k.Target.FullName, StringComparer.Ordinal).ThenBy(k => k.IsStatic);
            foreach (var key in affected)
            {
                try
                {
                    var steps = initializers[key].ToArray();
                    if (key.IsStatic) Add(Static(key.Target), ConstructorKind.Static, null, steps);
                    else PlanInstances(key.Target, steps);
                }
                catch (MixinException e) when (audit != null) { audit.Error(e); }
            }
        }

        private void PlanInstances(TypeDefinition type, Initializer[] steps)
        {
            var constructors = type.Methods.Where(m => m.Name == Constructors.Instance)
                .OrderBy(m => m.FullName, StringComparer.Ordinal).ToArray();
            if (constructors.Length == 0 || type.BaseType == null)
                throw Invalid(type, "No instance constructor with a direct base type.");
            var calls = new Dictionary<MethodDefinition, MethodReference>();
            var delegates = new Dictionary<MethodDefinition, MethodDefinition>();
            foreach (var method in constructors)
            {
                if (!Valid(method) || method.IsStatic)
                    throw Invalid(method, "Expected a managed instance constructor.");
                // 'newobj' creates another object and is never a this(...) chain edge.
                var edges = method.Body.Instructions.Where(i => i.OpCode.Code == Code.Call)
                    .Select(i => i.Operand).OfType<MethodReference>()
                    .Where(m => m.Name == Constructors.Instance && m.HasThis &&
                        (Matches(m.DeclaringType, type) || Matches(m.DeclaringType, type.BaseType))).ToArray();
                if (edges.Length != 1)
                    throw Invalid(method, $"Expected one this(...) or base(...) call, found {edges.Length}.");
                var call = edges[0];
                calls.Add(method, call);
                if (!Matches(call.DeclaringType, type)) continue;
                if (call.Resolve() is not { } sibling || !constructors.Contains(sibling))
                    throw Invalid(method, $"Cannot resolve delegated constructor '{call.FullName}'.");
                delegates.Add(method, sibling);
            }
            foreach (var method in constructors)
            {
                var seen = new HashSet<MethodDefinition>();
                var next = method;
                while (delegates.TryGetValue(next, out var destination))
                {
                    if (!seen.Add(next)) throw Invalid(method, "Cycle in this(...) chain.");
                    next = destination;
                }
            }
            foreach (var method in constructors)
            {
                bool redirect = delegates.ContainsKey(method);
                Add(method, redirect ? ConstructorKind.Delegating : ConstructorKind.Root,
                    calls[method].FullName, redirect ? [] : steps);
            }
        }

        private void Add(MethodDefinition method, ConstructorKind kind, string? calls, Initializer[] steps)
        {
            var type = method.DeclaringType;
            Reports.Add(new(Scope(type), type.FullName, method.FullName, kind, calls,
                _created.GetValueOrDefault(type) == method, method.IsStatic && type.IsBeforeFieldInit,
                TargetFingerprint.Capture(method, []).BodySha256, steps.SelectMany(i => i.Fields).ToArray()));
            if (method.IsStatic || steps.Length != 0) _edits.Add((method, steps));
        }

        public void Apply()
        {
            foreach (var (method, steps) in _edits)
            {
                if (method.IsStatic)
                {
                    var type = method.DeclaringType;
                    if (_created.ContainsKey(type)) type.Methods.Add(method);
                    type.IsBeforeFieldInit = false;
                }
                var first = method.Body.Instructions[0];
                var il = method.Body.GetILProcessor();
                foreach (var step in steps) step.Owner.EmitInitializer(step, il, first);
            }
        }
    }
}
