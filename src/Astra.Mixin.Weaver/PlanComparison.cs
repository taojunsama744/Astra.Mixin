namespace Astra.Mixin.Weaver;

internal static class PlanComparison
{
    public static void Compare(PlanSnapshot before, PlanSnapshot after, List<AuditFinding> findings)
    {
        before.Validate();
        if (before.Host != after.Host)
        {
            findings.Add(new(FindingSeverity.Error, "AM161", "The baseline belongs to another host.",
                Before: before.Host, After: after.Host));
            return;
        }

        CompareEnvironment(before.Environment, after.Environment, findings);
        // This also catches metadata-only updates with byte-identical DLLs.
        if (before.Profile?.ToJson() != after.Profile?.ToJson())
        {
            static string Summary(PluginProfile? p) => p == null ? "explicit DLLs" :
                $"order [{string.Join(", ", p.LoadOrder)}], features [{string.Join(", ", p.Features)}]";
            if (Summary(before.Profile) != Summary(after.Profile))
                findings.Add(new(FindingSeverity.Review, "AM248", "Plugin selection or load order changed.",
                    Before: Summary(before.Profile), After: Summary(after.Profile)));
            var old = (before.Profile?.Plugins ?? []).ToDictionary(p => p.Id);
            var current = (after.Profile?.Plugins ?? []).ToDictionary(p => p.Id);
            foreach (var id in old.Keys.Union(current.Keys).Order(StringComparer.Ordinal))
            {
                static string? Details(PluginReport? p) => p == null ? null :
                    System.Text.Json.JsonSerializer.Serialize(p, PlanSnapshot.Options);
                var left = Details(old.GetValueOrDefault(id));
                var right = Details(current.GetValueOrDefault(id));
                if (left != right)
                    findings.Add(new(FindingSeverity.Review, "AM248", $"Plugin '{id}' manifest or activation changed.",
                        Before: left, After: right));
            }
        }

        void CompareFiles(Dictionary<string, string> old, Dictionary<string, string> current, bool mod)
        {
            foreach (var name in old.Keys.Union(current.Keys).Order(StringComparer.Ordinal))
            {
                var left = old.GetValueOrDefault(name);
                var right = current.GetValueOrDefault(name);
                if (left == right) continue;
                var action = left == null ? "added" : right == null ? "removed" : "changed";
                var severity = mod || left == null || right == null ? FindingSeverity.Review : FindingSeverity.Info;
                findings.Add(new(severity, mod ? "AM162" : "AM169", $"{(mod ? "Mod" : "Input")} {name} {action}.",
                    Assembly: name, Before: left, After: right));
            }
        }
        static Dictionary<string, string> Inputs(PlanSnapshot plan) =>
            new(plan.Dependencies.ToDictionary(d => d.Name, d => d.OriginalSha256)) { [plan.Host] = plan.OriginalSha256 };
        CompareFiles(Inputs(before), Inputs(after), false);
        static Dictionary<string, string> ModInputs(PlanSnapshot plan) => plan.Mods.ToDictionary(m => m.Name,
            m => plan.Refmaps.FirstOrDefault(r => r.Mod == m.Name)?.OriginalSha256 ?? m.Sha256);
        CompareFiles(ModInputs(before), ModInputs(after), true);
        var oldMaps = before.Refmaps.ToDictionary(r => r.Mod);
        var newMaps = after.Refmaps.ToDictionary(r => r.Mod);
        foreach (string mod in oldMaps.Keys.Union(newMaps.Keys).Order(StringComparer.Ordinal))
        {
            var previous = oldMaps.GetValueOrDefault(mod);
            var current = newMaps.GetValueOrDefault(mod);
            if (previous?.MappingSha256 == current?.MappingSha256) continue;
            static string? Diff(RefmapReport? a, RefmapReport? b) => a == null ? null :
                $"{a.Environment} {a.MappingSha256} " + string.Join(", ", a.Entries.Except(b?.Entries ?? [])
                    .Select(e => $"{e.Source} -> {e.Target}"));
            findings.Add(new(FindingSeverity.Review, "AM296", $"Refmap changed for '{mod}'.",
                Mod: mod, Before: Diff(previous, current), After: Diff(current, previous)));
        }
        CompareHooks(before.Hooks, after.Hooks, findings);
        var priorTargets = before.MixinTargets.ToLookup(m => (m.Mod, m.Id));
        var nextTargets = after.MixinTargets.ToLookup(m => (m.Mod, m.Id));
        foreach (var key in priorTargets.Select(g => g.Key).Intersect(nextTargets.Select(g => g.Key)))
        {
            static string Names(IEnumerable<MixinTargetReport> items) =>
                string.Join(", ", items.Select(m => $"[{m.TargetAssembly}]{m.TargetType}").Order(StringComparer.Ordinal));
            var prior = priorTargets[key];
            var next = nextTargets[key];
            if (!prior.Select(t => (t.TargetAssembly, t.TargetType)).ToHashSet()
                    .SetEquals(next.Select(t => (t.TargetAssembly, t.TargetType))))
                findings.Add(new(FindingSeverity.Review, "AM312", $"Mixin '{key.Id}' changed target classes.",
                    Mod: key.Mod, Id: key.Id, Before: Names(prior), After: Names(next)));
        }
        CompareSelections(before, after, findings);
        CompareMembers(before.Members, after.Members, findings);
        CompareInterfaces(before.Interfaces, after.Interfaces, findings);
        CompareConstructors(before.Constructors, after.Constructors, findings);

        var oldTargets = before.Targets.ToDictionary(t => (t.Assembly, t.Method));
        ReviewBindings? bindings = null;
        var capturing = after.Hooks.Where(h => h.CapturedLocals.Length != 0)
            .Select(h => (h.TargetAssembly, h.Target)).ToHashSet();
        var localSites = after.Hooks.Where(h => h.LocalIndex != null || h.CapturedLocals.Length != 0)
            .SelectMany(h => h.Offsets.Select(o => (h.TargetAssembly, h.Target, o))).ToHashSet();
        foreach (var target in after.Targets)
        {
            if (!oldTargets.TryGetValue((target.Assembly, target.Method), out var old)) continue;
            void Review(string code, string text, string left, string right, int? offset = null) =>
                findings.Add((bindings ??= new(after.Hooks)).Describe(
                    new(FindingSeverity.Review, code, text, target.Assembly, target.Method, offset,
                        Before: left, After: right)));
            int initial = findings.Count;
            if (!old.Locals.SequenceEqual(target.Locals))
            {
                static string Layout(TargetFingerprint t) =>
                    string.Join(", ", t.Locals.Select((type, i) => $"V_{i} {type}"));
                Review("AM165", "The original local slot layout changed.", Layout(old), Layout(target));
            }
            if (!old.CaptureStores.SequenceEqual(target.CaptureStores))
            {
                static string Stores(TargetFingerprint a, TargetFingerprint b) => string.Join(Environment.NewLine,
                    a.CaptureStores.Except(b.CaptureStores).Select(s => $"V_{s.Index} IL_{s.Offset:X4} {s.Context}"));
                Review("AM165", "The stores to captured locals or their input expressions changed.",
                    Stores(old, target), Stores(target, old));
            }
            var previous = old.Sites.ToDictionary(s => s.Offset);
            foreach (var site in target.Sites)
            {
                if (!previous.TryGetValue(site.Offset, out var prior) || prior.Context == site.Context) continue;
                bool local = localSites.Contains((target.Assembly, target.Method, site.Offset));
                Review(local ? "AM165" : "AM166", local ? "Local access or nearby instructions changed." :
                    "The instruction or its context changed.", prior.Context, site.Context, site.Offset);
            }
            if (initial == findings.Count && old.BodySha256 != target.BodySha256)
            {
                bool captures = capturing.Contains((target.Assembly, target.Method));
                Review(captures ? "AM165" : "AM167", captures ?
                    "The method body changed. Check the assignments reaching the captured locals." :
                    "The target method changed outside the visible site window. Check semantics and control flow.",
                    old.BodySha256, target.BodySha256);
            }
        }
    }

