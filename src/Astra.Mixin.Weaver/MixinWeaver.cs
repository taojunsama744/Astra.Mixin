using Mono.Cecil;

namespace Astra.Mixin.Weaver;

/// <summary>Reads metadata without loading the host or the mods. No input file is modified.</summary>
public static class MixinWeaver
{
    public static WeaveResult Weave(string hostPath, params string[] modPaths) =>
        Weave(new WeaveRequest(hostPath, modPaths, []));

    public static WeaveResult Weave(WeaveRequest request) => Compile(request, null)!;

    /// <summary>Collect conflicts and changes without executing the host or any handler.</summary>
    public static AuditReport Audit(WeaveRequest request, PlanSnapshot? baseline = null)
    {
        var audit = new AuditCollector(Path.GetFileNameWithoutExtension(request.HostPath));
        try
        {
            var result = Compile(request, audit);
            if (result != null && baseline != null)
            {
                PlanComparison.Compare(baseline, result.Snapshot(), audit.Findings);
                audit.ComparedToBaseline = true;
            }
        }
        catch (MixinException e) { audit.Error(e); }
        return audit.Finish();
    }

    private static WeaveResult? Compile(WeaveRequest request, AuditCollector? audit)
    {
        using var graph = new AssemblyGraph();
        try
        {
            PlanningSession.Validate(request);
            if (request.ProfilePath != null && request.ModPaths.Count != 0)
                throw new MixinException("AM247", "Use either ProfilePath or explicit mod paths.");
            var profile = request.ProfilePath == null ? null : PluginProfiles.Read(request.ProfilePath, audit);
            // A failed dependency audit must never fall through to the explicit-DLL path.
            if (request.ProfilePath != null && profile == null) return null;
            if (audit != null) audit.Profile = profile?.Profile;
            var host = graph.Entry(request.HostPath);
            if (audit != null) audit.Host = host.Name;
            var mods = profile?.Open(graph, host.Name) ??
                request.ModPaths.Select(graph.Entry).OrderBy(m => m.Name, StringComparer.Ordinal).ToArray();
            graph.Discover(host, mods, request.LibraryDirectories, request.HostModules);
            profile?.CheckDeclarations(mods);
            var (refmaps, modImages) = Refmaps.Apply(graph, mods, request);
            if (audit != null) audit.Refmaps = refmaps;

            var dependencies = graph.Dependencies.ToArray();
            var merges = new List<Planner.MemberPlan>();
            var lifecycle = new Planner.LifecyclePlan();
            var originalHash = host.Image.Sha256;
            var context = new MixinContext(request.Environment, host.Name, host.Definition.Name.Version.ToString(),
                originalHash, refmaps.FirstOrDefault()?.Environment,
                Array.AsReadOnly(mods.Select(m => m.Name).ToArray()),
                Array.AsReadOnly(profile?.Profile.Features.ToArray() ?? []));
            using var session = new PlanningSession(context, audit);
            session.Initialize(request);
            var selections = new Planner.SelectionPlan(session, graph);
            session.Load();
            var sources = new ConflictSources(graph.Symbols);
            var hooks = Planner.Build(graph, mods.Select(m => m.Definition), audit, merges, lifecycle, selections, profile, sources);
            AuditFinding[] shared = [
                .. request.ReportSharedWrites || request.StrictReturns
                    ? SharedReturns.Inspect(hooks, request.StrictReturns, sources) : [],
                .. request.ReportSharedWrites || request.StrictExpressions || audit != null
                    ? SharedExpressions.Inspect(hooks, request.StrictExpressions, sources) : []
            ];
            var denied = shared.FirstOrDefault(f => f.Severity == FindingSeverity.Error);
            if (audit == null && denied != null)
                throw new MixinException(denied.Code, SharedReturns.Describe(denied));
            var bindings = selections.Reports.ToArray();
            var groups = selections.Groups.ToArray();
            lifecycle.Prepare(merges, hooks, audit, profile);
            var constructors = lifecycle.Reports.ToArray();
            var members = merges.SelectMany(m => m.Reports).ToArray();
            var interfaces = merges.SelectMany(m => m.Interfaces).ToArray();
            var reports = hooks.Select(h => h.Report()).ToArray();
            var byMethod = hooks.ToLookup(h => h.Target);
            var fingerprints = byMethod.Select(TargetFingerprint.Capture).ToArray();
            if (audit != null)
            {
                audit.MixinTargets = selections.MixinTargets.ToArray();
                audit.Hooks = reports;
                audit.Selections = bindings;
                audit.Groups = groups;
                audit.Members = members;
                audit.Interfaces = interfaces;
                audit.Constructors = constructors;
                audit.Targets = fingerprints;
                bool blocked = audit.Findings.Count != 0 || denied != null;
                audit.Findings.AddRange(shared);
                if (blocked) return null;
            }
            var targets = hooks.Select(h => h.Target.Module.Assembly)
                .Concat(merges.Select(m => m.Target.Module.Assembly)).ToHashSet();

            // Validate the whole request before mutating even a single method.
            foreach (var input in dependencies.Prepend(host))
                if (targets.Contains(input.Definition)) input.CheckWritable();
            session.Complete();
            foreach (var merge in merges) merge.Apply();
            lifecycle.Apply();
            foreach (var group in byMethod)
                Emitter.Apply(group.Key, group.ToArray());
            GenericProjection.Install(hooks);

            ModuleImage Output(AssemblyGraph.Input input)
            {
                if (!targets.Contains(input.Definition)) return input.Image;
                var ctor = input.Definition.MainModule.ImportReference(typeof(WovenAttribute).GetConstructor(Type.EmptyTypes)!);
                input.Definition.CustomAttributes.Add(new CustomAttribute(ctor));
                // Start near the input size, but do not reserve space for arbitrary file padding.
                using var output = new MemoryStream(Math.Min(input.Image.Bytes.Length, 1024 * 1024));
                input.Definition.Write(output, new WriterParameters { DeterministicMvid = true });
                return input.Image with { Bytes = output.ToArray() };
            }

            return new WeaveResult(Output(host), originalHash, modImages, reports)
            {
                SharedWrites = shared,
                Environment = session.Report,
                Profile = profile?.Profile,
                Refmaps = refmaps,
                MixinTargets = selections.MixinTargets.ToArray(),
                Targets = fingerprints,
                Selections = bindings,
                Groups = groups,
                Members = members,
                Interfaces = interfaces,
                Constructors = constructors,
                Dependencies = dependencies.Select(d => new DependencyImage(Output(d),
                    d.Definition.Name.Version.ToString(), d.Image.Sha256, graph.Hosts.ContainsKey(d.Name),
                    targets.Contains(d.Definition))).ToArray()
            };
        }
        catch (Exception e) when (e is BadImageFormatException or AssemblyResolutionException or ResolutionException)
        {
            throw new MixinException("AM106", $"Cannot resolve metadata while weaving '{request.HostPath}': {e.Message}", e);
        }
    }
}
