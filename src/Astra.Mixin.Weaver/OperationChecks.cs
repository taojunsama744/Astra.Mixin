using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    // Spilling to the declaring type loses the derived "this" required for protected access.
    private static bool RestrictedReceiver(MethodDefinition host, IMemberDefinition? member)
    {
        if (member == null) return true;
        if (member.DeclaringType == host.DeclaringType) return false;
        return member switch
        {
            MethodDefinition m => m.IsFamily || m.IsFamilyAndAssembly || m.IsFamilyOrAssembly && m.Module != host.Module,
            FieldDefinition f => f.IsFamily || f.IsFamilyAndAssembly || f.IsFamilyOrAssembly && f.Module != host.Module,
            _ => true
        };
    }

    private static void CheckFieldOperation(MethodDefinition host, Instruction site, FieldReference field, MethodDefinition handler,
        HookKind kind, Func<string, string, MixinException> fail)
    {
        bool write = site.OpCode.Code is Code.Stfld or Code.Stsfld;
        bool instance = site.OpCode.Code is Code.Stfld or Code.Ldfld;
        var definition = field.Resolve();
        bool condition = kind == HookKind.WrapWithCondition;
        var args = handler.Parameters;
        bool valid = condition
            ? write && handler.ReturnType.MetadataType == MetadataType.Boolean && args.Count == (instance ? 2 : 1)
            : instance && Matches(handler.ReturnType, field.DeclaringType) && (args.Count == 1 || write && args.Count == 2);
        if (!valid || definition == null || definition.IsStatic == instance || definition.IsLiteral ||
            write && definition.IsInitOnly || instance && (RestrictedReceiver(host, definition) ||
                !Matches(args[0].ParameterType, field.DeclaringType)) ||
            write && (condition || args.Count == 2) && !Matches(args[^1].ParameterType, GenericTypes.FieldType(field)))
            throw fail(condition ? "AM215" : "AM216", $"Unsupported field or incorrect receiver, value or result for {field.FullName} at IL_{site.Offset:X4}.");
    }

    // Selection happens before SimplifyMacros and before Astra adds any temporary slots.
    internal static int LocalSlot(Instruction instruction, LocalAccess access)
    {
        var code = instruction.OpCode.Code;
        return (access, code) switch
        {
            (LocalAccess.Load, >= Code.Ldloc_0 and <= Code.Ldloc_3) => code - Code.Ldloc_0,
            (LocalAccess.Store, >= Code.Stloc_0 and <= Code.Stloc_3) => code - Code.Stloc_0,
            (LocalAccess.Load, Code.Ldloc or Code.Ldloc_S) or
            (LocalAccess.Store, Code.Stloc or Code.Stloc_S) => ((VariableDefinition)instruction.Operand).Index,
            _ => -1
        };
    }

    private static void CheckTransform(MethodDefinition handler, TypeReference value,
        Func<string, string, MixinException> fail)
    {
        if (value.MetadataType == MetadataType.Void)
            throw fail("AM139", "Cannot transform a void call. Select a value-producing instruction.");
        if (handler.Parameters.Count != 1 || !Matches(value, handler.Parameters[0].ParameterType) ||
            !Matches(value, handler.ReturnType))
            throw fail("AM139", $"Expected {value.FullName} Handler({value.FullName} value).");
    }

    private static void CheckWrapper(MethodDefinition host, Instruction site, MethodReference call,
        MethodDefinition handler, Func<string, string, MixinException> fail)
    {
        // Moving a direct base call into a static bridge would lose the original 'this'.
        var definition = ((MethodReference)site.Operand).Resolve();
        if (RestrictedReceiver(host, definition) || call.HasThis && site.OpCode.Code == Code.Call && definition.IsVirtual)
            throw fail("AM138", $"Cannot move a base dispatch, protected or unresolved call into a wrapper at IL_{site.Offset:X4}: {call.FullName}.");

        bool create = site.OpCode.Code == Code.Newobj;
        bool receiver = call.HasThis && !create;
        MixinException Invalid() => fail("AM138",
            $"WrapOperation at IL_{site.Offset:X4} must match {call.FullName}, " +
            "with the receiver first for an instance call and a final Func or Action matching all inputs and the return type.");
        CheckWrapperInputs(call, handler, receiver, create ? call.DeclaringType : call.ReturnType, Invalid);
    }

    private static void CheckWholeMethod(MethodDefinition? target, MethodDefinition handler, Func<string, string, MixinException> fail)
    {
        MixinException Invalid() => fail("AM220", "WrapMethod requires a public static synchronous handler matching the target, " +
            "its receiver first for an instance method and a matching final Func or Action. Synchronized methods are unsupported.");
        if (!handler.IsStatic || !handler.IsPublic || !handler.HasBody || handler.HasGenericParameters ||
            IsStateMachine(handler) || target?.IsSynchronized == true || !SafeType(handler.ReturnType) ||
            handler.Parameters.Any(p => !SafeType(p.ParameterType))) throw Invalid();
        if (target == null) CheckContinuation(handler, Invalid);
        else CheckWrapperInputs(target, handler, target.HasThis, target.ReturnType, Invalid);
    }

    private static void CheckWrapperInputs(MethodReference call, MethodDefinition handler, bool receiver,
        TypeReference result, Func<MixinException> Invalid)
    {
        int inputs = call.Parameters.Count + (receiver ? 1 : 0);
        if (handler.Parameters.Count != inputs + 1 || !Matches(result, handler.ReturnType))
            throw Invalid();
        for (int i = 0; i < inputs; i++)
        {
            var expected = receiver && i == 0 ? call.DeclaringType :
                call.Parameters[i - (receiver ? 1 : 0)].ParameterType;
            if (!Matches(expected, handler.Parameters[i].ParameterType)) throw Invalid();
        }
        CheckContinuation(handler, Invalid);
    }

    private static void CheckContinuation(MethodDefinition handler, Func<MixinException> Invalid)
    {
        int inputs = handler.Parameters.Count - 1;
        if (inputs is < 0 or > 16) throw Invalid();
        bool hasResult = handler.ReturnType.MetadataType != MetadataType.Void;
        int arity = inputs + (hasResult ? 1 : 0);
        var family = hasResult ? "System.Func" : "System.Action";
        var name = arity == 0 ? family : $"{family}`{arity}";
        var next = handler.Parameters[^1].ParameterType;
        if (Scope(next) is not ("System.Runtime" or "System.Private.CoreLib" or "mscorlib") ||
            next.GetElementType().FullName != name)
            throw Invalid();
        if (arity == 0)
        {
            if (next is TypeSpecification) throw Invalid();
            return;
        }
        if (next is not GenericInstanceType signature || signature.GenericArguments.Count != arity)
            throw Invalid();
        for (int i = 0; i < inputs; i++)
            if (!Matches(handler.Parameters[i].ParameterType, signature.GenericArguments[i])) throw Invalid();
        if (hasResult && !Matches(handler.ReturnType, signature.GenericArguments[^1])) throw Invalid();
    }
}
