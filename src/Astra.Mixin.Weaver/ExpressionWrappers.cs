using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    private static void CheckOperands(Instruction site, MethodDefinition handler, TypeReference result,
        TypeReference[] operands, Func<string, string, MixinException> fail)
    {
        MixinException Invalid() => fail("AM138",
            $"WrapOperation at IL_{site.Offset:X4} ({site.OpCode}) needs ({string.Join(", ", operands.Select(t => t.FullName))}) " +
            $"and a matching final Func or Action, returning {result.FullName}.");
        if (handler.Parameters.Count != operands.Length + 1 || !Matches(result, handler.ReturnType) ||
            !operands.Zip(handler.Parameters).All(p => SafeType(p.First) && Matches(p.First, p.Second.ParameterType)))
            throw Invalid();
        CheckContinuation(handler, Invalid);
    }

    private static void CheckFieldWrapper(MethodDefinition host, Instruction site, FieldReference field,
        MethodDefinition handler, Func<string, string, MixinException> fail)
    {
        bool instance = site.OpCode.Code is Code.Ldfld or Code.Stfld;
        bool write = site.OpCode.Code is Code.Stfld or Code.Stsfld;
        var member = field.Resolve();
        if (member == null || member.IsStatic == instance || member.IsLiteral || write && member.IsInitOnly ||
            instance && (field.DeclaringType.IsValueType || RestrictedReceiver(host, member)))
            throw fail("AM138", $"Cannot wrap this field access at IL_{site.Offset:X4}: {field.FullName}.");
        var type = GenericTypes.FieldType(field);
        CheckOperands(site, handler, write ? host.Module.TypeSystem.Void : type,
            instance ? write ? [field.DeclaringType, type] : [field.DeclaringType] : write ? [type] : [], fail);
    }

    private static void CheckArrayWrapper(Instruction site, ArrayType vector, MethodDefinition handler,
        Func<string, string, MixinException> fail)
    {
        bool read = ArrayOperation(site) == At.ArrayRead;
        var types = handler.Module.TypeSystem;
        CheckOperands(site, handler, read ? vector.ElementType : types.Void,
            read ? [vector, types.Int32] : [vector, types.Int32, vector.ElementType], fail);
    }

    internal sealed partial class ExpressionSites
    {
        // Some predicates are lowered to a short sequence, e.g. clt, ldc.i4.0,
        // ceq. A continuation must receive the two original operands, not bool, 0.
        public Instruction? Begin(Instruction site) => _values[site].Begin;

        public void CheckWrapperSite(Instruction site, MethodDefinition handler, Func<string, string, MixinException> fail)
        {
            var value = _values[site];
            if (site.Operand is FieldReference field) CheckFieldWrapper(Method, site, field, handler, fail);
            else if (ArrayOperation(site) != null) CheckArrayWrapper(site, Vector(site), handler, fail);
            else if (site.Operand is MethodReference call && call.DeclaringType is not ArrayType)
                CheckWrapper(Method, site, GenericTypes.EffectiveCall(call), handler, fail);
            else
            {
                var inputs = value.Inputs.Where(v => v.Op != "zero").Select(v => v.Type).ToArray();
                CheckOperands(site, handler, value.Op == "=" ? Types.Void : value.Type, inputs, fail);
            }
        }
    }

    private static void CheckWrapperOverlaps(List<Hook> hooks, AuditCollector? audit)
    {
        if (!hooks.Any(h => h.Point == HookKind.WrapOperation && h.Expression != null)) return;
        var sites = hooks.SelectMany(h => h.Sites.Select(site => (site, h))).ToLookup(p => p.site, p => p.h);
        foreach (var group in sites)
        {
            var wrapper = group.FirstOrDefault(h => h.Point == HookKind.WrapOperation && h.Expression != null);
            if (wrapper == null) continue;
            var site = group.Key;
            var begin = wrapper.Info.Expressions.Begin(site);
            for (var part = begin; part != null && part != site; part = part.Next)
            {
                if (!sites.Contains(part)) continue;
                var peer = sites[part].First();
                var message = new MixinException("AM138", $"{wrapper.Id} wraps IL_{site.Offset:X4} in {wrapper.Info.Name}, " +
                    $"but {peer.Id} also targets its internal instruction IL_{part.Offset:X4}. Select the complete operation.");
                if (audit == null) throw message;
                audit.Conflict(message, [ConflictParticipant.FromHook(wrapper), ConflictParticipant.FromHook(peer)],
                    "Wrap or modify the complete expression instead of its compiler-generated comparison step.",
                    Scope(wrapper.Target.DeclaringType), wrapper.Info.Name, part.Offset);
            }
        }
    }
}
