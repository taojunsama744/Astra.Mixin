using Mono.Cecil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    internal sealed partial class MemberPlan
    {
        // A helper owns its own !!n parameters. Never capture the host's !n parameters
        // or leave tokens pointing to the template method in the plugin assembly.
        private readonly Dictionary<GenericParameter, GenericParameter> _parameters = [];

        private void CheckHelper(MethodDefinition method)
        {
            const int allowsRefStruct = 0x20; // CorGenericParamAttr.gpAllowByRefLike, unnamed in Cecil 0.11.6.
            if (_application.Closed != null)
                throw Error("AM333", method, "Use a non-generic Unique helper on a closed target.");
            if (method.IsVirtual || !method.HasBody || method.IsAbstract || IsStateMachine(method) ||
                method.GenericParameters.Any(p => ((int)p.Attributes & allowsRefStruct) != 0) ||
                !HelperType(method.ReturnType, method) || method.Parameters.Any(p => !HelperType(p.ParameterType, method)))
                throw Error("AM342", method, "Use a synchronous, non-virtual Unique helper on an ordinary class. " +
                    "Pass and return ordinary values. By-reference and byref-like signatures are unsupported.");
            foreach (var parameter in method.GenericParameters)
                foreach (var constraint in parameter.Constraints)
                {
                    if (!HelperType(constraint.ConstraintType, method))
                        throw Error("AM342", method, $"Unsupported constraint '{constraint.ConstraintType.FullName}'.");
                    CheckType(constraint.ConstraintType, method);
                }
        }

        private static bool HelperType(TypeReference type, MethodDefinition method)
        {
            if (type is GenericParameter p) return p.Owner == method;
            if (!type.ContainsGenericParameter) return SafeType(type);
            if (type is ArrayType array) return array.IsVector && HelperType(array.ElementType, method);
            return type is GenericInstanceType instance &&
                instance.Resolve() is { } definition &&
                !definition.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.IsByRefLikeAttribute") &&
                instance.GenericArguments.All(a => HelperType(a, method));
        }

        private void CopyParameters(MethodDefinition source, MethodDefinition target)
        {
            target.CallingConvention = MethodCallingConvention.Generic;
            foreach (var p in source.GenericParameters)
            {
                var bound = new GenericParameter(p.Name, target) { Attributes = p.Attributes };
                target.GenericParameters.Add(bound);
                _parameters.Add(p, bound);
            }
            foreach (var p in source.GenericParameters)
                foreach (var constraint in p.Constraints)
                    _parameters[p].Constraints.Add(new GenericParameterConstraint(Import(constraint.ConstraintType)));
        }

        private TypeReference ImportOpenType(TypeReference type)
        {
            if (type is ArrayType array)
                return array.IsVector ? new ArrayType(Import(array.ElementType)) : new ArrayType(Import(array.ElementType), array.Rank);
            if (type is ByReferenceType reference) return new ByReferenceType(Import(reference.ElementType));
            if (type is GenericInstanceType original)
            {
                var mapped = new GenericInstanceType(Import(original.ElementType));
                foreach (var arg in original.GenericArguments) mapped.GenericArguments.Add(Import(arg));
                return mapped;
            }
            throw Error("AM342", type, "Cannot rebind an open type in this helper.");
        }

        private GenericInstanceMethod ImportGenericCall(GenericInstanceMethod original)
        {
            var mapped = new GenericInstanceMethod((MethodReference)ImportOperand(original.ElementMethod)!);
            foreach (var arg in original.GenericArguments) mapped.GenericArguments.Add(Import(arg));
            return mapped;
        }
    }
}
