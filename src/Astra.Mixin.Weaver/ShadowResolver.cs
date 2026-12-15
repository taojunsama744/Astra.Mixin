using Mono.Cecil;

namespace Astra.Mixin.Weaver;

// Low three bits of FieldAttributes and MethodAttributes (ECMA-335 II.23.1).
public enum MemberVisibility { Private = 1, PrivateProtected, Internal, Protected, ProtectedInternal, Public }
public enum ShadowSearch { Declared, Hierarchy, Exact }

/// <summary>The mixin target stays fixed. This describes the original declaration actually referenced by the copied IL.</summary>
public sealed record ShadowBinding(string PrimaryName, string[] Aliases, string? Prefix, ShadowSearch Search,
    string DeclaringAssembly, string DeclaringType, int Depth, MemberVisibility Visibility, bool IsVirtual);

internal static partial class Planner
{
    internal static bool CanAccess(MemberVisibility access, bool sameAssembly, int depth) => access switch
    {
        MemberVisibility.Private => depth == 0,
        MemberVisibility.Internal or MemberVisibility.PrivateProtected => sameAssembly,
        MemberVisibility.Public or MemberVisibility.Protected or MemberVisibility.ProtectedInternal => true,
        _ => false
    };

    internal sealed partial class MemberPlan
    {
        private TypeReference BoundType(TypeReference type) =>
            _application.Closed == null ? type : GenericTypes.Substitute(type, _application.Arguments, []);

        private string BoundSignature(MethodDefinition method) => _application.Closed == null ? method.FullName :
            GenericTypes.EffectiveCall(GenericTypes.On(method, _application.Closed)).FullName;

        private bool CompatibleMethod(MethodDefinition candidate, MethodDefinition stub) =>
            OrdinaryBody(candidate) && !candidate.HasGenericParameters && !candidate.IsConstructor &&
            candidate.CallingConvention == MethodCallingConvention.Default &&
            Matches(BoundType(candidate.ReturnType), stub.ReturnType) &&
            candidate.Parameters.Count == stub.Parameters.Count &&
            candidate.Parameters.Zip(stub.Parameters).All(pair =>
                Matches(BoundType(pair.First.ParameterType), pair.Second.ParameterType)) &&
            !candidate.CustomAttributes.Any(a =>
                a.AttributeType.FullName == "System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute");

        private (FieldDefinition, ShadowBinding) BindShadowField(FieldDefinition stub, CustomAttribute role) =>
            BindShadow(stub, role, (type, name) => type.Fields.Where(f => f.Name == name && !f.IsLiteral &&
                f.IsStatic == stub.IsStatic && Matches(BoundType(f.FieldType), stub.FieldType)));

        private (MethodDefinition, ShadowBinding) BindShadowMethod(MethodDefinition stub, CustomAttribute role) =>
            BindShadow(stub, role, (type, name) => type.Methods.Where(m => m.Name == name &&
                m.IsStatic == stub.IsStatic && CompatibleMethod(m, stub)));

