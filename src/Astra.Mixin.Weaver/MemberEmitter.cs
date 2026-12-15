using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    internal sealed partial class MemberPlan
    {
        private TypeReference Import(TypeReference type) =>
            type is not TypeSpecification && Scope(type) == _target.Module.Assembly.Name.Name
                ? type.Resolve() : _target.Module.ImportReference(type);

        public void Apply()
        {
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
                    Import(method.ReturnType))
                { IsStatic = method.IsStatic, HasThis = method.HasThis };
                foreach (var p in method.Parameters)
                    copy.Parameters.Add(new ParameterDefinition(p.Name, ParameterAttributes.None, Import(p.ParameterType)));
                if (_slots.TryGetValue(method, out var slots))
                {
                    copy.Attributes |= MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot;
                    foreach (var slot in slots)
                        copy.Overrides.Add(_target.Module.ImportReference(slot));
                }
                _target.Methods.Add(copy);
                _methods.Add(method, copy);
            }
            foreach (var (method, _) in _newMethods) CopyBody(method, _methods[method]);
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
            return operand switch
            {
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
