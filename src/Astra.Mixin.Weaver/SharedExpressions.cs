namespace Astra.Mixin.Weaver;

// Group by the actual original producer, including a captured subexpression.
// Different spelling, alias names and enclosing patterns can select the same IL.
internal static class SharedExpressions
{
    public static IEnumerable<AuditFinding> Inspect(Hook[] hooks, bool strict, ConflictSources sources)
    {
        static bool Expression(Hook h) => h.Point == HookKind.ModifyExpressionValue || h.Expression != null;
        if (!hooks.Any(Expression)) yield break;
        var writers = hooks.Where(h => h.Point is HookKind.ModifyExpressionValue or HookKind.WrapOperation
            or HookKind.ModifyArray or HookKind.ModifyConstant);
        foreach (var site in writers.SelectMany(h => h.Sites.Select(s => (Hook: h, Site: s)))
                     .GroupBy(x => (x.Hook.Info, x.Site), x => x.Hook))
        {
            var first = site.First();
            if (!site.Any(Expression) || site.All(h => h.Handler.Module.Assembly == first.Handler.Module.Assembly)) continue;
            var names = site.Select(h => h.Expression).OfType<string>().Distinct(StringComparer.Ordinal);
            string location = TargetFingerprint.Describe(site.Key.Site) + " " + string.Join(" / ", names);
            string advice = strict ? "Use one writer or review the chain before removing --strict-expressions." :
                "Check the operation and order. Wrappers nest, and each value transform receives the previous result.";
            yield return new(strict ? FindingSeverity.Error : FindingSeverity.Info, "AM188",
                $"Multiple mods edit the same expression ({location.Trim()})." +
                    sources.Describe(site.Select(h => (h.Id, h.Handler))),
                first.Target.Module.Assembly.Name.Name, first.Info.Name, site.Key.Site.Offset)
            {
                Participants = site.Select(ConflictParticipant.FromHook).ToArray(),
                Resolution = advice
            };
        }
    }
}
