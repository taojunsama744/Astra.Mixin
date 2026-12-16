using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    internal sealed partial class MemberPlan
    {
        // Allocate names while planning, then publish all nested signatures before
        // copying any IL. Each application owns its display classes and caches.
        private readonly Dictionary<TypeDefinition, TypeDefinition> _nested = [];

        private bool Nested(TypeReference type) => type is TypeDefinition def && _nested.ContainsKey(def);

        private bool HasNestedType(TypeReference type) => _nested.Count != 0 && type switch
        {
            GenericInstanceType g => g.GenericArguments.Any(HasNestedType),
            TypeSpecification spec => HasNestedType(spec.ElementType),
            _ => Nested(type)
        };

        private static bool Generated(ICustomAttributeProvider provider) => provider.CustomAttributes.Any(a =>
            a.AttributeType.FullName == "System.Runtime.CompilerServices.CompilerGeneratedAttribute");

        private void PlanNested(HashSet<(TypeDefinition, string)> reserved)
        {
            foreach (var type in _source.NestedTypes)
            {
                if (!_automatic || _application.Closed != null || !type.IsNestedPrivate ||
                    type.BaseType?.FullName != "System.Object" || type.HasInterfaces || type.HasGenericParameters ||
                    type.HasNestedTypes || type.HasSecurityDeclarations || !type.IsAutoLayout ||
                    type.CustomAttributes.Any(IsMixin) || HasMemberDeclarations(type))
                    throw Error("AM343", type, "AutoMerge supports private, single-level, non-generic helper classes derived from object.");
                string source = "type " + type.FullName;
                string name = GeneratedName(_id, source, type.Name);
                if (_target.NestedTypes.Any(t => t.Name == name) || !reserved.Add((_target, name)))
                    throw Error("AM174", type, $"Nested name '{name}' is already reserved. Choose a different mixin ID.");
                var copy = new TypeDefinition("", name, TypeAttributes.NestedPrivate | TypeAttributes.Class,
                    _target.Module.TypeSystem.Object)
                { IsAbstract = type.IsAbstract, IsSealed = type.IsSealed, IsBeforeFieldInit = type.IsBeforeFieldInit };
                _nested.Add(type, copy);
            }
        }

        private void ValidateNested()
        {
            foreach (var (type, copy) in _nested)
            {
                // Include private layout and bodies in the upgrade comparison.
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                void Add(string text) => digest.AppendData(Encoding.UTF8.GetBytes(text + "\0"));
                foreach (var field in type.Fields)
                {
                    if (field.IsLiteral || field.HasMarshalInfo || field.HasLayoutInfo || !SafeType(field.FieldType) ||
                        field.CustomAttributes.Any(a => a.AttributeType.FullName == "System.ThreadStaticAttribute"))
                        throw Error("AM343", field, "Use ordinary managed fields inside nested helpers.");
                    // A captured this must point at the woven instance, never the donor.
                    if (field.FieldType != _source || !Generated(type) || field.Name != "<>4__this")
                        CheckType(field.FieldType, field);
                    Add($"{field.Attributes} {field.FullName}");
                }
                foreach (var method in type.Methods)
                {
                    if (!method.HasBody || method.IsVirtual || method.HasGenericParameters || IsStateMachine(method) ||
                        method.CustomAttributes.Any(IsHandler) || method.IsPInvokeImpl || method.IsSynchronized ||
                        method.CallingConvention != MethodCallingConvention.Default ||
                        !SafeType(method.ReturnType) || method.Parameters.Any(p => !SafeType(p.ParameterType)) ||
                        method.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute"))
                        throw Error("AM343", method, "Use ordinary synchronous, by-value methods inside nested helpers.");
                    CheckType(method.ReturnType, method);
                    foreach (var arg in method.Parameters) CheckType(arg.ParameterType, method);
                    CheckBody(method);
                    Add($"{method.Attributes} {method.FullName} {TargetFingerprint.Capture(method, []).BodySha256}");
                }
                if (type.Properties.Any(p => p.HasParameters || p.HasOtherMethods || p.HasConstant) ||
                    type.Events.Any(e => e.InvokeMethod != null || e.HasOtherMethods))
                    throw Error("AM343", type, "Nested helpers support simple properties and events only.");
                Reports.Add(new(Scope(_source), _id, MemberKind.NestedType, "type " + type.FullName,
                    Scope(_target), _application.Name, copy.Name, type.IsAbstract && type.IsSealed, false,
                    Convert.ToHexString(digest.GetHashAndReset())));
            }
        }

        private bool DelegateTarget(Instruction load)
        {
            if (!_automatic || _application.Closed != null ||
                load.Operand is not MethodDefinition { IsVirtual: false, IsConstructor: false, HasGenericParameters: false } callback ||
                callback.DeclaringType != _source && !Nested(callback.DeclaringType) ||
                callback.CustomAttributes.Any(IsHandler) || callback.CustomAttributes.Any(Is<ShadowAttribute>) ||
                load.Next is not { OpCode.Code: Code.Newobj, Operand: MethodReference ctor } ||
                ctor.Name != ".ctor" || ctor.Parameters.Count != 2 ||
                ctor.Parameters[0].ParameterType.MetadataType != MetadataType.Object ||
                ctor.Parameters[1].ParameterType.MetadataType != MetadataType.IntPtr ||
                ctor.DeclaringType.Resolve() is not { BaseType.FullName: "System.MulticastDelegate" } type)
                return false;
            var invoke = type.Methods.FirstOrDefault(m => m.Name == "Invoke");
            if (invoke == null) return false;
            var signature = EffectiveSlot(ctor.DeclaringType, invoke);
            return Matches(callback.ReturnType, signature.ReturnType) && ParametersMatch(callback, 0, signature.Parameters);
        }

        private void PublishNested()
        {
            foreach (var copy in _nested.Values) _target.NestedTypes.Add(copy);
            foreach (var (source, copy) in _nested)
            {
                foreach (var field in source.Fields)
                {
                    var member = new FieldDefinition(field.Name, field.Attributes, Import(field.FieldType));
                    copy.Fields.Add(member);
                    _fields.Add(field, member);
                }
                foreach (var method in source.Methods)
                {
                    var member = new MethodDefinition(method.Name, method.Attributes, Import(method.ReturnType))
                    { HasThis = method.HasThis };
                    foreach (var arg in method.Parameters)
                        member.Parameters.Add(new ParameterDefinition(arg.Name, ParameterAttributes.None, Import(arg.ParameterType)));
                    copy.Methods.Add(member);
                    _methods.Add(method, member);
                }
                foreach (var p in source.Properties) CopyAssociated(copy, p, p.Name);
                foreach (var e in source.Events) CopyAssociated(copy, e, e.Name);
            }
        }
    }
}
