namespace Astra.Mixin.Weaver;

public sealed record ExtensionReport(string Id, string Provider, Guid ModuleVersionId, string Revision, string? Service);
public sealed record VoteReport(string Plugin, bool Apply, string Reason);
public sealed record TargetDecision(MixinCandidate Candidate, MixinSide RequiredSide, bool Apply, VoteReport[] Votes);

/// <summary>Inputs and ordered decisions for an individual weave, including skipped targets.</summary>
public sealed record EnvironmentReport(MixinSide Side, string[] Flags, ExtensionReport[] Services,
    ExtensionReport[] ConfigPlugins, ExtensionReport[] ServicePoints, TargetDecision[] Decisions)
{
    internal static EnvironmentReport Empty => new(MixinSide.Any, [], [], [], [], []);
    // '$' is not a valid extension ID. Keep skips visible in existing format-17 decisions.
    internal static readonly VoteReport MissingOptional = new("$optional", false, "Optional host class is absent.");

    internal static bool ValidLabel(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);

    internal static bool ValidFlags(IEnumerable<string> flags) =>
        flags.All(PluginProfiles.ValidId) && flags.SequenceEqual(flags.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
}

/// <summary>One invocation owns the factories' products and the registrations made during Configure.</summary>
internal sealed class PlanningSession(MixinContext context, AuditCollector? audit) : IDisposable
{
    private readonly List<ExtensionReport> _services = [];
    private readonly List<ExtensionReport> _plugins = [];
    private readonly List<ExtensionReport> _servicePoints = [];
    private readonly List<IMixinConfigPlugin> _rules = [];
    private readonly List<InjectionPoint> _points = [];
    private readonly List<TargetDecision> _decisions = [];
    private readonly List<IDisposable> _owned = [];
    private readonly HashSet<object> _instances = new(ReferenceEqualityComparer.Instance);

    public MixinEnvironment Environment => context.Environment;
    public IReadOnlyList<InjectionPoint> Points => _points;
    public EnvironmentReport Report => new(Environment.Side, Environment.Flags.ToArray(), _services.ToArray(),
        _plugins.ToArray(), _servicePoints.ToArray(), _decisions.ToArray());

    internal static void Validate(WeaveRequest request)
    {
        if (request.Environment == null || !Enum.IsDefined(request.Environment.Side) ||
            !EnvironmentReport.ValidFlags(request.Environment.Flags) || request.ConfigPlugins == null || request.Services == null)
            throw new MixinException("AM320", "Expected a known side, distinct lowercase dotted flags and non-null extension lists.");
        if (request.InjectionPoints == null)
            throw new MixinException("AM250", "InjectionPoints must be a list.");
    }

    private void Own(object? extension)
    {
        if (extension == null || !_instances.Add(extension))
            throw new MixinException("AM321", "An extension must be non-null and registered once in this request.");
        if (extension is IDisposable resource) _owned.Add(resource);
    }

    private static ExtensionReport Describe(object extension, string id, string revision, string? service,
        List<ExtensionReport> entries)
    {
        var type = extension.GetType();
        if (!PluginProfiles.ValidId(id) || !EnvironmentReport.ValidLabel(revision) || entries.Any(e => e.Id == id))
            throw new MixinException("AM321", $"Invalid or duplicate extension ID or revision for '{id}' ({type.FullName}).");
        var entry = new ExtensionReport(id, $"{type.Assembly.GetName().Name}/{type.FullName}",
            type.Module.ModuleVersionId, revision, service);
        entries.Add(entry);
        return entry;
    }

    private void Register(IMixinConfigPlugin plugin, string? service)
    {
        Own(plugin);
        Describe(plugin, plugin.Id, plugin.Revision, service, _plugins);
        _rules.Add(plugin);
    }

    private sealed class Registry(PlanningSession owner, string id) : IMixinRegistry
    {
        private readonly int _thread = System.Environment.CurrentManagedThreadId;
        public bool Closed { get; set; }
        private void Check()
        {
            if (Closed || _thread != System.Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("Use the registry only inside the synchronous Configure call.");
        }

        public void Add(IMixinConfigPlugin plugin)
        {
            Check();
            owner.Register(plugin, id);
        }

        public void Add(InjectionPoint point)
        {
            Check();
            owner.Own(point);
            Describe(point, point.Id, point.Revision, id, owner._servicePoints);
            owner._points.Add(point);
        }
    }

    public void Initialize(WeaveRequest request)
    {
        var plugins = request.ConfigPlugins.ToArray();
        var services = request.Services.ToArray();
        _points.AddRange(request.InjectionPoints);
        foreach (var point in _points)
            if (point != null) _instances.Add(point); // Directly supplied points remain caller-owned.
        foreach (var create in plugins)
        {
            try { Register(create(), null); }
            catch (Exception e) when (e is not MixinException)
            {
                throw Failure("AM323", "Config plugin creation", e);
            }
        }
        foreach (var create in services)
        {
            string stage = "Service creation";
            try
            {
                var service = create();
                Own(service);
                var info = Describe(service, service.Id, service.Revision, null, _services);
                stage = $"Service '{info.Id}' Configure";
                var registry = new Registry(this, info.Id);
                try { service.Configure(context, registry); }
                finally { registry.Closed = true; }
            }
            catch (Exception e) when (e is not MixinException)
            {
                throw Failure("AM322", stage, e);
            }
        }
    }

    public void Load()
    {
        for (int i = 0; i < _rules.Count; i++)
        {
            try { _rules[i].OnLoad(context); }
            catch (Exception e) { throw Failure("AM323", $"Config plugin '{_plugins[i].Id}' OnLoad", e); }
        }
    }

    public bool Allows(MixinCandidate candidate, MixinSide required, bool missingOptional = false)
    {
        if (!Enum.IsDefined(required))
            throw new MixinException("AM320", $"Invalid side on '{candidate.Id}'.");
        bool apply = required == MixinSide.Any || required == Environment.Side;
        List<VoteReport> votes = [];
        if (apply && missingOptional)
        {
            votes.Add(EnvironmentReport.MissingOptional);
            apply = false;
        }
        for (int i = 0; apply && i < _rules.Count; i++)
        {
            var id = _plugins[i].Id;
            try
            {
                var vote = _rules[i].ShouldApplyMixin(context, candidate);
                if (vote == null || !EnvironmentReport.ValidLabel(vote.Reason))
                    throw new InvalidOperationException("Return a vote with a non-blank, single-line public reason.");
                votes.Add(new(id, vote.Apply, vote.Reason));
                apply = vote.Apply;
            }
            catch (Exception e)
            {
                throw Failure("AM323", $"Config plugin '{id}' ShouldApplyMixin for {candidate.Id} -> " +
                    $"[{candidate.TargetAssembly}]{candidate.TargetType}", e);
            }
        }
        _decisions.Add(new(candidate, required, apply, votes.ToArray()));
        return apply;
    }

    public void Complete()
    {
        var selected = Array.AsReadOnly(_decisions.Where(d => d.Apply).Select(d => d.Candidate).ToArray());
        for (int i = 0; i < _rules.Count; i++)
        {
            try { _rules[i].OnPlanReady(context, selected); }
            catch (Exception e) { throw Failure("AM323", $"Config plugin '{_plugins[i].Id}' OnPlanReady", e); }
        }
        // A teardown failure must block export before any edits are made.
        if (Release() is { } error) throw error;
    }

    private static MixinException Failure(string code, string stage, Exception error) =>
        new(code, $"{stage} failed: {error.GetBaseException().Message}", error);

    private MixinException? Release()
    {
        MixinException? first = null;
        for (int i = _owned.Count - 1; i >= 0; i--)
            try { _owned[i].Dispose(); }
            catch (Exception e) { first ??= Failure("AM325", $"{_owned[i].GetType().FullName} Dispose", e); }
        _owned.Clear();
        return first;
    }

    public void Dispose()
    {
        // Preserve an earlier planning exception. Audits can show both failures.
        if (Release() is { } error) audit?.Error(error);
        if (audit != null) audit.Environment = Report;
    }
}
