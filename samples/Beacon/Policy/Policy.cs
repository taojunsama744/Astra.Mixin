using Astra.Mixin;

namespace Beacon;

// Planning code depends only on the contract. The exported host does not load it.
public sealed class DisplayService : IMixinService
{
    public string Id => "beacon.service";

    public void Configure(MixinContext context, IMixinRegistry registry)
    {
        registry.Add(new DisplayRule());
        registry.Add(new TicketLine());
    }
}

public sealed class DisplayRule : IMixinConfigPlugin
{
    public string Id => "beacon.rollout";

    public MixinVote ShouldApplyMixin(MixinContext context, MixinCandidate candidate) =>
        candidate.Id == "beacon.display" && candidate.TargetType == "Beacon.Kiosk" && !context.Environment.HasFlag("kiosk")
            ? MixinVote.Skip("Kiosk rollout is closed")
            : MixinVote.Allow("Enabled for this display");

    public void OnPlanReady(MixinContext context, IReadOnlyList<MixinCandidate> selected)
    {
        if (context.Environment.HasFlag("require-both") && selected.Count(c => c.Id == "beacon.display") != 2)
            throw new InvalidOperationException("Both displays must participate.");
    }
}

public sealed class TicketLine() : InjectionPoint("beacon.line")
{
    public override IEnumerable<int> Find(InjectionPointContext context)
    {
        if (context.Candidates.Count != 2) throw new InvalidOperationException("Expected two ticket lines.");
        return [context.Candidates[context.Environment.HasFlag("evening") ? 1 : 0].Offset];
    }
}

// Optional direct plugin. It runs before any plugins registered by services.
public sealed class Maintenance : IMixinConfigPlugin
{
    public string Id => "beacon.maintenance";
    public MixinVote ShouldApplyMixin(MixinContext context, MixinCandidate candidate) =>
        candidate.TargetType == "Beacon.Board" ? MixinVote.Skip("Board <maintenance>") : MixinVote.Allow("Ready");
}