    // Index only after detecting drift. A site review concerns the exact instruction,
    // while a method review counts each current multi-site handler only once.
    private sealed class ReviewBindings(HookReport[] hooks)
    {
        private ILookup<(string, string), HookReport>? methods;
        private ILookup<(string, string, int), HookReport>? sites;

        internal AuditFinding Describe(AuditFinding finding)
        {
            IEnumerable<HookReport> current;
            if (finding.Offset is int offset)
            {
                sites ??= hooks.SelectMany(h => h.Offsets.Select(o => (h, o)))
                    .ToLookup(p => (p.h.TargetAssembly, p.h.Target, p.o), p => p.h);
                current = sites[(finding.Assembly!, finding.Target!, offset)];
            }
            else
            {
                methods ??= hooks.Where(h => h.Offsets.Length > 0).ToLookup(h => (h.TargetAssembly, h.Target));
                current = methods[(finding.Assembly!, finding.Target!)];
            }

            var matches = current.DistinctBy(h => (h.Mod, h.Id, h.Handler)).ToArray();
            var single = matches.Length == 1 ? matches[0] : null;
            string advice = finding.Code switch
            {
                "AM165" => "Use locals on both builds. Check slot types and the values reaching each read or capture.",
                "AM166" => "Compare the instructions before and after the upgrade. Check that the selector still reaches the intended operation.",
                _ => "Review the whole method, including its branches and exception handlers. Test the affected paths."
            };
            if (matches.Length > 1)
            {
                const int limit = 5;
                advice += $" {matches.Length} current handlers include " +
                    string.Join(", ", matches.Take(limit).Select(h => $"{h.Mod} / {h.Id} / {h.Handler}")) + ".";
                if (matches.Length > limit) advice += " See Sites[].Chain for the full list.";
            }
            return finding with { Mod = single?.Mod, Id = single?.Id, Handler = single?.Handler, Resolution = advice };
        }
    }

