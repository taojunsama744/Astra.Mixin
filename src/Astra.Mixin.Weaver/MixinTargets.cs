using Mono.Cecil;

namespace Astra.Mixin.Weaver;

/// <summary>One concrete application of a mixin class, including optional methods that did not bind.</summary>
public sealed record MixinTargetReport(string Mod, string Id, string MixinType, string TargetAssembly, string TargetType);

internal static partial class Planner
{
    internal static TypeReference[] DeclaredTargets(CustomAttribute marker)
    {
        var args = marker.ConstructorArguments;
        if (args.Count is < 1 or > 2 || args[0].Value is not TypeReference first ||
            args.Count == 2 && args[1].Value is not CustomAttributeArgument[])
            throw new MixinException("AM310", "Mixin requires a non-null first class and a valid target list.");
        var targets = new List<TypeReference> { first };
        if (args.Count == 2)
            foreach (var item in (CustomAttributeArgument[])args[1].Value)
                targets.Add(item.Value as TypeReference ?? throw new MixinException("AM310", "Null mixin target."));
        if (targets.Any(t => t is TypeSpecification and not GenericInstanceType || t.Scope == null))
            throw new MixinException("AM113", "Mixin targets must be ordinary or closed generic host classes.");
        return targets.ToArray();
    }

    private static TargetClass[] ResolveTargets(AssemblyGraph graph, CustomAttribute marker, string owner,
        string id, TypeDefinition source, PlanningSession session)
    {
        var classes = new List<TargetClass>();
        var seen = new HashSet<(string, string)>();
        var side = (MixinSide)Option<int>(marker, nameof(MixinAttribute.Side));
        if (Is<OptionalMixinAttribute>(marker))
        {
            if (marker.ConstructorArguments is not [{ Value: string assembly }, { Value: string typeName }] ||
                !OptionalTargetName.Valid(assembly, typeName))
                throw new MixinException("AM310", $"{owner}: use OptionalMixin(\"Game.Content\", \"Game.Garden\") without paths or file extensions.");
            // Names refer to deployed metadata, never a path or an unrelated plugin DLL.
            graph.Hosts.TryGetValue(assembly, out var hostAssembly);
            var targetName = typeName.Replace('+', '/');
            var optional = hostAssembly?.MainModule.GetType(targetName);
            var choice = new MixinCandidate(Scope(source), id, source.FullName,
                hostAssembly?.Name.Name ?? assembly, targetName);
            if (!session.Allows(choice, side, missingOptional: optional == null)) return [];
            if (optional == null || optional.IsInterface || optional.IsValueType || optional.HasGenericParameters ||
                optional.DeclaringType?.HasGenericParameters == true)
                throw new MixinException("AM113", $"{owner}: '{typeName}' must be a non-generic host class.");
            return [new TargetClass(optional, null)];
        }
        foreach (var requested in DeclaredTargets(marker).OrderBy(Scope, StringComparer.Ordinal)
            .ThenBy(t => t.FullName, StringComparer.Ordinal))
        {
            string name = $"[{Scope(requested)}]{requested.FullName}";
            if (!seen.Add((Scope(requested), requested.FullName)))
                throw new MixinException("AM310", $"{owner}: repeated mixin target '{name}'.");
            var candidate = new MixinCandidate(Scope(source), id, source.FullName, Scope(requested), requested.FullName);
            if (!session.Allows(candidate, side)) continue;
            if (!graph.Hosts.TryGetValue(Scope(requested), out var host) ||
                host.MainModule.GetType(requested.GetElementType().FullName) is not { } target)
                throw new MixinException("AM112", $"{owner}: target '{name}' not found in the host graph.");
            if (target.IsValueType || target.IsInterface || target.DeclaringType?.HasGenericParameters == true)
                throw new MixinException("AM113", $"{owner}: '{name}' must be a class with a non-generic enclosing type.");
            var args = requested is GenericInstanceType closed ? closed.GenericArguments.ToArray() : [];
            if (args.Length != target.GenericParameters.Count)
                throw new MixinException("AM330", $"{owner}: specify all type arguments for '{name}'.");
            classes.Add(new TargetClass(target, args.Length == 0 ? null : GenericTypes.Close(target, args)));
        }
        return classes.ToArray();
    }

    // A shared handler can take a common CLR reference type without introducing a cast.
    // Preserve the exact receiver contract of single-class handlers.
    private static bool MatchesReceiver(MethodDefinition handler, TypeReference receiver, TypeReference target)
    {
        if (Matches(receiver, target)) return true;
        var marker = handler.DeclaringType.CustomAttributes.FirstOrDefault(Is<MixinAttribute>);
        if (marker?.ConstructorArguments.Count != 2 || marker.ConstructorArguments[1].Value is not CustomAttributeArgument[] { Length: > 0 } ||
            receiver is TypeSpecification || receiver.IsValueType) return false;
        var pending = new Stack<TypeReference>();
        pending.Push(target);
        var seen = new HashSet<TypeDefinition>();
        while (pending.TryPop(out var current))
        {
            if (current is TypeSpecification and not GenericInstanceType) continue;
            if (Matches(receiver, current)) return true;
            if (current.Resolve() is not { } type || !seen.Add(type)) continue;
            if (type.BaseType != null) pending.Push(type.BaseType);
            foreach (var contract in type.Interfaces) pending.Push(contract.InterfaceType);
        }
        return false;
    }
}
