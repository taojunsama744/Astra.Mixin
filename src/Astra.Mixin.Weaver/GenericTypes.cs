using Mono.Cecil;

namespace Astra.Mixin.Weaver;

internal sealed record TargetClass(TypeDefinition Definition, GenericInstanceType? Closed)
{
    public TypeReference Receiver => Closed ?? (TypeReference)Definition;
    public string Name => Receiver.FullName;
    public TypeReference[] Arguments { get; } = Closed?.GenericArguments.ToArray() ?? [];
}

// A MemberRef on Box<int> still has the formal signature !0 Read(!0).
// Only stack analysis uses int Read(int). Never write that back to the call operand.
internal static class GenericTypes
{
    public static TypeReference Substitute(TypeReference type, TypeReference[] owner, TypeReference[] method)
    {
        TypeReference Map(TypeReference t) => Substitute(t, owner, method);
        if (type is GenericParameter p)
        {
            var arguments = p.Type == GenericParameterType.Method ? method : owner;
            return p.Position < arguments.Length ? arguments[p.Position] : p;
        }
        if (!type.ContainsGenericParameter) return type;
        return type switch
        {
            GenericInstanceType g => Instance(g.ElementType, g.GenericArguments.Select(Map)),
            ArrayType a when a.IsVector => new ArrayType(Map(a.ElementType)),
            ArrayType a => new ArrayType(Map(a.ElementType), a.Rank),
            ByReferenceType r => new ByReferenceType(Map(r.ElementType)),
            _ => throw new MixinException("AM333", $"Unsupported open CLR type '{type.FullName}'.")
        };
    }

    private static GenericInstanceType Instance(TypeReference definition, IEnumerable<TypeReference> args)
    {
        var result = new GenericInstanceType(definition);
        foreach (var arg in args) result.GenericArguments.Add(arg);
        return result;
    }

    public static GenericInstanceType Close(TypeDefinition type, TypeReference[] args)
    {
        var imported = args.Select(a => Import(type.Module, a)).ToArray();
        CheckConstraints(type.GenericParameters, imported, imported, []);
        return Instance(type, imported);
    }

    // Resolve argument identities through the same metadata graph as the host.
    // Attribute-serialized System.Type values can lack the valuetype bit.
    public static TypeReference Import(ModuleDefinition module, TypeReference argument)
    {
        if (argument is ArrayType a && a.IsVector) return new ArrayType(Import(module, a.ElementType));
        if (argument is TypeSpecification and not GenericInstanceType || argument.ContainsGenericParameter ||
            argument is GenericParameter || argument.FullName is "System.Void" or "System.TypedReference" ||
            argument.Resolve() is not { } definition || definition.CustomAttributes.Any(a =>
                a.AttributeType.FullName == "System.Runtime.CompilerServices.IsByRefLikeAttribute"))
            throw new MixinException("AM330", $"Expected a closed CLR type argument, got '{argument.FullName}'.");
        if (definition.Module != module)
            for (var level = definition; level != null; level = level.DeclaringType)
                if (!level.IsPublic && !level.IsNestedPublic)
                    throw new MixinException("AM330", $"Type argument '{argument.FullName}' is not visible from the host.");
        var source = argument.GetElementType();
        var element = definition.Module == module ? definition :
            module.ImportReference(definition.IsValueType == source.IsValueType ? source : definition);
        if (argument is GenericInstanceType g && g.GenericArguments.Count == definition.GenericParameters.Count)
        {
            var args = g.GenericArguments.Select(t => Import(module, t)).ToArray();
            CheckConstraints(definition.GenericParameters, args, args, []);
            return Instance(element, args);
        }
        if (definition.HasGenericParameters || argument is GenericInstanceType)
            throw new MixinException("AM330", $"Open generic argument '{argument.FullName}' is unsupported.");
        return element;
    }

    public static void CheckConstraints(IList<GenericParameter> parameters, TypeReference[] args,
        TypeReference[] owner, TypeReference[] method)
    {
        foreach (var p in parameters)
        {
            var arg = args[p.Position];
            var definition = arg.Resolve();
            bool value = arg is not ArrayType && definition.IsValueType;
            if (p.HasReferenceTypeConstraint && value ||
                p.HasNotNullableValueTypeConstraint && (!value || definition.FullName == "System.Nullable`1") ||
                p.HasDefaultConstructorConstraint && !value && (arg is ArrayType || definition.IsAbstract ||
                    !definition.Methods.Any(m => m.IsConstructor && m.IsPublic && !m.IsStatic && !m.HasParameters)) ||
                p.Constraints.Any(c => !Assignable(arg, Substitute(c.ConstraintType, owner, method))))
                throw new MixinException("AM332", $"'{arg.FullName}' does not satisfy the constraints on '{p.Name}' of '{p.Owner}'.");
        }
    }

    private static bool Assignable(TypeReference argument, TypeReference constraint)
    {
        var pending = new Stack<TypeReference>();
        pending.Push(argument);
        var seen = new HashSet<string>();
        while (pending.TryPop(out var current))
        {
            if (Planner.Matches(current, constraint) || constraint.FullName == "System.Object") return true;
            if (!seen.Add(TargetFingerprint.TypeName(current))) continue;
            if (current is ArrayType)
            {
                if (constraint.FullName == "System.Array") return true;
                continue;
            }
            var definition = current.Resolve();
            var args = current is GenericInstanceType g ? g.GenericArguments.ToArray() : [];
            if (definition.BaseType != null) pending.Push(Substitute(definition.BaseType, args, []));
            foreach (var item in definition.Interfaces) pending.Push(Substitute(item.InterfaceType, args, []));
        }
        return false;
    }

    public static MethodReference On(MethodReference method, TypeReference declaringType)
    {
        var reference = new MethodReference(method.Name, method.ReturnType, declaringType)
        {
            HasThis = method.HasThis,
            ExplicitThis = method.ExplicitThis,
            CallingConvention = method.CallingConvention
        };
        foreach (var p in method.GenericParameters) reference.GenericParameters.Add(new GenericParameter(p.Name, reference));
        foreach (var p in method.Parameters) reference.Parameters.Add(new ParameterDefinition(p.ParameterType));
        return reference;
    }

    public static TypeReference FieldType(FieldReference field) => field.DeclaringType is GenericInstanceType owner
        ? Substitute(field.FieldType, owner.GenericArguments.ToArray(), []) : field.FieldType;

    public static string Describe(MemberReference member)
    {
        if (member is not MethodReference call) return member.FullName;
        var view = EffectiveCall(call);
        if (call is GenericInstanceMethod spec)
            view.Name += "<" + string.Join(",", spec.GenericArguments.Select(t => t.FullName)) + ">";
        return view.FullName;
    }

    public static MethodReference EffectiveCall(MethodReference call)
    {
        var owner = call.DeclaringType is GenericInstanceType g ? g.GenericArguments.ToArray() : [];
        var method = call is GenericInstanceMethod spec ? spec.GenericArguments.ToArray() : [];
        if (owner.Length == 0 && method.Length == 0) return call;
        var view = new MethodReference(call.Name, Substitute(call.ReturnType, owner, method), call.DeclaringType)
        {
            HasThis = call.HasThis,
            ExplicitThis = call.ExplicitThis,
            CallingConvention = call.CallingConvention & ~MethodCallingConvention.Generic
        };
        foreach (var p in call.Parameters)
            view.Parameters.Add(new ParameterDefinition(Substitute(p.ParameterType, owner, method)));
        return view;
    }
}