    private static void CompareEnvironment(EnvironmentReport before, EnvironmentReport after, List<AuditFinding> findings)
    {
        static string Inputs(EnvironmentReport e) => System.Text.Json.JsonSerializer.Serialize(
            new { e.Side, e.Flags, e.Services, e.ConfigPlugins, e.ServicePoints }, PlanSnapshot.Options);
        string old = Inputs(before), current = Inputs(after);
        if (old != current)
            findings.Add(new(FindingSeverity.Review, "AM326", "Host side, flags or planning extensions changed.",
                Before: old, After: current));

        static string? Details(TargetDecision? d) => d == null ? null :
            $"required={d.RequiredSide} apply={d.Apply} " + string.Join(" / ",
                d.Votes.Select(v => $"{v.Plugin}={v.Apply} ({v.Reason})"));
        var previous = before.Decisions.ToDictionary(d => d.Candidate);
        var next = after.Decisions.ToDictionary(d => d.Candidate);
        foreach (var c in previous.Keys.Union(next.Keys))
        {
            var a = previous.GetValueOrDefault(c);
            var b = next.GetValueOrDefault(c);
            // Ordinary target additions and removals have dedicated binding diagnostics.
            if (a == null && b!.Apply || b == null && a!.Apply) continue;
            if (a != null && b != null && a.Apply == b.Apply && a.RequiredSide == b.RequiredSide &&
                a.Votes.SequenceEqual(b.Votes)) continue;
            findings.Add(new(FindingSeverity.Review, "AM327", $"Selection decision changed for '{c.Id}'.",
                c.TargetAssembly, c.TargetType, Mod: c.Mod, Id: c.Id, Before: Details(a), After: Details(b)));
        }
    }

