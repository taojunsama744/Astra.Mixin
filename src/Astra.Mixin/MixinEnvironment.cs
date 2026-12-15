namespace Astra.Mixin;

/// <summary>Any is a neutral host or an unrestricted declaration. A neutral host accepts only unrestricted declarations.</summary>
public enum MixinSide
{
    /// <summary>Use unrestricted mixins only in a neutral environment.</summary>
    Any,
    /// <summary>Select client-side declarations.</summary>
    Client,
    /// <summary>Select server-side declarations.</summary>
    Server
}

/// <summary>Immutable inputs for one planning request. No ambient or process-wide state.</summary>
public sealed class MixinEnvironment
{
    /// <summary>Create an environment with an optional side and a copied, ordered set of flag names.</summary>
    public MixinEnvironment(MixinSide side = MixinSide.Any, IEnumerable<string>? flags = null)
    {
        Side = side;
        Flags = Array.AsReadOnly((flags ?? []).Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>The side of the host selecting this mixin.</summary>
    public MixinSide Side { get; }
    /// <summary>The flag names in ordinal order for this request.</summary>
    public IReadOnlyList<string> Flags { get; }
    /// <summary>Check a case-sensitive flag name using ordinal comparison.</summary>
    public bool HasFlag(string name) => Flags.Contains(name, StringComparer.Ordinal);
}

/// <summary>Read-only host and configuration metadata, without access to mutable modules.</summary>
public sealed record MixinContext(MixinEnvironment Environment, string Host, string HostVersion, string HostSha256,
    string? MappingEnvironment, IReadOnlyList<string> Mods, IReadOnlyList<string> ProfileFeatures);

/// <summary>One declaration on one runtime target, after name mapping.</summary>
public sealed record MixinCandidate(string Mod, string Id, string MixinType, string TargetAssembly, string TargetType);

/// <summary>The reason is public and appears in plans, diffs and diagnostics.</summary>
public sealed record MixinVote(bool Apply, string Reason)
{
    /// <summary>Approve the candidate with a reason suitable for the public plan.</summary>
    public static MixinVote Allow(string reason) => new(true, reason);
    /// <summary>Skip this candidate and record the reason in the plan.</summary>
    public static MixinVote Skip(string reason) => new(false, reason);
}

/// <summary>Identifies a request-local extension in plans and upgrade reports.</summary>
public interface IMixinExtension
{
    /// <summary>A stable extension ID used to attribute decisions in diagnostics.</summary>
    string Id { get; }
    /// <summary>Change the revision when a change in policy needs a new review.</summary>
    string Revision => "1";
}

/// <summary>Trusted planning code. All plugins must agree to apply a candidate. The first skip ends voting.</summary>
public interface IMixinConfigPlugin : IMixinExtension
{
    /// <summary>Initialize the policy once before the planner offers any candidate.</summary>
    void OnLoad(MixinContext context) { }
    /// <summary>Vote on the current mixin and target. A skip ends voting for this pair.</summary>
    MixinVote ShouldApplyMixin(MixinContext context, MixinCandidate candidate);
    /// <summary>Called after successful planning, before mutation. Throw to reject the whole request.</summary>
    void OnPlanReady(MixinContext context, IReadOnlyList<MixinCandidate> selected) { }
}

/// <summary>Available only during the call to IMixinService.Configure.</summary>
public interface IMixinRegistry
{
    /// <summary>Register a configuration policy for this request.</summary>
    void Add(IMixinConfigPlugin plugin);
    /// <summary>Register a named instruction selector for this request.</summary>
    void Add(InjectionPoint point);
}

/// <summary>Trusted, request-local provider of configuration plugins and injection points.</summary>
public interface IMixinService : IMixinExtension
{
    /// <summary>Register the policies and selectors for this request before planning starts.</summary>
    void Configure(MixinContext context, IMixinRegistry registry);
}
