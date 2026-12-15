using Astra.Mixin.Weaver;

namespace Astra.Mixin.Cli;

/// <summary>Project exclusive claims onto active profile rules, never the whole call chain.</summary>
internal sealed record ConflictImpact(PluginReport Owner, MixinDecision[] Rules, string[] Consumers)
{
    public static IEnumerable<ConflictImpact> From(AuditReport report)
    {
        if (report.Profile is not { } profile) yield break;
        var claims = report.Findings.Where(f => f.Severity == FindingSeverity.Error).SelectMany(f => f.Participants).Where(c => c.Id != null)
            .Select(c => (c.Assembly, c.Id)).ToHashSet();
        if (claims.Count == 0) yield break;

        var requiredBy = profile.LoadOrder.ToDictionary(id => id, _ => new List<string>(), StringComparer.Ordinal);
        foreach (var plugin in profile.Plugins.Where(p => requiredBy.ContainsKey(p.Id)))
            foreach (var dep in plugin.Dependencies.Where(d => !d.Optional))
                requiredBy[dep.Id].Add(plugin.Id);

        foreach (var plugin in profile.Plugins.Where(p => requiredBy.ContainsKey(p.Id)))
        {
            var rules = plugin.Mixins.Where(m => m.Status == MixinStatus.Active &&
                claims.Contains((plugin.Assembly, m.Id))).ToArray();
            if (rules.Length == 0) continue;

            // Dependency diamonds count once. Ordering and optional edges are not
            // evidence that a plugin must stay enabled.
            var consumers = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>();
            queue.Enqueue(plugin.Id);
            while (queue.TryDequeue(out var id))
                foreach (var next in requiredBy[id])
                    if (consumers.Add(next)) queue.Enqueue(next);
            yield return new(plugin, rules, consumers.Order(StringComparer.Ordinal).ToArray());
        }
    }

    public static string Rule(MixinDecision rule) => rule.Id +
        (rule.Feature == null ? "" : $" · feature={rule.Feature}") +
        (rule.WhenPlugin == null ? "" : $" · whenPlugin={rule.WhenPlugin}");

    public string Summary => string.Join(", ", Consumers.Take(8)) +
        (Consumers.Length > 8 ? $" … (+{Consumers.Length - 8})" : "");
}