    private static void CompareSelections(PlanSnapshot before, PlanSnapshot after, List<AuditFinding> findings)
    {
        static (string, string, string, string, string, string, string?) Key(SelectionReport s) =>
            (s.Mod, s.Id, s.TargetAssembly, s.TargetType, s.PrimaryHandler ?? s.Handler, s.Method, s.Signature);
        static string? Describe(SelectionReport? s) => s == null ? null :
            $"{s.Selector} -> {s.Target ?? "(missing)"} group={s.Group} require={s.Require} allow={s.Allow} " +
            $"expect={s.Expect} ordinal={s.Ordinal} candidates={s.Candidates} selected={s.Selected}" +
            (s.PrimaryHandler == null ? "" : $" surrogate={s.Handler}") + (s.PointSpec == null ? "" : $" points={s.PointSpec}");
        var old = before.Selections.ToDictionary(Key);
        var next = after.Selections.ToDictionary(Key);
        foreach (var key in old.Keys.Union(next.Keys))
        {
            var left = old.GetValueOrDefault(key);
            var right = next.GetValueOrDefault(key);
            if (left == right) continue;
            var s = right ?? left!;
            if (left?.SliceSha256 != right?.SliceSha256)
            {
                static string? Ranges(SelectionReport? r) => r == null || r.Slices.Length == 0 ? null :
                    string.Join(" | ", r.Slices.Select(binding => binding.ToString()));
                findings.Add(new(FindingSeverity.Review, "AM303", "Slice binding, boundary or candidate offsets changed.",
                    s.TargetAssembly, s.Target ?? s.Selector, Mod: s.Mod, Id: s.Id, Handler: s.Handler,
                    Before: Ranges(left), After: Ranges(right)));
            }
            // Arrays are reference-equal on records. Slices were compared by their validated content above.
            if (left != null && right != null)
            {
                left = left with { Slices = right.Slices, SliceSha256 = right.SliceSha256 };
                if (left == right) continue;
            }
            if (left?.CustomPoint != right?.CustomPoint)
            {
                findings.Add(new(FindingSeverity.Review, "AM254", "Injection point provider, revision or argument changed.",
                    s.TargetAssembly, s.Target ?? s.Selector, Mod: s.Mod, Id: s.Id, Handler: s.Handler,
                    Before: left?.CustomPoint?.ToString(), After: right?.CustomPoint?.ToString()));
                if (left != null && right != null && left with { CustomPoint = right.CustomPoint } == right) continue;
            }
            findings.Add(new(FindingSeverity.Review, "AM198", "Selector, count or optional binding changed.",
                s.TargetAssembly, s.Target ?? s.Selector, Mod: s.Mod, Id: s.Id, Handler: s.Handler,
                Before: Describe(left), After: Describe(right)));
        }
        static (string, string, string, string, string) GroupKey(GroupReport g) => (g.Mod, g.Id, g.TargetAssembly, g.TargetType, g.Name);
        var priorGroups = before.Groups.ToDictionary(GroupKey);
        var groups = after.Groups.ToDictionary(GroupKey);
        foreach (var key in priorGroups.Keys.Union(groups.Keys))
        {
            var left = priorGroups.GetValueOrDefault(key);
            var right = groups.GetValueOrDefault(key);
            if (left == right) continue;
            var g = right ?? left!;
            findings.Add(new(FindingSeverity.Review, "AM198", $"Group '{g.Name}' or its binding count changed.",
                g.TargetAssembly, g.TargetType, Mod: g.Mod, Id: g.Id, Before: left?.ToString(), After: right?.ToString()));
        }
    }

    private static void CompareConstructors(ConstructorReport[] previous, ConstructorReport[] current, List<AuditFinding> findings)
    {
        static (string, string) Key(ConstructorReport c) => (c.TargetAssembly, c.Method);
        static string? Describe(ConstructorReport? c) => c == null ? null :
            $"{c.Kind} {c.Method} {c.Calls} synthesized={c.Synthesized} beforeFieldInit={c.BeforeFieldInit} sha256={c.BodySha256} " +
            string.Join(", ", c.Initializers.Select(i => $"{i.Mod}/{i.Id} P={i.Priority} {i.Field} sha256={i.BodySha256}"));
        var old = previous.ToDictionary(Key);
        var next = current.ToDictionary(Key);
        foreach (var key in old.Keys.Union(next.Keys))
        {
            var left = old.GetValueOrDefault(key);
            var right = next.GetValueOrDefault(key);
            if (left != null && right != null && left with { Initializers = right.Initializers } == right &&
                left.Initializers.SequenceEqual(right.Initializers)) continue;
            var ctor = right ?? left!;
            findings.Add(new(FindingSeverity.Review, "AM193", "Constructor chain, body or initialization changed.",
                ctor.TargetAssembly, ctor.Method, Before: Describe(left), After: Describe(right)));
        }
    }

