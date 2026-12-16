using Astra.Mixin.Mapping;
using Mono.Cecil;
using System.Runtime.CompilerServices;

namespace Astra.Mixin.Weaver;

internal sealed partial class ReferenceRemapper
{
    private static object? Property(CustomAttribute attr, string key) =>
        attr.Properties.FirstOrDefault(p => p.Name == key).Argument.Value;

    private static void Set(CustomAttribute attr, string key, object value)
    {
        for (int i = 0; i < attr.Properties.Count; i++)
            if (attr.Properties[i].Name == key)
            {
                attr.Properties[i] = new(key, new(attr.Properties[i].Argument.Type, value));
                return;
            }
    }

    private static void Set(CustomAttribute attr, int index, string value) =>
        attr.ConstructorArguments[index] = new(attr.ConstructorArguments[index].Type, value);

    private string[]? Signature(CustomAttribute attr, string key)
    {
        if (!attr.Properties.Any(p => p.Name == key)) return null;
        if (Property(attr, key) is not CustomAttributeArgument[] types || types.Any(p => p.Value is not TypeReference))
            throw Error("AM199", $"{key} must be an array of non-null types.");
        return types.Select(p => Clr((TypeReference)p.Value)).ToArray();
    }

    private string ResolveName(MapType? map, string name, bool field, string[]? parameters = null)
    {
        if (map == null || name is ".ctor" or ".cctor") return name;
        if (field) return map.Fields.SingleOrDefault(f => f.Source == name)?.Target ?? name;
        var group = map.Methods.Where(m => m.Source == name).ToArray();
        if (group.Length == 0) return name;
        var methods = group.Where(m => parameters == null || m.Parameters.SequenceEqual(parameters)).ToArray();
        if (methods.Length != 1 || parameters == null &&
            _destinations[map].Methods.Count(m => m.Name == methods[0].Target) != 1)
            throw Error("AM294", $"Use an exact parameter signature for {map.Source}::{name}. " +
                "Candidates: " + string.Join(", ", group.Select(m => MapDocument.Key(name, m.Parameters))));
        return methods[0].Target;
    }

