namespace Astra.Mixin.Weaver;

internal static partial class PluginProfiles
{
    // The file loader and snapshot validator share the exact same rules. Never trust
    // computed status or load order supplied by a saved plan.
    internal static PluginProfile Resolve(string[] features, PluginReport[] plugins) =>
        Resolve(features, plugins, null, null)!;

    private static PluginProfile? Resolve(string[] features, PluginReport[] plugins,
        Dictionary<string, string>? manifests, AuditCollector? audit)
    {
        var enabled = features.ToHashSet(StringComparer.Ordinal);
        Check(features.Length == enabled.Count && enabled.All(ValidId), "Invalid or duplicate feature.", "AM247");
        Check(plugins.All(p => p != null), "Null plugin.");
        var versions = new Dictionary<string, Version>(StringComparer.Ordinal);
        var assemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<PluginReport>();
        var available = new HashSet<string>();
        foreach (var p in plugins.OrderBy(p => p.Id, StringComparer.Ordinal))
        {
            Check(ValidId(p.Id) && !string.IsNullOrWhiteSpace(p.Name) && SafeName(p.Assembly), "Invalid plugin identity.", "AM241");
            Check(versions.TryAdd(p.Id, ParseVersion(p.Version, p.Id)) && assemblies.Add(p.Assembly),
                $"Duplicate plugin ID or assembly for '{p.Id}' ({p.Assembly}).", "AM241");
            var dependencies = new HashSet<string>();
            foreach (var dep in p.Dependencies)
            {
                if (dep == null) throw new MixinException("AM240", $"Null dependency in '{p.Id}'.");
                Check(ValidId(dep.Id) && dep.Id != p.Id && dependencies.Add(dep.Id),
                    $"'{p.Id}': invalid, repeated or self dependency '{dep.Id}'.", "AM241");
                var min = dep.Min == null ? new Version(0, 0, 0) : ParseVersion(dep.Min, p.Id);
                if (dep.MaxExclusive != null)
                    Check(min < ParseVersion(dep.MaxExclusive, p.Id), $"'{p.Id}': empty range for '{dep.Id}'.", "AM243");
            }

            var rules = new HashSet<string>();
            Check(p.Mixins.Length > 0, $"'{p.Id}': at least one mixin is required.", "AM245");
            foreach (var m in p.Mixins)
            {
                if (m == null) throw new MixinException("AM240", $"Null rule in '{p.Id}'.");
                Check(!string.IsNullOrWhiteSpace(m.Id) && rules.Add(m.Id),
                    $"'{p.Id}': invalid or repeated Mixin ID '{m.Id}'.", "AM245");
                if (m.Feature != null)
                {
                    Check(ValidId(m.Feature), $"'{p.Id}': invalid feature '{m.Feature}'.", "AM247");
                    available.Add(m.Feature);
                }
                Check(m.WhenPlugin == null || dependencies.Contains(m.WhenPlugin),
                    $"'{p.Id}': whenPlugin '{m.WhenPlugin}' needs a declared dependency.", "AM247");
            }
            string[] Constraints(string[] ids)
            {
                Check(ids.All(id => ValidId(id) && id != p.Id) && ids.Distinct().Count() == ids.Length,
                    $"'{p.Id}': invalid, duplicate or self order constraint.", "AM241");
                return ids.Order(StringComparer.Ordinal).ToArray();
            }
            normalized.Add(p with
            {
                Dependencies = p.Dependencies.OrderBy(d => d.Id, StringComparer.Ordinal).ToArray(),
                Before = Constraints(p.Before),
                After = Constraints(p.After),
                Mixins = p.Mixins.OrderBy(m => m.Id, StringComparer.Ordinal).ToArray()
            });
        }
        Check(enabled.IsSubsetOf(available), $"Unknown features: {string.Join(", ", enabled.Except(available).Order(StringComparer.Ordinal))}.", "AM247");

        // Start from independently enabled rules. A cycle of conditional-only plugins
        // cannot make itself active, and a disabled plugin cannot satisfy a dependency.
        var active = new HashSet<string>();
        var waiting = new Dictionary<string, List<string>>();
        var pending = new Queue<string>();
        void Activate(string id)
        {
            if (active.Add(id)) pending.Enqueue(id);
        }
        bool Selected(MixinDecision m) => m.Feature == null || enabled.Contains(m.Feature);
        foreach (var p in normalized.Where(p => !p.Disabled))
            foreach (var m in p.Mixins.Where(Selected))
            {
                if (m.WhenPlugin == null) Activate(p.Id);
                else
                {
                    if (!waiting.TryGetValue(m.WhenPlugin, out var ids)) waiting[m.WhenPlugin] = ids = [];
                    ids.Add(p.Id);
                }
            }
        while (pending.TryDequeue(out var id))
            if (waiting.TryGetValue(id, out var consumers))
                foreach (var consumer in consumers) Activate(consumer);

        var reports = normalized.Select(p => p with
        {
            Mixins = p.Mixins.Select(m => m with
            {
                Status = p.Disabled ? MixinStatus.Disabled : !Selected(m) ? MixinStatus.FeatureOff :
                    m.WhenPlugin != null && !active.Contains(m.WhenPlugin) ? MixinStatus.PluginAbsent : MixinStatus.Active
            }).ToArray()
        }).ToArray();

        // Only structurally valid manifests reach here. Collect independent graph
        // failures for audit, but do not publish an incomplete profile or load a DLL.
        bool blocked = false;
        void Problem(string code, string reason, string action, string? assembly = null)
        {
            var error = new MixinException(code, reason);
            if (audit == null) throw error;
            blocked = true;
            audit.Findings.Add(new(FindingSeverity.Error, code, error.Message, Mod: assembly) { Resolution = action });
        }
        string FileOf(string id) => manifests == null ? id : manifests[id];
        var byId = reports.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var inactive = new Dictionary<string, string>(StringComparer.Ordinal);
        string Reason(string id)
        {
            if (!byId.TryGetValue(id, out var plugin)) return "its manifest is missing from the profile";
            if (plugin.Disabled) return $"{FileOf(id)} is disabled in the profile";
            if (!inactive.TryGetValue(id, out var reason))
                inactive[id] = reason = $"no rule in {FileOf(id)} is active ({InactiveReasons(plugin)})";
            return reason;
        }
        var predecessors = active.ToDictionary(id => id, _ => new HashSet<string>());
        var successors = active.ToDictionary(id => id, _ => new HashSet<string>());
        void Edge(string first, string last)
        {
            if (active.Contains(first) && active.Contains(last) && predecessors[last].Add(first))
                successors[first].Add(last);
        }
        foreach (var p in reports.Where(p => active.Contains(p.Id)))
        {
            foreach (var dep in p.Dependencies)
            {
                if (!active.Contains(dep.Id))
                {
                    if (!dep.Optional)
                    {
                        Problem("AM242", $"'{p.Id}' requires active plugin '{dep.Id}'. " +
                            $"{FileOf(p.Id)} requires '{dep.Id}' but {Reason(dep.Id)}.",
                            "Check the profile, disabled list and activation conditions before retrying.", p.Assembly);
                    }
                    continue;
                }
                var version = versions[dep.Id];
                if ((dep.Min != null && version < ParseVersion(dep.Min, p.Id)) ||
                    (dep.MaxExclusive != null && version >= ParseVersion(dep.MaxExclusive, p.Id)))
                    Problem("AM243", $"'{p.Id}' needs '{dep.Id}' in [{dep.Min ?? "0.0.0"}, {dep.MaxExclusive ?? "unbounded"}), found {version}. " +
                        $"Check {FileOf(p.Id)} {(dep.Optional ? "optional" : "requires")} and {FileOf(dep.Id)} version.",
                        "Select a compatible version. The minimum is inclusive and the maximum is exclusive.", p.Assembly);
                Edge(dep.Id, p.Id);
            }
            foreach (var later in p.Before) Edge(p.Id, later);
            foreach (var earlier in p.After) Edge(earlier, p.Id);
        }

        var ready = new SortedSet<string>(active.Where(id => predecessors[id].Count == 0), StringComparer.Ordinal);
        var order = new List<string>();
        while (ready.Count > 0)
        {
            var next = ready.Min!;
            ready.Remove(next);
            order.Add(next);
            foreach (var consumer in successors[next])
            {
                predecessors[consumer].Remove(next);
                if (predecessors[consumer].Count == 0) ready.Add(consumer);
            }
        }
        if (order.Count != active.Count)
        {
            foreach (var cycle in OrderCycles.Find(predecessors, successors))
            {
                var causes = cycle.Zip(cycle.Skip(1), (from, to) =>
                    OrderCycles.Explain(byId[from], byId[to], FileOf));
                Problem("AM244", $"Plugin order cycle: {string.Join(" -> ", cycle)}. {string.Join(" | ", causes)}",
                    "Review every constraint on the same edge. Keep required dependencies and correct the conflicting order.");
            }
        }
        if (blocked) return null;
        return new(enabled.Order(StringComparer.Ordinal).ToArray(), reports, order.ToArray());
    }

    private static string InactiveReasons(PluginReport plugin)
    {
        // A disabled feature may gate hundreds of rules and affect many consumers.
        const int limit = 5;
        var reasons = plugin.Mixins.Select(m => m.Status == MixinStatus.FeatureOff ?
            $"feature '{m.Feature}' is off" : $"whenPlugin '{m.WhenPlugin}' is inactive")
            .Distinct(StringComparer.Ordinal).Take(limit + 1).ToArray();
        return string.Join(", ", reasons.Take(limit)) + (reasons.Length > limit ? ", …" : "");
    }
}
