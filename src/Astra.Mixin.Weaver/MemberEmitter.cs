using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    internal sealed partial class MemberPlan
    {
        private TypeReference Import(TypeReference type)
        {
            if (type == _source) return _target;
            if (type is TypeDefinition def && _nested.TryGetValue(def, out var nested)) return nested;
            if (type is GenericParameter parameter && _parameters.TryGetValue(parameter, out var bound)) return bound;
            if (type is TypeSpecification && (type.ContainsGenericParameter || HasNestedType(type))) return ImportOpenType(type);
            return type is not TypeSpecification && Scope(type) == _target.Module.Assembly.Name.Name
                ? type.Resolve() : _target.Module.ImportReference(type);
        }

        public void Apply()
        {
            PublishNested();
            foreach (var contract in _contracts)
                _target.Interfaces.Add(new InterfaceImplementation(Import(contract)));
            // Publish all signatures before copying any method. Forward references
            // and mutually recursive helpers can then use their final definitions.
            foreach (var (field, name) in _newFields)
            {
                var copy = new FieldDefinition(FinalName(name), FieldAttributes.Private, Import(field.FieldType))
                { IsStatic = field.IsStatic, IsInitOnly = field.IsInitOnly };
                _target.Fields.Add(copy);
                _fields.Add(field, copy);
            }
            foreach (var (method, name) in _newMethods)
            {
                var copy = new MethodDefinition(FinalName(name), MethodAttributes.Private | MethodAttributes.HideBySig,
                    _target.Module.TypeSystem.Void)
                { IsStatic = method.IsStatic, HasThis = method.HasThis };
                if (method.HasGenericParameters) CopyParameters(method, copy);
                copy.ReturnType = Import(method.ReturnType);
                if (_overrides.TryGetValue(method, out var parent))
                {
                    var access = parent.Attributes & MethodAttributes.MemberAccessMask;
                    if (parent.IsFamilyOrAssembly && parent.Module != _target.Module) access = MethodAttributes.Family;
                    copy.Attributes = access | MethodAttributes.Virtual | MethodAttributes.HideBySig;
                }
                if (_accessors.Contains(method)) copy.IsSpecialName = true;
                foreach (var p in method.Parameters)
                    copy.Parameters.Add(new ParameterDefinition(p.Name, ParameterAttributes.None, Import(p.ParameterType)));
                if (_slots.TryGetValue(method, out var slots))
                {
                    copy.Attributes |= MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot;
                    foreach (var (owner, slot) in slots)
                    {
                        var methodRef = _target.Module.ImportReference(slot);
                        copy.Overrides.Add(owner is GenericInstanceType ? GenericTypes.On(methodRef, Import(owner)) : methodRef);
                    }
                }
                _target.Methods.Add(copy);
                _methods.Add(method, copy);
            }
            foreach (var (member, name) in _newAssociated) CopyAssociated(_target, member, FinalName(name));
            foreach (var type in _nested.Keys)
                foreach (var method in type.Methods) CopyBody(method, _methods[method]);
            foreach (var (method, _) in _newMethods) EmitMergedMethod(method);
            foreach (var (source, original) in _replacements)
            {
                // Preserve the original declaration, visibility, attributes and virtual dispatch.
                original.Body = new MethodBody(original);
                CopyBody(source, original);
            }
        }

        private void CopyBody(MethodDefinition source, MethodDefinition target)
        {
            BodyCopy.Copy(source, target, Import, ImportOperand);
            if (_application.Closed == null || !target.HasThis) return;
            var body = target.Body;
            body.SimplifyMacros();
            var il = body.GetILProcessor();
            foreach (var load in body.Instructions.Where(i =>
                i.OpCode == OpCodes.Ldarg && i.Operand == body.ThisParameter).ToArray())
                il.InsertAfter(load, il.Create(OpCodes.Castclass, _application.Closed));
            body.OptimizeMacros();
        }

        private object? ImportOperand(object? operand)
        {
            var module = _target.Module;
            bool Rebind(TypeReference type) => type.ContainsGenericParameter || HasNestedType(type);
            return operand switch
            {
                GenericInstanceMethod g when g.DeclaringType == _source ||
                    g.GenericArguments.Any(Rebind) ||
                    g.DeclaringType is GenericInstanceType && Rebind(g.DeclaringType) => ImportGenericCall(g),
                MethodReference m when m.DeclaringType is GenericInstanceType && Rebind(m.DeclaringType) =>
                    GenericTypes.On(module.ImportReference(m.Resolve()), Import(m.DeclaringType)),
                FieldReference f when f.DeclaringType is GenericInstanceType && Rebind(f.DeclaringType) =>
                    new FieldReference(f.Name, module.ImportReference(f.Resolve()).FieldType, Import(f.DeclaringType)),
                FieldDefinition f when _fields.TryGetValue(f, out var field) =>
                    _application.Closed is { } closed ? new FieldReference(field.Name, field.FieldType, closed) :
                    field.Module == module ? field : module.ImportReference(field),
                MethodDefinition m when _methods.TryGetValue(m, out var method) =>
                    _application.Closed != null ? Callee(m) : method.Module == module ? method : module.ImportReference(method),
                FieldReference f when f.DeclaringType is not TypeSpecification &&
                    Scope(f.DeclaringType) == module.Assembly.Name.Name && f.Resolve()?.Module == module => f.Resolve(),
                MethodReference m when m is not MethodSpecification && m.DeclaringType is not TypeSpecification &&
                    Scope(m.DeclaringType) == module.Assembly.Name.Name && m.Resolve()?.Module == module => m.Resolve(),
                FieldReference f => module.ImportReference(f),
                MethodReference m => module.ImportReference(m),
                TypeReference t => Import(t),
                _ => operand
            };
        }
    }
}