        private (T, ShadowBinding) BindShadow<T>(MemberReference stub, CustomAttribute role,
            Func<TypeDefinition, string, IEnumerable<T>> matches) where T : MemberReference
        {
            MixinException Invalid(string message) => Error("AM270", stub, message);
            string primary = BoundName(stub, role, "AM171");
            string? prefix = Option<string>(role, "Prefix");
            if (Has(role, "Prefix"))
            {
                if (stub is not MethodDefinition || role.ConstructorArguments[0].Value != null ||
                    string.IsNullOrWhiteSpace(prefix) || !primary.StartsWith(prefix, StringComparison.Ordinal))
                    throw Invalid("Prefix must match a method stub and cannot be combined with a primary name.");
                primary = primary[prefix.Length..];
                if (string.IsNullOrWhiteSpace(primary)) throw Invalid("Prefix consumes the entire method name.");
            }
            var names = new HashSet<string>(StringComparer.Ordinal) { primary };
            var aliases = new List<string>();
            if (Has(role, "Aliases"))
            {
                var values = Option<CustomAttributeArgument[]>(role, "Aliases") ??
                    throw Invalid("Aliases must be an array of distinct non-empty names.");
                foreach (var arg in values)
                {
                    if (arg.Value is not string value || string.IsNullOrWhiteSpace(value) || !names.Add(value))
                        throw Invalid("Use distinct, non-empty primary and alias names.");
                    aliases.Add(value);
                }
            }

            var owner = Option<TypeReference>(role, "DeclaringType");
            bool inherited = Option<bool>(role, "SearchBaseTypes");
            if (Has(role, "DeclaringType") && (inherited || owner == null || owner is TypeSpecification))
                throw Invalid("Choose either SearchBaseTypes or a concrete DeclaringType.");
            if (_application.Closed != null && (owner != null || inherited))
                throw Error("AM333", stub, "Closed targets require a directly declared shadow.");
            var search = owner != null ? ShadowSearch.Exact : inherited ? ShadowSearch.Hierarchy : ShadowSearch.Declared;

            // Name order takes precedence over depth. Stop at the nearest matching declaration,
            // even if CLR access rules prevent a call. Never bypass it by trying an alias.
            foreach (string name in aliases.Prepend(primary))
            {
                foreach (var (type, depth) in ShadowClasses(stub, search, owner))
                {
                    var found = matches(type, name).Take(2).ToArray();
                    if (found.Length == 0) continue;
                    if (found.Length != 1) throw Error("AM171", stub, $"Ambiguous declaration '{type.FullName}::{name}'.");
                    var member = found[0];
                    var visibility = member switch
                    {
                        FieldDefinition field => (MemberVisibility)(field.Attributes & FieldAttributes.FieldAccessMask),
                        MethodDefinition method => (MemberVisibility)(method.Attributes & MethodAttributes.MemberAccessMask),
                        _ => throw Invalid("Expected a field or method.")
                    };
                    if (!CanAccess(visibility, type.Module.Assembly == _target.Module.Assembly, depth))
                        throw Error("AM271", stub, $"Cannot access {visibility} member '{member.FullName}' from " +
                            $"'{_target.FullName}' in '{Scope(_target)}'. Choose an accessible declaration.");
                    return (member, new(primary, aliases.ToArray(), prefix, search, Scope(type),
                        _application.Closed?.FullName ?? type.FullName, depth, visibility, member is MethodDefinition { IsVirtual: true }));
                }
            }
            throw Error("AM171", stub, $"No compatible {search} declaration for " +
                $"'{string.Join("', '", aliases.Prepend(primary))}'. Check the exact signature and staticness.");
        }

        private IEnumerable<(TypeDefinition Type, int Depth)> ShadowClasses(MemberReference stub,
            ShadowSearch search, TypeReference? owner)
        {
            var seen = new HashSet<TypeDefinition>();
            var current = _target;
            for (int depth = 0; ; depth++)
            {
                if (!seen.Add(current)) throw Error("AM270", stub, "Cyclic host inheritance.");
                if (owner == null || Matches(current, owner))
                {
                    yield return (current, depth);
                    if (search != ShadowSearch.Hierarchy) yield break;
                }
                var parent = current.BaseType;
                if (parent == null || AssemblyGraph.IsFramework(Scope(parent))) break;
                if (parent is TypeSpecification || parent.Resolve() is not { } next ||
                    next.HasGenericParameters || next.IsInterface || next.IsValueType)
                    throw Error("AM270", stub, $"Unsupported base class '{parent.FullName}'. Use a non-generic host hierarchy.");
                if (next.Module.Assembly != _target.Module.Assembly)
                    for (var level = next; level != null; level = level.DeclaringType)
                        if (!level.IsPublic && !level.IsNestedPublic)
                            throw Error("AM271", stub, $"Base class '{next.FullName}' is not public across assemblies.");
                current = next;
            }
            if (owner != null)
                throw Error("AM270", stub, $"'{owner.FullName}' is not a class in this host hierarchy.");
        }
    }
}