    private static void CompareInterfaces(InterfaceReport[] previous, InterfaceReport[] current, List<AuditFinding> findings)
    {
        static (string, string, string, string, string, string) Key(InterfaceReport c) => (c.Mod, c.Id, c.TargetAssembly, c.TargetType, c.ContractAssembly, c.Contract);
        static string? Describe(InterfaceReport? c) => c == null ? null :
            $"{c.TargetAssembly} / {c.TargetType} implements [{c.ContractAssembly}]{c.Contract} prefix={c.Prefix ?? "(CLR)"} " +
            string.Join(", ", c.Slots.Select(s => $"{s.Method} -> {s.Implementation}"));
        var old = previous.ToDictionary(Key);
        var next = current.ToDictionary(Key);
        foreach (var key in old.Keys.Union(next.Keys))
        {
            var left = old.GetValueOrDefault(key);
            var right = next.GetValueOrDefault(key);
            if (left != null && right != null && left.TargetAssembly == right.TargetAssembly &&
                left.TargetType == right.TargetType && left.Prefix == right.Prefix && left.Slots.SequenceEqual(right.Slots)) continue;
            var contract = right ?? left!;
            findings.Add(new(FindingSeverity.Review, "AM185", "Implemented interface or dispatch bindings changed.",
                contract.TargetAssembly, contract.TargetType, Mod: contract.Mod, Id: contract.Id,
                Before: Describe(left), After: Describe(right)));
        }
    }

    private static void CompareMembers(MemberReport[] previous, MemberReport[] current, List<AuditFinding> findings)
    {
        static (string, string, string, string, string) Key(MemberReport m) => (m.Mod, m.Id, m.TargetAssembly, m.TargetType, m.Source);
        static string? Describe(MemberReport? m) => m == null ? null :
            $"{m.Kind} {m.TargetAssembly} / {m.TargetType} -> {m.TargetMethod ?? (m.Shadow?.DeclaringType ?? m.TargetType) + "::" + m.Name} " +
            (m.IsStatic ? "static" : "instance") + (m.IsReadOnly ? " readonly" : "") + (m.HasInitializer ? " initialized" : "") +
            (m.Shadow is { } s ? $" {s.Search} {s.PrimaryName} aliases=[{string.Join(", ", s.Aliases)}] prefix={s.Prefix}" +
                $" owner=[{s.DeclaringAssembly}]{s.DeclaringType} depth={s.Depth} {s.Visibility} virtual={s.IsVirtual}" : "") +
            (m.Unique == null ? "" : $" {m.Unique}") +
            (m.BodySha256 == null ? "" : $" sha256={m.BodySha256}");
        var old = previous.ToDictionary(Key);
        var next = current.ToDictionary(Key);
        foreach (var key in old.Keys.Union(next.Keys))
        {
            var left = old.GetValueOrDefault(key);
            var right = next.GetValueOrDefault(key);
            if (left == right || left?.Shadow is { } a && right?.Shadow is { } b &&
                a.Aliases.SequenceEqual(b.Aliases) && left with { Shadow = a with { Aliases = b.Aliases } } == right)
                continue;
            var m = right ?? left!;
            findings.Add(new(FindingSeverity.Review, "AM176", "Member binding or original method implementation changed.",
                m.TargetAssembly, m.TargetType, Mod: m.Mod, Id: m.Id, Handler: m.Source,
                Before: Describe(left), After: Describe(right)));
        }
    }

