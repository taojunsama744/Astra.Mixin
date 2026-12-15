namespace Astra.Mixin.Weaver;

public sealed partial record PlanSnapshot
{
    private void ValidateEnvironment(HashSet<string> mods)
    {
        var env = Environment;
        Require(Enum.IsDefined(env.Side) && EnvironmentReport.ValidFlags(env.Flags), "invalid environment side or flags");
        var services = new HashSet<string>(StringComparer.Ordinal);
        var plugins = new HashSet<string>(StringComparer.Ordinal);
        var points = new HashSet<string>(StringComparer.Ordinal);

        void Extensions(ExtensionReport[] values, HashSet<string> ids, bool isService, bool isPoint)
        {
            foreach (var item in values)
                Require(item != null && PluginProfiles.ValidId(item.Id) && ids.Add(item.Id) &&
                    item.ModuleVersionId != Guid.Empty && EnvironmentReport.ValidLabel(item.Provider) &&
                    EnvironmentReport.ValidLabel(item.Revision) &&
                    (item.Service == null ? !isPoint : !isService && services.Contains(item.Service)), "invalid planning extension");
        }

        Extensions(env.Services, services, true, false);
        Extensions(env.ConfigPlugins, plugins, false, false);
        Extensions(env.ServicePoints, points, false, true);
        var registered = env.ServicePoints.ToDictionary(p => p.Id);
        foreach (var s in Selections)
            if (s.CustomPoint is { } point && registered.TryGetValue(point.Id, out var provider))
                Require(provider.Provider == point.Provider && provider.ModuleVersionId == point.ModuleVersionId &&
                    provider.Revision == point.Revision, "service point identity mismatch");

        var declarations = new Dictionary<string, (string, string, MixinSide)>(StringComparer.Ordinal);
        var templates = new Dictionary<(string, string), string>();
        var seen = new HashSet<MixinCandidate>();
        var selected = new HashSet<MixinCandidate>();
        foreach (var decision in env.Decisions)
        {
            Require(decision != null && decision.Candidate != null && Enum.IsDefined(decision.RequiredSide),
                "invalid environment decision");
            var d = decision!;
            var c = d.Candidate!;
            var owner = (c.Mod, c.MixinType, d.RequiredSide);
            Require(mods.Contains(c.Mod) && !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.MixinType) &&
                !string.IsNullOrWhiteSpace(c.TargetAssembly) && !string.IsNullOrWhiteSpace(c.TargetType) && seen.Add(c) &&
                (declarations.TryAdd(c.Id, owner) || declarations[c.Id] == owner) &&
                (templates.TryAdd((c.Mod, c.MixinType), c.Id) || templates[(c.Mod, c.MixinType)] == c.Id),
                "inconsistent mixin candidate");
            bool allowed = d.RequiredSide == MixinSide.Any || d.RequiredSide == env.Side;
            if (d.Votes is [var only] && only == EnvironmentReport.MissingOptional)
            {
                Require(allowed && !d.Apply && OptionalTargetName.Valid(c.TargetAssembly, c.TargetType.Replace('/', '+')),
                    "invalid optional target skip");
                continue;
            }
            int i = 0;
            foreach (var vote in d.Votes)
            {
                Require(allowed && i < env.ConfigPlugins.Length && vote != null &&
                    vote.Plugin == env.ConfigPlugins[i++].Id && EnvironmentReport.ValidLabel(vote.Reason), "invalid plugin vote");
                allowed = vote!.Apply;
            }
            Require(allowed == d.Apply && (!allowed || i == env.ConfigPlugins.Length), "incomplete or inconsistent voting");
            if (d.Apply) selected.Add(c);
        }
        Require(selected.SetEquals(MixinTargets.Select(t =>
            new MixinCandidate(t.Mod, t.Id, t.MixinType, t.TargetAssembly, t.TargetType))), "decision and target disagree");
        Require(mods.SetEquals(seen.Select(c => c.Mod)), "missing decisions for a mod");
    }
}
