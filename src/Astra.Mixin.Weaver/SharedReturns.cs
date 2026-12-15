using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

// Examine the already ordered hooks before any IL is emitted. A Tail can share
// a ret with Return, while disjoint ordinals and closed projections stay apart.
internal static class SharedReturns
{
    internal static IEnumerable<AuditFinding> Inspect(Hook[] hooks, bool strict, ConflictSources sources)
    {
        var writes = hooks.Where(h => h.Point is HookKind.Return or HookKind.Tail &&
            h.Target.ReturnType.MetadataType != MetadataType.Void && MayWrite(h));
        foreach (var site in writes.SelectMany(h => h.Sites.Select(s => (Hook: h, Site: s)))
                     .GroupBy(x => (x.Hook.Info, x.Site), x => x.Hook))
        {
            var first = site.First();
            string owner = first.Handler.Module.Assembly.Name.Name;
            if (site.All(h => h.Handler.Module.Assembly.Name.Name == owner)) continue;
            var participants = site.Select(h => ConflictParticipant.FromHook(h) with
            {
                Role = h.DirectResult ? "ModifyReturnValue" : h.Point.ToString()
            }).ToArray();
            string advice = strict
                ? "--strict-returns 要求同一返回点仅有一个 Mod 改值。停用多余的改值规则，或确认组合顺序后使用普通模式。"
                : "后一个处理器接收前一个的结果。Priority 大的先执行，优先级相同时 Order 小的先执行。固定赋值可能覆盖前面的结果。";
            if (site.Any(h => h.Cancellable))
                advice += " 其中包含可取消回调，取消后剩余处理器不会执行。";
            yield return new(strict ? FindingSeverity.Error : FindingSeverity.Info, "AM187",
                (strict ? "严格检查阻止了多个 Mod 共用返回值。" : "多个 Mod 可能改写同一个返回值，请核对执行顺序。") +
                    sources.Describe(site.Select(h => (h.Id, h.Handler))),
                first.Target.Module.Assembly.Name.Name, first.Info.Name, site.Key.Site.Offset)
                { Participants = participants, Resolution = advice };
        }
    }

    // Ignore unused callbacks and direct reads of the contract's properties.
    // Aliases and helper calls can write or cancel, so they remain candidates.
    private static bool MayWrite(Hook hook)
    {
        if (hook.DirectResult) return true;
        var method = hook.Handler;
        var callback = method.Parameters[^1];
        int index = callback.Index + (method.HasThis ? 1 : 0);
        foreach (var il in method.Body.Instructions)
        {
            bool load = il.OpCode.Code switch
            {
                Code.Ldarg_0 => index == 0,
                Code.Ldarg_1 => index == 1,
                Code.Ldarg_2 => index == 2,
                Code.Ldarg_3 => index == 3,
                Code.Ldarg or Code.Ldarg_S or Code.Ldarga or Code.Ldarga_S => il.Operand == callback,
                _ => false
            };
            if (!load) continue;
            var use = il.Next;
            while (use?.OpCode.Code == Code.Nop) use = use.Next;
            if (use?.OpCode.Code is not (Code.Call or Code.Callvirt) || use.Operand is not MethodReference getter ||
                !getter.HasThis || getter.HasParameters || getter.DeclaringType.Scope.Name != "Astra.Mixin" ||
                getter.Name is not ("get_ReturnValue" or "get_Id" or "get_Point" or "get_Cancellable" or "get_IsCancelled"))
                return true;
        }
        return false;
    }

    internal static string Describe(AuditFinding issue)
    {
        var chain = issue.Participants.Select((p, i) =>
            $"  {i + 1}. {p.Assembly}.dll / {p.Id} [{p.Role}] P={p.Priority} O={p.Order} / {p.Member}");
        return $"{issue.Assembly} / {issue.Target} IL_{issue.Offset:X4}\n{issue.Message}\n" +
            string.Join("\n", chain) + "\n  " + issue.Resolution;
    }
}