    private static void CompareHooks(HookReport[] previous, HookReport[] current, List<AuditFinding> findings)
    {
        static (string, string, string, string, string) Key(HookReport hook) =>
            (hook.Mod, hook.Id, hook.Handler, hook.TargetAssembly, hook.Target);
        var old = previous.ToDictionary(Key);
        var next = current.ToDictionary(Key);
        foreach (var key in old.Keys.Union(next.Keys))
        {
            var left = old.GetValueOrDefault(key);
            var right = next.GetValueOrDefault(key);
            var hook = right ?? left!;
            void Review(string code, string text, string? from, string? to) =>
                findings.Add(new(FindingSeverity.Review, code, text, hook.TargetAssembly, hook.Target,
                    Mod: hook.Mod, Id: hook.Id, Handler: hook.Handler, Before: from, After: to));

            static string Positions(HookReport h) => string.Join(", ", h.Offsets.Select(offset => $"IL_{offset:X4}")) +
                (h.Slice == null ? "" : $" (slice IL_{h.Slice.StartOffset:X4}..IL_{h.Slice.EndOffset:X4})");
            static string Describe(HookReport h) =>
                $"{h.TargetAssembly} / {h.Target} {h.Point} {h.Shift} {h.Access} " +
                $"P={h.Priority} O={h.Order} cancellable={h.Cancellable} callback={h.CallbackId} cancelOnSet={h.CancelOnSet} direct={h.DirectResult} receiver={h.CaptureReceiver} merged={h.Merged}" +
                (h.Operation == null ? "" : $" operation={h.Operation}") +
                (h.ArrayType == null ? "" : $" array={h.ArrayType} context={h.ArrayContext}") +
                (h.ArgumentIndex is int arg ? $" arg={arg}" : "") +
                (h.LocalIndex is int slot ? $" {h.LocalAccess} V_{slot} typeOrdinal={h.LocalTypeOrdinal} {h.LocalSymbol}" : "") +
                (h.CapturedLocals.Length == 0 ? "" : " capture=" + string.Join(", ", h.CapturedLocals.Select(c => $"V_{c.Index} {c.Type} writable={c.Writable} typeOrdinal={c.TypeOrdinal} {c.Symbol}"))) +
                (h.Shares == null ? "" : " share=" + string.Join(", ", h.Shares.AsEnumerable())) +
                (h.Assignments.Length == 0 ? "" : " assignments=" + string.Join(", ", h.Assignments)) +
                (h.ModifiedArguments.Length == 0 ? "" : " ref=" + string.Join(", ", h.ModifiedArguments)) +
                (h.Members.Length == 0 ? "" : " " + string.Join(", ", h.Members));
            if (left?.GenericBinding?.Helper != right?.GenericBinding?.Helper)
                Review("AM335", "Closed generic binding changed.", left?.GenericBinding?.Helper, right?.GenericBinding?.Helper);
            if (left == null || right == null)
            {
                Review("AM163", left == null ? "Handler added." : "Handler removed.",
                    left == null ? null : Describe(left), right == null ? null : Describe(right));
                continue;
            }
            if (left.Target != right.Target || left.TargetAssembly != right.TargetAssembly || left.Merged != right.Merged ||
                left.Operation != right.Operation || left.ArrayType != right.ArrayType || left.ArrayContext != right.ArrayContext ||
                left.Point != right.Point || left.Shift != right.Shift || left.Access != right.Access ||
                left.Priority != right.Priority || left.Order != right.Order || left.DirectResult != right.DirectResult ||
                left.CallbackId != right.CallbackId || left.CancelOnSet != right.CancelOnSet ||
                left.Cancellable != right.Cancellable || left.CaptureReceiver != right.CaptureReceiver ||
                left.ArgumentIndex != right.ArgumentIndex || left.LocalIndex != right.LocalIndex || left.LocalTypeOrdinal != right.LocalTypeOrdinal ||
                left.LocalSymbol != right.LocalSymbol || !left.CapturedLocals.SequenceEqual(right.CapturedLocals) ||
                !(left.Shares ?? []).SequenceEqual(right.Shares ?? []) ||
                !left.Assignments.SequenceEqual(right.Assignments) ||
                !left.ModifiedArguments.SequenceEqual(right.ModifiedArguments) ||
                left.LocalAccess != right.LocalAccess || !left.Members.SequenceEqual(right.Members))
                Review("AM163", "Handler target, selection or dispatch options changed.", Describe(left), Describe(right));
            if (!left.Offsets.SequenceEqual(right.Offsets) || left.Slice != right.Slice)
                Review("AM164", "Selected offsets or slice boundaries moved.", Positions(left), Positions(right));
        }
    }
}
