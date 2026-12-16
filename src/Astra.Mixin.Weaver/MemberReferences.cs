using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    internal sealed partial class MemberPlan
    {
        // Imports are now executed by the host. A plugin's private helpers or
        // InternalsVisibleTo grants do not automatically follow a copied body.
        private void CheckType(TypeReference type, MemberReference source)
        {
            if (Nested(type)) return;
            if (type is GenericParameter) return;
            if (type is FunctionPointerType or PointerType or PinnedType or RequiredModifierType or OptionalModifierType)
                throw Error("AM173", source, $"Unsupported type '{type.FullName}' in a merged body.");
            if (type is GenericInstanceType generic)
                foreach (var arg in generic.GenericArguments) CheckType(arg, source);
            if (type is TypeSpecification spec)
            {
                CheckType(spec.ElementType, source);
                return;
            }
            if (AssemblyGraph.IsFramework(Scope(type))) return;
            var definition = type.Resolve();
            if (definition == null || definition == _source || HasMemberDeclarations(definition))
                throw Error("AM173", source, $"Unresolved type or a reference to a mixin template '{type.FullName}'.");
            for (var owner = definition; owner != null; owner = owner.DeclaringType)
                if (!owner.IsPublic && !owner.IsNestedPublic)
                    throw Error("AM173", source, $"Type '{type.FullName}' is not public in the host context.");
        }

        private void CheckBody(MethodDefinition method)
        {
            foreach (var local in method.Body.Variables) CheckType(local.VariableType, method);
            foreach (var clause in method.Body.ExceptionHandlers)
                if (clause.CatchType != null) CheckType(clause.CatchType, method);
            foreach (var instruction in method.Body.Instructions)
            {
                var code = instruction.OpCode.Code;
                MixinException Invalid(string why) => Error("AM173", method, $"IL_{instruction.Offset:X4}: {why}");
                if (code == Code.Ldftn && DelegateTarget(instruction)) continue;
                if (code is Code.Calli or Code.Jmp or Code.Tail or Code.Localloc or Code.Ldftn or Code.Ldvirtftn)
                    throw Invalid($"Unsupported instruction '{instruction.OpCode}'.");
                if (instruction.Operand is TypeReference type)
                {
                    CheckType(type, method);
                    continue;
                }
                if (instruction.Operand is not MemberReference member) continue;
                if (Nested(member.DeclaringType))
                {
                    if (member is not (FieldDefinition or MethodDefinition))
                        throw Invalid("A nested reference must be a direct member of this template.");
                    continue;
                }
                if (member.DeclaringType == _source)
                {
                    if (member is GenericInstanceMethod generic && code is Code.Call or Code.Callvirt &&
                        generic.ElementMethod is MethodDefinition targetMethod &&
                        (targetMethod.CustomAttributes.Any(Is<UniqueAttribute>) || _automatic && targetMethod.IsPrivate) &&
                        targetMethod.GenericParameters.Count == generic.GenericArguments.Count)
                    {
                        foreach (var arg in generic.GenericArguments)
                        {
                            CheckType(arg, method);
                            if (!HelperType(arg, method))
                                throw Error("AM342", method, $"Invalid helper type argument at IL_{instruction.Offset:X4}.");
                        }
                        continue;
                    }
                    if (member is FieldDefinition field)
                    {
                        if (_fields.TryGetValue(field, out var target) && (target.IsInitOnly || field.IsInitOnly) &&
                            code is not (Code.Ldfld or Code.Ldsfld))
                            throw Error("AM172", method, $"IL_{instruction.Offset:X4}: readonly shadow '{target.FullName}' may only be read.");
                        continue;
                    }
                    if (member is MethodDefinition { IsConstructor: false } called && code is Code.Call or Code.Callvirt)
                    {
                        if (called != method && _replacements.TryGetValue(method, out var replacing) &&
                            _methods.TryGetValue(called, out var destination) && replacing == destination)
                            throw Error("AM186", method, $"IL_{instruction.Offset:X4}: calling '{called.Name}' would re-enter the same " +
                                "Overwrite. Shadow does not preserve a copy of the old body. Use a composable hook instead.");
                        continue;
                    }
                    throw Invalid($"Unexpected reference to '{member.FullName}'. A mixin template cannot be constructed or used as a value.");
                }
                CheckType(member.DeclaringType, method);
                if (member.DeclaringType is GenericInstanceType { ContainsGenericParameter: true } && member.Resolve() == null)
                    throw Error("AM342", method, $"Cannot resolve generic owner of '{member.FullName}'.");
                if (member is GenericInstanceMethod closed)
                    foreach (var arg in closed.GenericArguments) CheckType(arg, method);
                bool platform = AssemblyGraph.IsFramework(Scope(member.DeclaringType));
                switch (member)
                {
                    case MethodReference call:
                        CheckType(call.ReturnType, method);
                        foreach (var p in call.Parameters) CheckType(p.ParameterType, method);
                        if (!platform && call.Resolve()?.IsPublic != true)
                            throw Invalid($"Call to '{member.FullName}' must resolve to a public method.");
                        break;
                    case FieldReference external:
                        CheckType(external.FieldType, method);
                        if (!platform && external.Resolve()?.IsPublic != true)
                            throw Invalid($"Access to '{member.FullName}' must resolve to a public field.");
                        break;
                    default:
                        throw Invalid($"Unsupported member '{member.FullName}'.");
                }
            }
        }
    }
}
