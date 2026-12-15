namespace Astra.Mixin.Weaver;

/// <summary>One real, reproducible cycle per cyclic component left by Kahn's algorithm.</summary>
internal static class OrderCycles
{
    public static IEnumerable<string[]> Find(Dictionary<string, HashSet<string>> predecessors,
        Dictionary<string, HashSet<string>> successors)
    {
        // The residual graph also contains downstream consumers. Iterative Kosaraju
        // separates them without consuming call stack for long plugin chains.
        var remaining = predecessors.Where(p => p.Value.Count != 0).Select(p => p.Key)
            .ToHashSet(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var finish = new List<string>(remaining.Count);
        var dfs = new Stack<(string Id, bool Exit)>();
        foreach (var root in remaining)
        {
            dfs.Push((root, false));
            while (dfs.TryPop(out var frame))
            {
                if (frame.Exit) { finish.Add(frame.Id); continue; }
                if (!visited.Add(frame.Id)) continue;
                dfs.Push((frame.Id, true));
                foreach (var next in successors[frame.Id])
                    if (!visited.Contains(next)) dfs.Push((next, false));
            }
        }

        var components = new SortedDictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        for (int i = finish.Count - 1; i >= 0; i--)
        {
            string root = finish[i];
            if (!remaining.Remove(root)) continue;
            var group = new HashSet<string>(StringComparer.Ordinal) { root };
            stack.Push(root);
            while (stack.TryPop(out var node))
                foreach (var previous in predecessors[node])
                    if (remaining.Remove(previous))
                    {
                        group.Add(previous);
                        stack.Push(previous);
                    }
            // Self references are invalid at manifest validation time.
            if (group.Count > 1) components.Add(group.Min(StringComparer.Ordinal)!, group);
        }
        foreach (var (start, group) in components)
            yield return ClosedPath(start, group, successors);
    }

    // Shortest cycle through the smallest ID, ties broken by ordinal traversal.
    private static string[] ClosedPath(string start, HashSet<string> group,
        Dictionary<string, HashSet<string>> successors)
    {
        var parent = new Dictionary<string, string>(StringComparer.Ordinal) { [start] = start };
        var queue = new Queue<string>();
        queue.Enqueue(start);
        while (queue.TryDequeue(out var node))
            foreach (var next in successors[node].Where(group.Contains).Order(StringComparer.Ordinal))
            {
                if (next != start)
                {
                    if (parent.TryAdd(next, node)) queue.Enqueue(next);
                    continue;
                }
                var path = new List<string> { start };
                for (var id = node; id != start; id = parent[id]) path.Add(id);
                path.Add(start);
                path.Reverse();
                return path.ToArray();
            }
        throw new InvalidOperationException("Cyclic component has no return path.");
    }

    public static string Explain(PluginReport from, PluginReport to, Func<string, string> fileOf)
    {
        var reasons = new List<string>();
        if (from.Before.Contains(to.Id)) reasons.Add($"{fileOf(from.Id)} before '{to.Id}'");
        if (to.After.Contains(from.Id)) reasons.Add($"{fileOf(to.Id)} after '{from.Id}'");
        foreach (var dep in to.Dependencies.Where(d => d.Id == from.Id))
            reasons.Add($"{fileOf(to.Id)} {(dep.Optional ? "optional" : "requires")} '{from.Id}'");
        return $"{from.Id} -> {to.Id} ({string.Join(", ", reasons)})";
    }
}
