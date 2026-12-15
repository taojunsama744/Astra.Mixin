using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

// Rebind every parameter, local, branch target and exception boundary to the new body.
// Member merges also translate metadata. Whole-method wrappers stay in the same type.
internal static class BodyCopy
{
    internal static void Copy(MethodDefinition source, MethodDefinition target,
        Func<TypeReference, TypeReference> import, Func<object?, object?> operandMap)
    {
        var body = target.Body;
        body.InitLocals = source.Body.InitLocals;
        body.MaxStackSize = source.Body.MaxStackSize;
        foreach (var variable in source.Body.Variables)
            body.Variables.Add(new VariableDefinition(import(variable.VariableType)));

        var map = new Dictionary<Instruction, Instruction>();
        foreach (var instruction in source.Body.Instructions)
        {
            var copy = Instruction.Create(OpCodes.Nop);
            copy.OpCode = instruction.OpCode;
            copy.Offset = instruction.Offset;
            body.Instructions.Add(copy);
            map.Add(instruction, copy);
        }
        foreach (var (original, copy) in map)
            copy.Operand = original.Operand switch
            {
                Instruction jump => map[jump],
                Instruction[] table => table.Select(i => map[i]).ToArray(),
                ParameterDefinition p => p.Index < 0 ? body.ThisParameter : target.Parameters[p.Index],
                VariableDefinition v => body.Variables[v.Index],
                var operand => operandMap(operand)
            };

        Instruction? Map(Instruction? original) => original == null ? null : map[original];
        foreach (var clause in source.Body.ExceptionHandlers)
            body.ExceptionHandlers.Add(new ExceptionHandler(clause.HandlerType)
            {
                TryStart = Map(clause.TryStart),
                TryEnd = Map(clause.TryEnd),
                HandlerStart = Map(clause.HandlerStart),
                HandlerEnd = Map(clause.HandlerEnd),
                FilterStart = Map(clause.FilterStart),
                CatchType = clause.CatchType == null ? null : import(clause.CatchType)
            });
    }
}