    private void RewriteSelectors(TypeDefinition type)
    {
        var marker = type.CustomAttributes.FirstOrDefault(Planner.Is<MixinAttribute>);
        MapType?[] roots = marker == null ? [] : Planner.DeclaredTargets(marker).Select(Lookup).ToArray();
        void RewriteRoot(CustomAttribute attr, Action<CustomAttribute, MapType?> apply)
        {
            if (roots.Length <= 1)
            {
                apply(attr, roots.FirstOrDefault());
                return;
            }
            // A single attribute cannot encode two different runtime names.
            foreach (var root in roots.OfType<MapType>())
            {
                var copy = new CustomAttribute(attr.Constructor);
                foreach (var arg in attr.ConstructorArguments) copy.ConstructorArguments.Add(arg);
                foreach (var property in attr.Properties) copy.Properties.Add(property);
                foreach (var field in attr.Fields) copy.Fields.Add(field);
                apply(copy, root);
                _graph.ScopedSelectors[(_destinations[root], attr)] = copy;
            }
        }
        foreach (var field in type.Fields)
            foreach (var attr in field.CustomAttributes.Where(Planner.Is<ShadowAttribute>))
                RewriteRoot(attr, (a, map) => RewriteStub(field, a, map));
        foreach (var method in type.Methods)
            foreach (var attr in method.CustomAttributes)
            {
                var args = attr.ConstructorArguments;
                if (method.IsStatic && (Planner.Is<AccessorAttribute>(attr) || Planner.Is<InvokerAttribute>(attr)) &&
                    args.Count is 1 or 2 && args[^1].Value is string bridge)
                {
                    var owner = Lookup(args.Count == 2 ? args[0].Value as TypeReference : method.Parameters.FirstOrDefault()?.ParameterType);
                    if (owner != null)
                        Set(attr, args.Count - 1, ResolveName(owner, bridge, Planner.Is<AccessorAttribute>(attr),
                            method.Parameters.Skip(args.Count == 2 ? 0 : 1).Select(p => Clr(p.ParameterType)).ToArray()));
                }
                // The generated CLR stub always has a receiver slot, even for static members.
                if (method.IsStatic && method.Parameters.Count > 0 &&
                    attr.AttributeType.FullName == typeof(UnsafeAccessorAttribute).FullName &&
                    Property(attr, "Name") is string label && args[0].Value is int kind &&
                    (UnsafeAccessorKind)kind is UnsafeAccessorKind.Field or UnsafeAccessorKind.Method or
                        UnsafeAccessorKind.StaticField or UnsafeAccessorKind.StaticMethod)
                    Set(attr, "Name", ResolveName(Lookup(method.Parameters[0].ParameterType), label,
                        (UnsafeAccessorKind)kind is UnsafeAccessorKind.Field or UnsafeAccessorKind.StaticField,
                        method.Parameters.Skip(1).Select(p => Clr(p.ParameterType)).ToArray()));
                if (marker == null) continue;
                if (Planner.Is<ShadowAttribute>(attr) || Planner.Is<OverwriteAttribute>(attr) ||
                    Planner.Is<VirtualOverrideAttribute>(attr) || Planner.Is<IntrinsicAttribute>(attr) && args[0].Value is string)
                    RewriteRoot(attr, (a, map) => RewriteStub(method, a, map));
                if (Planner.Is<DefinitionAttribute>(attr) && Property(attr, "Type") is TypeReference ownerType)
                {
                    var source = Lookup(ownerType);
                    if (Property(attr, "Field") is string fieldName)
                        Set(attr, "Field", ResolveName(source, fieldName, true));
                    if (Property(attr, "Method") is string methodName)
                        Set(attr, "Method", ResolveName(source, methodName, false, Signature(attr, "ParameterTypes")));
                }
                if ((Planner.IsPatch(attr) || Planner.Is<AlsoTargetAttribute>(attr)) && args[0].Value is string name)
                    RewriteRoot(attr, (a, map) => Set(a, 0, ResolveName(map, name, false, Signature(a, "ParameterTypes"))));
                if (Planner.Is<InjectAttribute>(attr) || Planner.Is<AlsoAtAttribute>(attr))
                {
                    if (Property(attr, "Member") is string member && args[^1].Value is int at)
                        Set(attr, "Member", ResolveName(Lookup(Property(attr, "Owner") as TypeReference),
                            member, (At)at == At.Field, Signature(attr, "CallParameterTypes")));
                }
                else if (Planner.Is<SliceAttribute>(attr))
                {
                    foreach (string side in new[] { "From", "To" })
                        if (Property(attr, side) is string bound)
                            Set(attr, side, ResolveName(Lookup(Property(attr, side + "Owner") as TypeReference), bound,
                                Property(attr, side + "Kind") is (int)At.Field, Signature(attr, side + "ParameterTypes")));
                }
                else if (Planner.IsPatch(attr) && args.Count >= 3 && args[1].Value is TypeReference declaring &&
                    args[2].Value is string callee)
                {
                    bool isField = args.Count == 4 && args[3].Type.FullName == typeof(FieldAccess).FullName ||
                        Planner.Is<ModifyExpressionValueAttribute>(attr) && Property(attr, "Kind") is (int)At.Field;
                    Set(attr, 2, ResolveName(Lookup(declaring), callee, isField, Signature(attr, "CallParameterTypes")));
                }
            }
    }

    private void RewriteStub(MemberReference stub, CustomAttribute attr, MapType? root)
    {
        var map = Property(attr, "DeclaringType") is TypeReference type ? Lookup(type) : root;
        if (map == null) return;
        string? original = attr.ConstructorArguments[0].Value as string;
        string name = original ?? stub.Name;
        string[]? signature = stub is MethodReference method ? method.Parameters.Select(p => Clr(p.ParameterType)).ToArray() : null;
        string Resolve(string value) => ResolveName(map, value, stub is FieldDefinition, signature);
        string? prefix = Property(attr, "Prefix") as string;
        if (prefix != null)
        {
            if (original != null || stub is not MethodReference || string.IsNullOrWhiteSpace(prefix) ||
                !name.StartsWith(prefix, StringComparison.Ordinal) || name.Length == prefix.Length)
                throw Error("AM270", $"Invalid method prefix on {stub.FullName}.");
            name = name[prefix.Length..];
        }
        string resolved = Resolve(name);
        if (resolved != name)
        {
            if (prefix != null) attr.Properties.Remove(attr.Properties.Single(p => p.Name == "Prefix"));
            Set(attr, 0, resolved);
        }
        if (Property(attr, "Aliases") is CustomAttributeArgument[] aliases)
            Set(attr, "Aliases", aliases.Select(a => a.Value is string alias ?
                new CustomAttributeArgument(a.Type, Resolve(alias)) : a).ToArray());
    }
}
