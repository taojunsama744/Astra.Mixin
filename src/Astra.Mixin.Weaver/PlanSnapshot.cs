using System.Text.Json;
using System.Text.Json.Serialization;
using Astra.Mixin.Patterns;

namespace Astra.Mixin.Weaver;

public sealed record PlanMod(string Name, string Sha256);
public sealed record PlanDependency(string Name, string Version, bool IsHostLibrary, bool Woven,
    string OriginalSha256, string OutputSha256);

/// <summary>The JSON contract used by plan --json, exported astra-plan.json and upgrade checks.</summary>
public sealed partial record PlanSnapshot(string Host, string OriginalSha256, string OutputSha256, PlanMod[] Mods,
    PlanDependency[] Dependencies, HookReport[] Hooks, int SchemaVersion, TargetFingerprint[] Targets,
    MemberReport[] Members, InterfaceReport[] Interfaces, ConstructorReport[] Constructors,
    SelectionReport[] Selections, GroupReport[] Groups)
{
    public const int CurrentSchema = 21;

    [JsonRequired] public EnvironmentReport Environment { get; init; } = EnvironmentReport.Empty;

    [JsonRequired]
    public PluginProfile? Profile { get; init; }

    [JsonRequired] public MixinTargetReport[] MixinTargets { get; init; } = [];
    [JsonRequired] public RefmapReport[] Refmaps { get; init; } = [];

    internal static readonly JsonSerializerOptions Options = ReportJson.CreateOptions();
    private static readonly JsonSerializerOptions InputOptions = CreateInputOptions();

    private static JsonSerializerOptions CreateInputOptions()
    {
        var options = ReportJson.CreateOptions();
        options.Converters.Insert(0, new SingleEnumNameConverter());
        return options;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static PlanSnapshot Parse(string json)
    {
        try
        {
            var snapshot = JsonSerializer.Deserialize<PlanSnapshot>(json, InputOptions)
                ?? throw new JsonException("Expected an object.");
            snapshot.Validate();
            return snapshot;
        }
        catch (JsonException e)
        {
            string location = e.Path is { Length: > 0 } path && !e.Message.Contains(path, StringComparison.Ordinal)
                ? $" at {path}" : "";
            throw new MixinException("AM160", $"Invalid plan{location}. Regenerate with this CLI's plan --json on the original inputs. {e.Message}", e);
        }
    }

    /// <summary>Compare the exact plan to be executed or exported, without reopening input files.</summary>
    public AuditReport CompareTo(PlanSnapshot baseline)
    {
        Validate();
        var review = new AuditCollector(Host)
        {
            Hooks = Hooks,
            Targets = Targets,
            Members = Members,
            Interfaces = Interfaces,
            Constructors = Constructors,
            Selections = Selections,
            Groups = Groups,
            Environment = Environment,
            Profile = Profile,
            MixinTargets = MixinTargets,
            Refmaps = Refmaps,
            ComparedToBaseline = true
        };
        PlanComparison.Compare(baseline, this, review.Findings);
        return review.Finish();
    }

    private static bool Hash(string value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static void Require(bool valid, string what)
    {
        if (!valid) throw new MixinException("AM160", $"Invalid plan snapshot: {what}. Regenerate with plan --json on the original inputs.");
    }

    internal void Validate()
    {
        Require(SchemaVersion is 17 or 18 or 19 or 20 or CurrentSchema, "unsupported schema");
        Require(!string.IsNullOrWhiteSpace(Host) && Hash(OriginalSha256) && Hash(OutputSha256), "host identity");
        var inputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Host };
        var mods = new HashSet<string>(StringComparer.Ordinal);
        var hosts = new HashSet<string>(StringComparer.Ordinal) { Host };
        foreach (var mod in Mods)
        {
            Require(mod != null && !string.IsNullOrWhiteSpace(mod.Name) && Hash(mod.Sha256) &&
                inputs.Add(mod.Name) && mods.Add(mod.Name), "duplicate or incomplete mod");
        }
        foreach (var lib in Dependencies)
        {
            Require(lib != null && !string.IsNullOrWhiteSpace(lib.Name) && Hash(lib.OriginalSha256) &&
                Hash(lib.OutputSha256) && inputs.Add(lib.Name), "duplicate or incomplete dependency");
            if (lib!.IsHostLibrary) hosts.Add(lib.Name);
        }
        var mapped = new HashSet<string>(StringComparer.Ordinal);
        string? environment = null;
        foreach (var map in Refmaps)
        {
            Require(map != null && Mapping.MapDocument.ValidEnvironment(map.Environment) &&
                (environment ??= map.Environment) == map.Environment && mapped.Add(map.Mod) &&
                Mods.Any(m => m.Name == map.Mod && m.Sha256 == map.OutputSha256) &&
                Hash(map.OriginalSha256) && Hash(map.MappingSha256) && map.Entries.Length > 0 &&
                map.Entries.All(e => e != null && e.Kind is "Type" or "Method" or "Field" &&
                    !string.IsNullOrWhiteSpace(e.Source) && !string.IsNullOrWhiteSpace(e.Target)) &&
                map.Entries.Any(e => e.Kind == "Type") && map.Entries.Distinct().Count() == map.Entries.Length &&
                map.MappingSha256 == RefmapReport.Digest(map.Mod, map.Environment, map.Entries),
                "invalid refmap environment, plugin, entries or digest");
        }
        Require(Mods.Where(m => mapped.Contains(m.Name)).Select(m => m.Name).SequenceEqual(Refmaps.Select(m => m.Mod)),
            "unexpected refmap order");
        var handlers = new HashSet<(string, string, string, string, string)>();
        var expected = new Dictionary<(string, string), HashSet<int>>();
        foreach (var hook in Hooks)
        {
            Require(hook != null && mods.Contains(hook.Mod) && hosts.Contains(hook.TargetAssembly) &&
                !string.IsNullOrWhiteSpace(hook.Id) && !string.IsNullOrWhiteSpace(hook.Target) &&
                !string.IsNullOrWhiteSpace(hook.Handler) && handlers.Add((hook.Mod, hook.Id, hook.Handler, hook.TargetAssembly, hook.Target)) &&
                hook.Sites > 0 && hook.Offsets.Length == hook.Sites && hook.Offsets.All(o => o >= 0) &&
                hook.Offsets.Distinct().Count() == hook.Sites && hook.Members.All(m => m != null) &&
                (hook.Members.Length == 0 || hook.Members.Length == hook.Sites), "invalid or duplicate hook");
            var key = (hook!.TargetAssembly, hook.Target);
            if (!expected.TryGetValue(key, out var offsets)) expected.Add(key, offsets = []);
            offsets.UnionWith(hook.Offsets);
        }
        var declarations = new HashSet<(string, string, string, string, string)>();
        var names = new HashSet<(string, string, string)>();
        var replacements = new HashSet<(string, string)>();
        var overrides = new HashSet<(string, string, string)>();
        foreach (var m in Members)
        {
            Require(m != null && Enum.IsDefined(m.Kind) && mods.Contains(m.Mod) && hosts.Contains(m.TargetAssembly) &&
                !string.IsNullOrWhiteSpace(m.Id) && !string.IsNullOrWhiteSpace(m.Source) &&
                !string.IsNullOrWhiteSpace(m.TargetType) && !string.IsNullOrWhiteSpace(m.Name) &&
                declarations.Add((m.Mod, m.Id, m.TargetAssembly, m.TargetType, m.Source)) && (!m.IsReadOnly || m.Kind is MemberKind.ShadowField or MemberKind.UniqueField) &&
                (!m.HasInitializer || m.Kind == MemberKind.UniqueField),
                "invalid or duplicate member");
            if (m!.Kind is MemberKind.UniqueProperty or MemberKind.UniqueEvent)
                Require(SchemaVersion >= 19 && m.Source.StartsWith(m.Kind == MemberKind.UniqueProperty ? "property " : "event ",
                    StringComparison.Ordinal), "property or event requires schema 19 and a matching metadata row");
            ValidateMember(m, hosts);
            if (m.Kind >= MemberKind.NestedType) Require(SchemaVersion >= 21, "advanced members require schema 21");
            if (m.Kind is MemberKind.ShadowMethod or MemberKind.Overwrite or MemberKind.VirtualOverride)
            {
                Require(m.BodySha256 != null && Hash(m.BodySha256) && m.TargetMethod != null &&
                    m.TargetMethod.Contains($" {m.Shadow?.DeclaringType ?? m.TargetType}::{m.Name}(", StringComparison.Ordinal), "method binding");
                if (m.Kind == MemberKind.Overwrite)
                    Require(replacements.Add((m.TargetAssembly, m.TargetMethod!)) &&
                        !expected.ContainsKey((m.TargetAssembly, m.TargetMethod!)), "conflicting overwrite");
                if (m.Kind == MemberKind.VirtualOverride)
                    Require(m.Shadow is { Depth: > 0, IsVirtual: true, Search: ShadowSearch.Hierarchy } &&
                        overrides.Add((m.TargetAssembly, m.TargetType, m.TargetMethod!)), "invalid virtual override");
            }
            else
            {
                if (m.Kind == MemberKind.NestedType)
                {
                    int slash = m.Source.LastIndexOf('/');
                    Require(m.Source.StartsWith("type ", StringComparison.Ordinal) && slash > 5 && slash < m.Source.Length - 1 &&
                        m.TargetMethod == null && m.BodySha256 != null && Hash(m.BodySha256) &&
                        m.Name == Planner.GeneratedName(m.Id, m.Source, m.Source[(slash + 1)..]), "invalid nested helper");
                }
                else if (m.Kind is MemberKind.Intrinsic or MemberKind.IntrinsicDisplace)
                {
                    Require(!m.IsStatic && (m.TargetMethod == null ?
                        m.Kind == MemberKind.Intrinsic && m.BodySha256 == null :
                        m.BodySha256 != null && Hash(m.BodySha256) &&
                        m.TargetMethod.Contains($" {m.TargetType}::", StringComparison.Ordinal)), "invalid intrinsic binding");
                    if (m.Kind == MemberKind.IntrinsicDisplace)
                        Require(replacements.Add((m.TargetAssembly, m.TargetMethod!)) &&
                            !expected.ContainsKey((m.TargetAssembly, m.TargetMethod!)), "conflicting displacement");
                }
                else Require(m.BodySha256 == null && m.TargetMethod == null, "unexpected target method");
                if (m.Kind != MemberKind.ShadowField)
                    Require(names.Add((m.TargetAssembly, m.TargetType, m.Name)), "duplicate generated member");
            }
        }

        var contracts = new HashSet<(string, string, string, string)>();
        var implementations = Members.Where(m => m.Kind is MemberKind.InterfaceMethod or MemberKind.Intrinsic or MemberKind.IntrinsicDisplace && !m.IsStatic)
            .Select(m => (m.Mod, m.Id, m.TargetAssembly, m.TargetType, m.Name)).ToHashSet();
        var used = new HashSet<(string, string, string, string, string)>();
        foreach (var c in Interfaces)
        {
            Require(c != null && mods.Contains(c.Mod) && hosts.Contains(c.TargetAssembly) &&
                !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.TargetType) &&
                !string.IsNullOrWhiteSpace(c.ContractAssembly) && !string.IsNullOrWhiteSpace(c.Contract) &&
                (c.Prefix == null || !string.IsNullOrWhiteSpace(c.Prefix)) &&
                contracts.Add((c.TargetAssembly, c.TargetType, c.ContractAssembly, c.Contract)), "invalid or duplicate interface");
            var methods = new HashSet<string>(StringComparer.Ordinal);
            foreach (var slot in c!.Slots)
            {
                Require(slot != null && slot.Method.Contains($" {c.Contract}::", StringComparison.Ordinal) &&
                    methods.Add(slot.Method), "invalid or duplicate interface slot");
                used.Add((c.Mod, c.Id, c.TargetAssembly, c.TargetType, slot!.Implementation));
            }
        }
        Require(implementations.SetEquals(used) && Members.All(m => m.Kind != MemberKind.InterfaceMethod || !m.IsStatic),
            "unbound interface implementation");

        ValidateSelections(mods, hosts);
        ValidateMixinTargets(mods, hosts);
        ValidateEnvironment(mods);
        foreach (var target in Targets)
        {
            Require(target != null && Hash(target.BodySha256) && target.Locals.All(t => t != null) &&
                target.Sites.All(s => s != null && !string.IsNullOrEmpty(s.Instruction) && !string.IsNullOrEmpty(s.Context)) &&
                expected.Remove((target.Assembly, target.Method), out var offsets) &&
                offsets.Count == target.Sites.Length && offsets.SetEquals(target.Sites.Select(s => s.Offset)),
                "incomplete or inconsistent target fingerprint");
        }
        Require(expected.Count == 0, "missing target");
        ValidateShares();
        ValidateOperations();
        ValidateArguments();
        ValidateConstructors(hosts);
        if (Profile != null) ValidateProfile();
        else
            for (int i = 1; i < Mods.Length; i++)
                Require(string.CompareOrdinal(Mods[i - 1].Name, Mods[i].Name) < 0, "explicit mod order");

        var ranks = Profile == null ? null : Mods.Select((mod, i) => (mod.Name, i)).ToDictionary(x => x.Name, x => x.i);
        HookOrder previous = default;
        for (int i = 0; i < Hooks.Length; i++)
        {
            var current = HookOrder.From(Hooks[i], ranks);
            Require(i == 0 || previous.CompareTo(current) <= 0, $"hook order at Hooks[{i}] ({Hooks[i].Id})");
            previous = current;
        }
    }

    private void ValidateProfile()
    {
        var profile = Profile!;
        PluginProfile resolved;
        try { resolved = PluginProfiles.Resolve(profile.Features, profile.Plugins); }
        catch (MixinException e) { throw new MixinException("AM160", $"Invalid profile in plan: {e.Message}", e); }
        Require(profile.ToJson() == resolved.ToJson(), "noncanonical profile, activation or load order");
        var byId = resolved.Plugins.ToDictionary(p => p.Id);
        Require(Mods.Select(m => m.Name).SequenceEqual(resolved.LoadOrder.Select(id => byId[id].Assembly)),
            "profile does not match mod order");
        var other = Dependencies.Select(d => d.Name).Append(Host).Append("Astra.Mixin")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Require(resolved.Plugins.All(p => !other.Contains(p.Assembly)), "profile assembly name collision");
        var active = resolved.Plugins.SelectMany(p => p.Mixins.Where(m => m.Status == MixinStatus.Active)
            .Select(m => (p.Assembly, m.Id))).ToArray();
        Require(active.Select(a => a.Id).Distinct().Count() == active.Length &&
            active.ToHashSet().SetEquals(Environment.Decisions.Select(d => (d.Candidate.Mod, d.Candidate.Id))),
            "profile does not match candidate mixins");
    }

    private void ValidateMember(MemberReport member, HashSet<string> hosts)
    {
        Require((member.Kind is MemberKind.ShadowField or MemberKind.ShadowMethod or MemberKind.VirtualOverride) == (member.Shadow != null) &&
            (member.Kind is MemberKind.UniqueField or MemberKind.UniqueMethod or MemberKind.UniqueProperty or MemberKind.UniqueEvent) == (member.Unique != null),
            "unexpected member policy");
        if (member.Shadow is { } shadow)
        {
            bool same = member.TargetAssembly == shadow.DeclaringAssembly;
            var names = new HashSet<string>(StringComparer.Ordinal) { shadow.PrimaryName };
            Require(!string.IsNullOrWhiteSpace(shadow.PrimaryName) && shadow.Aliases.All(a => !string.IsNullOrWhiteSpace(a) &&
                names.Add(a)) && names.Contains(member.Name) &&
                (shadow.Prefix == null || member.Kind == MemberKind.ShadowMethod && !string.IsNullOrWhiteSpace(shadow.Prefix) &&
                    member.Source.Contains($"::{shadow.Prefix}{shadow.PrimaryName}(", StringComparison.Ordinal)),
                "invalid shadow selector");
            Require(hosts.Contains(shadow.DeclaringAssembly) && !string.IsNullOrWhiteSpace(shadow.DeclaringType) &&
                shadow.Depth >= 0 && (shadow.Depth == 0) == (same && member.TargetType == shadow.DeclaringType) &&
                (shadow.Search != ShadowSearch.Declared || shadow.Depth == 0) && Enum.IsDefined(shadow.Search) &&
                Planner.CanAccess(shadow.Visibility, same, shadow.Depth) &&
                (!shadow.IsVirtual || member.Kind is MemberKind.ShadowMethod or MemberKind.VirtualOverride && !member.IsStatic),
                "invalid shadow owner or visibility");
        }
        if (member.Unique is { } unique)
        {
            bool collision = unique.HostConflict || unique.MixinConflict;
            bool keep = unique.Conflict != UniqueConflict.Isolate && !collision;
            Require(Enum.IsDefined(unique.Conflict) && unique.Suffix >= 0 && (unique.Suffix == 0 || collision) &&
                (!collision || unique.Conflict == UniqueConflict.Rename) &&
                !string.IsNullOrWhiteSpace(unique.OriginalName) &&
                (member.Kind == MemberKind.UniqueMethod ? member.Source.Contains("::" + unique.OriginalName + "(", StringComparison.Ordinal) ||
                    SchemaVersion >= 19 && member.Source.Contains("::" + unique.OriginalName + "<", StringComparison.Ordinal) &&
                    member.Source.Contains(">(", StringComparison.Ordinal) :
                    member.Source.EndsWith("::" + unique.OriginalName, StringComparison.Ordinal)) &&
                member.Name == (keep ? unique.OriginalName : Planner.GeneratedName(member.Id, Planner.MemberKey(member.Source, member.TargetType), unique.OriginalName, unique.Suffix)),
                "invalid unique member name or conflict policy");
        }
    }

    // A metadata row cannot bind to another mixin's methods or to a static accessor
    // on an instance property. Check the original signatures before accepting a baseline.
    private static void ValidateAssociated(IEnumerable<MemberReport> members, string owner)
    {
        HashSet<(string Source, bool Static)>? accessors = null;
        foreach (var m in members)
        {
            if (m.Kind is not (MemberKind.UniqueProperty or MemberKind.UniqueEvent)) continue;
            accessors ??= members.Where(x => x.Kind is MemberKind.UniqueMethod or MemberKind.InterfaceMethod)
                .Select(x => (x.Source, x.IsStatic)).ToHashSet();
            string name = m.Unique!.OriginalName;
            bool property = m.Kind == MemberKind.UniqueProperty;
            int start = property ? "property ".Length : "event ".Length;
            string suffix = $" {owner}::{name}";
            Require(m.Source.Length > start + suffix.Length && m.Source.EndsWith(suffix, StringComparison.Ordinal),
                "invalid property or event declaration");
            string type = m.Source[start..^suffix.Length];
            bool Has(string prefix, string result, string parameter) =>
                accessors.Contains(($"{result} {owner}::{Planner.AccessorName(name, prefix)}({parameter})", m.IsStatic));
            Require(property ? Has("get_", type, "") || Has("set_", "System.Void", type) :
                Has("add_", "System.Void", type) && Has("remove_", "System.Void", type),
                "missing or mismatched property or event accessors");
        }
    }

    private static string ShareTypes(HookReport hook) => hook.Shares == null ? "" :
        string.Join(",", hook.Shares.Select(s => s.Type[(s.Type.IndexOf(']') + 1)..] + "&"));

    private void ValidateShares()
    {
        Dictionary<(string, string, bool, string, string), string>? types = null;
        foreach (var h in Hooks)
        {
            if (SchemaVersion == 17)
                Require(h.Shares == null && h.Point is not (HookKind.WrapWithCondition or HookKind.ModifyReceiver) &&
                    !h.CapturedLocals.Any(c => c?.Writable == true) &&
                    (!h.DirectResult || h.Handler.EndsWith("(" + h.Target.Split(' ', 2)[0] + ")", StringComparison.Ordinal)),
                    "this binding needs schema 18");
            if (h.Shares == null) continue;
            types ??= [];
            Require(h.Shares.Length > 0 && h.Point is HookKind.Head or HookKind.Return or HookKind.Tail or
                HookKind.Invoke or HookKind.InvokeAssign or HookKind.Field or HookKind.NewObject or HookKind.ArrayRead or
                HookKind.ArrayWrite or HookKind.Constant or HookKind.Jump or HookKind.Multi or HookKind.Custom &&
                !h.Target.Contains("::.ctor(") && !h.Target.Contains("::.cctor("), "invalid Share placement");
            var unique = new HashSet<(string?, string)>();
            foreach (var s in h.Shares)
            {
                Require(s != null && Planner.ValidShareId(s.Id) && (s.Namespace == null || Planner.ValidShareId(s.Namespace)) &&
                    unique.Add((s.Namespace, s.Id)) && !string.IsNullOrWhiteSpace(s.Type) &&
                    s.Type.StartsWith('[') && s.Type.IndexOf(']') > 1 && s.Type.IndexOf(']') < s.Type.Length - 1 &&
                    !s.Type.EndsWith('&') && !s.Type.EndsWith('*'), "invalid Share ID, duplicate or type");
                var key = (h.TargetAssembly, h.Target, s!.Namespace != null, s.Namespace ?? h.Id, s.Id);
                Require(types.TryAdd(key, s.Type) || types[key] == s.Type, "incompatible Share types");
            }
            if (!h.DirectResult && h.CallbackId == null)
                Require(h.Handler.EndsWith("(" + ShareTypes(h) + ")", StringComparison.Ordinal) ||
                    h.Handler.EndsWith("," + ShareTypes(h) + ")", StringComparison.Ordinal), "invalid observer shares");
        }
    }

    private static void ValidateCallback(HookReport hook)
    {
        if (hook.Point is HookKind.Invoke or HookKind.Multi)
            Require(hook.Cancellable && !hook.DirectResult && hook.Shift is Shift.Before or Shift.After &&
                hook.CancelOnSet == !hook.Target.StartsWith("System.Void ", StringComparison.Ordinal) &&
                hook.ArgumentIndex == null && !hook.CaptureReceiver && hook.Offsets.SequenceEqual(hook.Offsets.Order()) &&
                (hook.Slice == null || hook.Offsets.All(o => o >= hook.Slice.StartOffset && o <= hook.Slice.EndOffset)) &&
                hook.Members.Length == (hook.Point == HookKind.Invoke ? hook.Sites : 0), "invalid Invoke callback");
        else Require((hook.Slice == null || hook.Point != HookKind.Head && !hook.DirectResult &&
            hook.Offsets.All(o => o >= hook.Slice.StartOffset && o <= hook.Slice.EndOffset)) &&
            hook.Shift == null && hook.Access == null &&
            hook.ArgumentIndex == null && hook.LocalIndex == null && hook.LocalAccess == null &&
            !hook.CaptureReceiver && hook.Members.Length == 0, "unexpected callback selector");
        if (hook.Point == HookKind.Head)
            Require(hook.Offsets is [0], "invalid Head offset");

        int end = hook.Target.IndexOf(' ');
        Require(end > 0, "missing callback target return type");
        string result = hook.Target[..end];
        string shares = ShareTypes(hook);
        if (hook.DirectResult)
        {
            int start = hook.Target.LastIndexOf('(');
            string tail = (shares.Length == 0 ? "" : "," + shares) + ")";
            bool withInputs = start > end && start < hook.Target.Length - 2 && hook.Target.EndsWith(')') &&
                hook.Handler.EndsWith($"({result},{hook.Target[(start + 1)..^1]}{tail}", StringComparison.Ordinal);
            Require(hook.Point == HookKind.Return && !hook.Cancellable && result != "System.Void" &&
                hook.Handler.StartsWith(result + " ", StringComparison.Ordinal) &&
                (withInputs || hook.Handler.EndsWith($"({result}{tail}", StringComparison.Ordinal)), "invalid direct result handler");
            return;
        }

        bool LastParameter(string name)
        {
            string type = result == "System.Void" ? name : $"{name}`1<{result}>";
            if (shares.Length != 0) type = shares + "," + type;
            return hook.Handler.EndsWith($"({type})", StringComparison.Ordinal) ||
                hook.Handler.EndsWith($",{type})", StringComparison.Ordinal);
        }

        Require(hook.Handler.StartsWith("System.Void ", StringComparison.Ordinal) &&
            (LastParameter(typeof(CallbackInfo).FullName!) || LastParameter(typeof(CallbackRef).FullName!)),
            "invalid callback signature");
    }

    private void ValidateOperations()
    {
        var sites = Targets.SelectMany(t => t.Sites.Select(s => (Key: (t.Assembly, t.Method, s.Offset), s.Instruction)))
            .ToDictionary(p => p.Key, p => p.Instruction);
        var literals = Selections.Where(s => s.Selected > 0 && s.PointSpec != null)
            .ToDictionary(s => (s.Mod, s.Id, s.Handler, s.TargetAssembly, s.Target), s => s.PointSpec);
        foreach (var h in Hooks)
        {
            bool compatible = h.Point switch
            {
                HookKind.Custom => h.Operation == At.Custom && h.CustomPoint != null &&
                    h.Shift is Shift.Before or Shift.After && h.Access == null && !h.CaptureReceiver &&
                    h.Members.Length == h.Sites && h.ArgumentIndex == null && h.LocalAccess == null && h.LocalIndex == null &&
                    h.Handler.StartsWith("System.Void ", StringComparison.Ordinal),
                HookKind.Jump => h.Operation == At.Jump && h.Shift == Shift.Before,
                HookKind.Constant => h.Operation == At.Constant,
                HookKind.Multi => h.Operation == null,
                HookKind.InvokeAssign => h.Operation == At.InvokeAssign && h.Shift == Shift.After,
                HookKind.Invoke => h.Operation == At.Invoke,
                HookKind.Field => h.Operation == At.Field,
                HookKind.NewObject => h.Operation == At.NewObject,
                HookKind.ArrayRead => h.Operation == At.ArrayRead,
                HookKind.ArrayWrite => h.Operation == At.ArrayWrite,
                HookKind.ModifyArray => h.Operation is At.ArrayRead or At.ArrayWrite,
                HookKind.Redirect => h.Operation is At.Invoke or At.NewObject or At.Field or At.ArrayRead or At.ArrayWrite,
                HookKind.ModifyArg or HookKind.ModifyArgs => h.Operation is At.Invoke or At.NewObject,
                HookKind.WrapOperation => h.Operation is At.Invoke or At.NewObject ||
                    SchemaVersion >= 20 && (h.Operation is At.Field or At.ArrayRead or At.ArrayWrite ||
                        h.Operation == null && h.Members.Length == 0),
                HookKind.ModifyExpressionValue => h.Operation is At.Invoke or At.NewObject or At.Field ||
                    (h.Operation == null || SchemaVersion >= 20 && h.Operation == At.ArrayWrite) &&
                    SchemaVersion >= 18 && h.Members.Length == 0 && h.Shift == null && h.ArgumentIndex == null &&
                    !h.CaptureReceiver && h.CapturedLocals.Length == 0,
                HookKind.WrapWithCondition => h.Operation == At.Invoke || h.Operation == At.Field && h.Access == FieldAccess.Write,
                HookKind.ModifyReceiver => h.Operation is At.Invoke or At.Field,
                _ => h.Operation == null
            };
            Require(compatible, "hook and operation disagree");
            ExpressionPattern? expression = null;
            if (h.Point == HookKind.WrapOperation)
                Require(!h.CaptureReceiver && h.Shift == null && h.ArgumentIndex == null && h.CapturedLocals.Length == 0 &&
                    (h.Handler.Contains("System.Func`", StringComparison.Ordinal) ||
                     h.Handler.Contains("System.Action", StringComparison.Ordinal)), "invalid operation wrapper");
            if (PatternHook(h))
            {
                var text = literals.GetValueOrDefault((h.Mod, h.Id, h.Handler, h.TargetAssembly, h.Target));
                string result = h.Handler.Split(' ', 2)[0];
                int start = h.Target.LastIndexOf('(');
                bool withArgs = start > 0 && start < h.Target.Length - 2 && h.Target.EndsWith(')') &&
                    h.Handler.EndsWith($"({result},{h.Target[(start + 1)..]}", StringComparison.Ordinal);
                Require(text != null && text.StartsWith(ExpressionPattern.Prefix, StringComparison.Ordinal) &&
                    ExpressionPattern.TryParse(text[ExpressionPattern.Prefix.Length..], out expression, out _, report: true) &&
                    (SchemaVersion < 20 || h.Point != HookKind.ModifyExpressionValue ||
                        (h.Operation == At.ArrayWrite) == (expression.Target.Kind == ExpressionPattern.Form.Store)) &&
                    (h.Point == HookKind.WrapOperation ? (result == "System.Void") == (expression.Target.Kind == ExpressionPattern.Form.Store) :
                        result != "System.Void" && (withArgs || h.Handler.EndsWith("(" + result + ")", StringComparison.Ordinal))) &&
                    (!expression.Target.Comparison || result == "System.Boolean"), "invalid expression binding");
            }
            Require(h.Operation == At.Field ? h.Access is FieldAccess.Read or FieldAccess.Write &&
                h.Members.Length == h.Sites && (h.Point != HookKind.ModifyExpressionValue || h.Access == FieldAccess.Read)
                : h.Access == null, "invalid field access");
            Require(h.Point == HookKind.ModifyVariable ? h.LocalIndex is >= 0 &&
                h.LocalAccess is LocalAccess.Load or LocalAccess.Store && h.LocalTypeOrdinal is null or >= -1 :
                h.LocalIndex == null && h.LocalAccess == null && h.LocalTypeOrdinal == null, "invalid variable selector");
            if (h.Point == HookKind.Redirect)
                Require(!h.Cancellable && !h.DirectResult && !h.CaptureReceiver && h.Shift == null &&
                    h.ArgumentIndex == null && h.CapturedLocals.Length == 0, "unexpected redirect options");
            if (h.Point is HookKind.WrapWithCondition or HookKind.ModifyReceiver)
            {
                Require(h.Members.Length == h.Sites && !h.CaptureReceiver && h.Shift == null &&
                    h.ArgumentIndex == null && h.CapturedLocals.Length == 0, "invalid conditional or receiver operation");
                if (h.Point == HookKind.WrapWithCondition)
                    Require(h.Handler.StartsWith("System.Boolean ", StringComparison.Ordinal) &&
                        (h.Operation == At.Field || h.Members.All(m => m.StartsWith("System.Void ", StringComparison.Ordinal))),
                        "invalid condition result");
                else
                    Require(!h.Handler.StartsWith("System.Void ", StringComparison.Ordinal), "invalid receiver result");
            }
            Require(h.Assignments.Length == (h.Point == HookKind.InvokeAssign ? h.Sites : 0), "unexpected assignments");
            if (h.Point is HookKind.Jump or HookKind.Constant or HookKind.InvokeAssign or HookKind.Multi)
                Require(h.Shift is Shift.Before or Shift.After && h.Access == null && !h.CaptureReceiver &&
                    h.ArgumentIndex == null && h.LocalAccess == null && h.LocalIndex == null &&
                    h.Members.Length == h.Assignments.Length && h.Handler.StartsWith("System.Void ", StringComparison.Ordinal) &&
                    h.Offsets.SequenceEqual(h.Offsets.Order()) &&
                    (h.Slice == null || h.Offsets.All(o => o >= h.Slice.StartOffset && o <= h.Slice.EndOffset)),
                    "invalid instruction observer");
            if (h.CustomPoint != null)
                Require(h.Point is not (HookKind.Head or HookKind.Return or HookKind.Tail or HookKind.WrapMethod) &&
                    h.Offsets.SequenceEqual(h.Offsets.Order()) &&
                    (h.Slice == null || h.Offsets.All(o => o >= h.Slice.StartOffset && o <= h.Slice.EndOffset)),
                    "invalid custom injection point offsets");
            bool invokeCallback = h.Cancellable && h.Point is HookKind.Invoke or HookKind.Multi;
            bool callback = invokeCallback || h.Point is HookKind.Head or HookKind.Return or HookKind.Tail && !h.DirectResult;
            Require((callback ? Planner.ValidCallbackId(h.CallbackId) : h.CallbackId == null) &&
                (!h.CancelOnSet || callback && h.Cancellable && h.Point != HookKind.Head &&
                    !h.Target.StartsWith("System.Void ", StringComparison.Ordinal)), "invalid callback options");
            if (invokeCallback || h.Point is HookKind.Head or HookKind.Return or HookKind.Tail) ValidateCallback(h);
            else Require(!h.Cancellable && !h.DirectResult, "callback flags on non-callback");
            if (h.Point == HookKind.WrapMethod)
                Require(h.Offsets is [0] && h.Slice == null && h.Shift == null && !h.Cancellable && !h.DirectResult &&
                    !h.CaptureReceiver && h.Members.Length == 0 && h.ArgumentIndex == null && h.LocalIndex == null,
                    "invalid method wrapper");
            bool array = h.Operation is At.ArrayRead or At.ArrayWrite && expression == null;
            Require(array ? h.ArrayType is { Length: > 2 } && h.ArrayType.StartsWith('[') &&
                h.ArrayType.IndexOf(']') > 1 && h.ArrayType.IndexOf(']') < h.ArrayType.Length - 3 &&
                h.ArrayType.EndsWith("[]", StringComparison.Ordinal) &&
                h.Members.Length == 0 && !h.CaptureReceiver && (!h.ArrayContext || h.Point == HookKind.ModifyArray) :
                h.ArrayType == null && !h.ArrayContext, "invalid array binding");
            if (h.Operation == At.NewObject)
                Require(!h.CaptureReceiver && h.Members.Length == h.Sites &&
                    h.Members.All(m => m.Contains("::.ctor(", StringComparison.Ordinal)), "invalid creation binding");
            for (int index = 0; index < h.Offsets.Length; index++)
            {
                int offset = h.Offsets[index];
                string instruction = sites[(h.TargetAssembly, h.Target, offset)];
                if (h.Point is HookKind.Return or HookKind.Tail)
                    Require(instruction == "ret", "return binding requires an original ret");
                string opcode = instruction.Split(' ', 2)[0];
                if (expression != null)
                    Require(ExpressionOpcode(expression.Target, opcode, instruction), "expression and original instruction disagree");
                if (h.Point == HookKind.ModifyReceiver)
                    Require(opcode is "callvirt" or "ldfld" or "stfld", "invalid receiver operation");
                if (invokeCallback) Require(opcode is "call" or "callvirt", "cancellable Invoke needs a call");
                if (h.Point == HookKind.ModifyConstant)
                {
                    var (type, label) = opcode switch
                    {
                        "ldc.i4" or "ldc.i4.s" when instruction.Length > opcode.Length + 1 => ("System.Int32", "int " + instruction[(opcode.Length + 1)..]),
                        "ldc.i4.m1" => ("System.Int32", "int -1"),
                        "ldc.i4.0" or "ldc.i4.1" or "ldc.i4.2" or "ldc.i4.3" or "ldc.i4.4" or "ldc.i4.5" or
                            "ldc.i4.6" or "ldc.i4.7" or "ldc.i4.8" => ("System.Int32", "int " + opcode[^1]),
                        "ldc.i8" when instruction.Length > 7 => ("System.Int64", "long " + instruction[7..]),
                        "ldc.r4" => ("System.Single", instruction),
                        "ldc.r8" => ("System.Double", instruction),
                        "ldstr" => ("System.String", instruction),
                        _ => ("", "")
                    };
                    Require(type.Length != 0 && h.Handler.StartsWith(type + " ", StringComparison.Ordinal) &&
                        h.Handler.EndsWith($"({type})", StringComparison.Ordinal) &&
                        literals.GetValueOrDefault((h.Mod, h.Id, h.Handler, h.TargetAssembly, h.Target)) == label,
                        "constant type, literal or original instruction mismatch");
                }
                if (h.LocalIndex is int local)
                {
                    string access = h.LocalAccess == LocalAccess.Store ? "stloc" : "ldloc";
                    Require(local < 4 && instruction == $"{access}.{local}" ||
                        instruction == $"{access}.s V_{local}" || instruction == $"{access} V_{local}", "variable access mismatch");
                }
                if (h.Point == HookKind.InvokeAssign)
                {
                    var assignment = h.Assignments[index];
                    Require(assignment != null && assignment.CallOffset >= (h.Slice?.StartOffset ?? 0), "invalid source call");
                    // A call/callvirt is one opcode byte plus a four-byte token.
                    long width = 5;
                    if (assignment!.Through is { } steps)
                    {
                        Require(SchemaVersion >= 18 && assignment.LocalIndex != null, "unexpected assignment conversions");
                        foreach (var step in steps.Split(' '))
                        {
                            int size = Planner.AssignmentStepSize(step);
                            Require(size > 0, "unknown assignment conversion");
                            width += size;
                        }
                    }
                    if (assignment!.LocalIndex is int slot)
                        Require(slot >= 0 && offset - assignment.CallOffset == width &&
                            (instruction == $"stloc.{slot}" && slot <= 3 ||
                            instruction == $"stloc.s V_{slot}" || instruction == $"stloc V_{slot}"), "invalid assignment store");
                    else Require(assignment.CallOffset == offset && opcode is "call" or "callvirt", "invalid assignment fallback");
                }
                if (h.Point is HookKind.Multi or HookKind.Jump or HookKind.Constant)
                {
                    bool branch = (opcode.EndsWith(".s", StringComparison.Ordinal) ? opcode[..^2] : opcode) is
                        "br" or "brtrue" or "brfalse" or "beq" or "bne.un" or "bgt" or "bgt.un" or "bge" or "bge.un" or
                        "blt" or "blt.un" or "ble" or "ble.un";
                    bool literal = opcode is "ldnull" or "ldstr" or "ldc.i8" or "ldc.r4" or "ldc.r8" or "ldc.i4" or "ldc.i4.s" or
                        "ldc.i4.m1" or "ldc.i4.0" or "ldc.i4.1" or "ldc.i4.2" or "ldc.i4.3" or "ldc.i4.4" or "ldc.i4.5" or
                        "ldc.i4.6" or "ldc.i4.7" or "ldc.i4.8";
                    Require(h.Point != HookKind.Constant && branch && h.Shift == Shift.Before ||
                        h.Point != HookKind.Jump && literal || h.Point == HookKind.Multi &&
                        opcode is "call" or "callvirt" or "newobj" or "ldfld" or "ldsfld" or "stfld" or "stsfld",
                        "observer and original instruction disagree");
                }
                Require(h.Operation switch
                {
                    At.Custom => instruction.Split(' ', 2)[0] is "call" or "callvirt" or "newobj" or
                        "ldfld" or "ldsfld" or "stfld" or "stsfld",
                    At.Field => (h.Access == FieldAccess.Read ? opcode is "ldfld" or "ldsfld" : opcode is "stfld" or "stsfld") &&
                        instruction.EndsWith("]" + h.Members[index], StringComparison.Ordinal),
                    At.NewObject => instruction.StartsWith("newobj ", StringComparison.Ordinal),
                    At.Invoke => instruction.StartsWith("call ", StringComparison.Ordinal) ||
                        instruction.StartsWith("callvirt ", StringComparison.Ordinal),
                    At.ArrayRead => instruction.StartsWith("ldelem", StringComparison.Ordinal) &&
                        !instruction.StartsWith("ldelema", StringComparison.Ordinal),
                    At.ArrayWrite => expression?.Target.Kind == ExpressionPattern.Form.Store ||
                        instruction.StartsWith("stelem", StringComparison.Ordinal),
                    _ => true
                }, "operation and original instruction disagree");
            }
        }
    }

    private void ValidateArguments()
    {
        bool InScope(LocalName? symbol, HookReport hook, int? rank) => symbol == null ||
            SchemaVersion >= 18 && rank == null && Planner.ValidLocalName(symbol.Name) && symbol.StartOffset >= 0 &&
            symbol.StartOffset < symbol.EndOffset && hook.Offsets.All(symbol.Contains);
        var targets = Targets.ToDictionary(t => (t.Assembly, t.Method));
        var captures = new Dictionary<(string, string), HashSet<int>>();
        foreach (var h in Hooks)
        {
            var locals = targets[(h.TargetAssembly, h.Target)].Locals;
            Require(h.LocalSymbol == null || h.LocalIndex != null && InScope(h.LocalSymbol, h, h.LocalTypeOrdinal),
                "invalid named variable scope");
            Require(h.Assignments.All(a => a.LocalIndex == null || a.LocalIndex < locals.Length), "invalid assignment slot");
            if (h.LocalIndex is int index)
                Require(index < locals.Length && (h.LocalTypeOrdinal == null || h.LocalTypeOrdinal < locals.Length),
                    "invalid local or type ordinal");
            var seen = new HashSet<int>();
            if (h.CapturedLocals.Length > 0)
            {
                Require(h.Point is HookKind.Invoke or HookKind.Field or HookKind.Return or HookKind.Tail or HookKind.ModifyArgs or
                    HookKind.Jump or HookKind.Constant or HookKind.InvokeAssign or HookKind.Multi or
                    HookKind.NewObject or HookKind.ArrayRead or HookKind.ArrayWrite or HookKind.ModifyArray or HookKind.Custom &&
                    !h.DirectResult && !h.Target.Contains("::.ctor(") && !h.Target.Contains("::.cctor("),
                    "unexpected captures");
                foreach (var c in h.CapturedLocals)
                    Require(c != null && c.Index >= 0 && c.Index < locals.Length && seen.Add(c.Index) &&
                        !string.IsNullOrEmpty(c.Type) && locals[c.Index] == c.Type &&
                        InScope(c.Symbol, h, c.TypeOrdinal) &&
                        (c.TypeOrdinal == null || c.TypeOrdinal >= -1 && c.TypeOrdinal < locals.Length), "invalid captured local");
                if (h.Point is HookKind.ModifyArgs or HookKind.ModifyArray)
                    Require(!h.CapturedLocals.Any(c => c.Writable), "only Inject accepts writable locals");
                else
                {
                    string captureSuffix = string.Join(",", h.CapturedLocals.Select(c =>
                        c.Type[(c.Type.IndexOf(']') + 1)..] + (c.Writable ? "&" : "")));
                    if (h.Shares != null) captureSuffix += "," + ShareTypes(h);
                    int end = h.CallbackId == null ? h.Handler.Length - 1 :
                        h.Handler.LastIndexOf(",Astra.Mixin.Callback", StringComparison.Ordinal);
                    Require(end > captureSuffix.Length && h.Handler[end - captureSuffix.Length - 1] is '(' or ',' &&
                        h.Handler.AsSpan(0, end).EndsWith(captureSuffix, StringComparison.Ordinal), "invalid capture signature");
                }
                var key = (h.TargetAssembly, h.Target);
                if (!captures.TryGetValue(key, out var slots)) captures[key] = slots = [];
                slots.UnionWith(seen);
            }
            if (h.Point == HookKind.Redirect && h.ArrayType is { } arrayType)
            {
                string vector = arrayType[(arrayType.IndexOf(']') + 1)..];
                string element = vector[..^2];
                bool read = h.Operation == At.ArrayRead;
                string redirectSuffix = $"({vector},System.Int32" + (read ? ")" : $",{element})");
                Require(h.Handler.StartsWith((read ? element : "System.Void") + " ", StringComparison.Ordinal) &&
                    h.Handler.EndsWith(redirectSuffix, StringComparison.Ordinal), "invalid array redirect signature");
            }
            if (h.Point == HookKind.ModifyArray)
            {
                string vector = h.ArrayType![(h.ArrayType!.IndexOf(']') + 1)..];
                string element = vector[..^2];
                string prefix = h.ArrayContext ? $"{vector},System.Int32," : "";
                string arraySuffix = "(" + prefix + string.Join(",", h.CapturedLocals
                    .Select(c => c.Type[(c.Type.IndexOf(']') + 1)..]).Prepend(element)) + ")";
                Require(h.Handler.StartsWith(element + " ", StringComparison.Ordinal) &&
                    h.Handler.EndsWith(arraySuffix, StringComparison.Ordinal), "invalid array transform signature");
            }
            if (h.Point != HookKind.ModifyArgs)
            {
                Require(h.ModifiedArguments.Length == 0, "unexpected batch arguments");
                continue;
            }
            Require(h.ArgumentIndex == null && h.ModifiedArguments.Length > 0 &&
                h.Members.Length == h.Sites && !h.Cancellable && !h.DirectResult &&
                h.ModifiedArguments.All(t => !string.IsNullOrWhiteSpace(t) && t.StartsWith('[') &&
                    t.IndexOf(']') > 1 && t.IndexOf(']') < t.Length - 1), "invalid ModifyArgs signature");
            var types = h.ModifiedArguments.Select(t => t[(t.IndexOf(']') + 1)..]);
            var suffix = "(" + string.Join(",", types) + ")";
            Require(h.Members.All(m => m.EndsWith(suffix, StringComparison.Ordinal)), "ModifyArgs call mismatch");
            var handlerSuffix = (h.CaptureReceiver ? "," : "(") + string.Join(",", types.Select(t => t + "&")
                .Concat(h.CapturedLocals.Select(c => c.Type[(c.Type.IndexOf(']') + 1)..]))) + ")";
            Require(h.Handler.EndsWith(handlerSuffix, StringComparison.Ordinal), "ModifyArgs handler mismatch");
        }
        foreach (var (key, target) in targets)
        {
            int last = -1;
            var slots = new HashSet<int>();
            foreach (var store in target.CaptureStores)
            {
                Require(store != null && store.Offset > last && !string.IsNullOrWhiteSpace(store.Context),
                    "invalid capture store");
                slots.Add(store!.Index);
                last = store.Offset;
            }
            Require(captures.TryGetValue(key, out var expected) ? slots.SetEquals(expected) : slots.Count == 0,
                "missing or unexpected capture stores");
        }
    }

    private bool ValidAssignmentSpec(string? spec, AssignmentReport[] assignments)
    {
        if (string.IsNullOrWhiteSpace(spec)) return false;
        (int Window, bool Strict)? policy = null;
        foreach (string part in spec.Split(" | ", StringSplitOptions.None))
        {
            var text = part.AsSpan();
            static bool Number(ref ReadOnlySpan<char> text, int start, out int value)
            {
                int end = text.IndexOf(' ');
                value = 0;
                if (end <= start || !int.TryParse(text[start..end], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out value)) return false;
                text = text[(end + 1)..];
                return true;
            }
            if (text.StartsWith("AtOrdinal=") && !Number(ref text, "AtOrdinal=".Length, out _)) return false;
            int window = 1;
            bool strict = false;
            if (text.StartsWith("Window="))
            {
                if (SchemaVersion < 18 || !Number(ref text, "Window=".Length, out window) || window < 1) return false;
                strict = text.StartsWith("RequireStore=True ");
                if (!strict && (window == 1 || !text.StartsWith("RequireStore=False "))) return false;
                text = text[(text.IndexOf(' ') + 1)..];
            }
            if (!text.StartsWith("InvokeAssign [") || policy != null && policy != (window, strict)) return false;
            policy = (window, strict);
        }
        return policy is { } p && assignments.All(a => a != null && (!p.Strict || a.LocalIndex != null) &&
            (a.Through == null || a.Through.Count(c => c == ' ') + 2 <= p.Window));
    }

    private static bool ExpressionOpcode(ExpressionPattern.Term root, string op, string instruction)
    {
        if (root.Kind == ExpressionPattern.Form.String) return op == "ldstr";
        if (root.Kind == ExpressionPattern.Form.Index)
            return op.StartsWith("ldelem.", StringComparison.Ordinal) || op == "ldelem" ||
                op == "call" && instruction.Contains("::Get(", StringComparison.Ordinal);
        if (root.Kind == ExpressionPattern.Form.Store)
            return op.StartsWith("stelem.", StringComparison.Ordinal) || op == "stelem" ||
                op == "call" && instruction.Contains("::Set(", StringComparison.Ordinal);
        if (root.Kind == ExpressionPattern.Form.NewArray)
            return op == "newarr" || op == "newobj" && instruction.Contains("::.ctor(", StringComparison.Ordinal);
        if (root.Kind == ExpressionPattern.Form.Cast)
            return op is "castclass" or "unbox.any" || op.StartsWith("conv.", StringComparison.Ordinal);
        if (root.Kind == ExpressionPattern.Form.As) return op == "isinst";
        if (root.Kind is ExpressionPattern.Form.Is or ExpressionPattern.Form.IsNot)
            return op is "cgt.un" or "ceq" or "brtrue" or "brtrue.s" or "brfalse" or "brfalse.s";
        if (root.Kind == ExpressionPattern.Form.Member &&
            (root.Token == "Length" && op is "ldlen" or "conv.i4" || root.Token == "LongLength" && op == "conv.i8")) return true;
        if (op is "call" or "callvirt")
        {
            if (op == "call" && root.Kind == ExpressionPattern.Form.Binary && root.Token is "==" or "!=" &&
                instruction.Contains(" System.String::" + (root.Token == "==" ? "op_Equality(" : "op_Inequality("),
                    StringComparison.Ordinal)) return true;
            if (root.Kind == ExpressionPattern.Form.Member)
                return root.Token == "?"
                    ? instruction.Contains("::get_", StringComparison.Ordinal) && instruction.EndsWith("()", StringComparison.Ordinal)
                    : instruction.EndsWith($"::get_{root.Token}()", StringComparison.Ordinal);
            if (root.Kind == ExpressionPattern.Form.Call)
                return root.Token == "?" || instruction.Contains($"::{root.Token}(", StringComparison.Ordinal) ||
                    instruction.Contains($"::{root.Token}<", StringComparison.Ordinal);
            const string owner = " System.Decimal::";
            int start = instruction.IndexOf(owner, StringComparison.Ordinal);
            int end = instruction.IndexOf('(');
            return op == "call" && start >= 0 && end > start + owner.Length &&
                Planner.ExpressionSites.DecimalOperator(instruction[(start + owner.Length)..end]) == root.Token;
        }
        if (root.Kind == ExpressionPattern.Form.Member)
            return op is "ldsfld" or "ldfld" && (root.Token == "?" || instruction.EndsWith("::" + root.Token, StringComparison.Ordinal));
        if (root.Kind == ExpressionPattern.Form.Call) return false;
        if (root.Kind == ExpressionPattern.Form.Unary) return op == (root.Token == "~" ? "not" : "neg");
        if (root.Comparison)
            return (op.EndsWith(".s", StringComparison.Ordinal) ? op[..^2] : op) is
                "ceq" or "clt" or "clt.un" or "cgt" or "cgt.un" or "brtrue" or "brfalse" or "beq" or "bne.un" or
                "blt" or "blt.un" or "bgt" or "bgt.un" or "bge" or "bge.un" or "ble" or "ble.un";
        return root.Token switch
        {
            "+" => op is "add" or "add.ovf" or "add.ovf.un",
            "-" => op is "sub" or "sub.ovf" or "sub.ovf.un",
            "*" => op is "mul" or "mul.ovf" or "mul.ovf.un",
            "/" => op is "div" or "div.un",
            "%" => op is "rem" or "rem.un",
            "&" => op == "and", "|" => op == "or", "^" => op == "xor",
            "<<" => op == "shl", ">>" => op is "shr" or "shr.un", ">>>" => op == "shr.un",
            _ => false
        };
    }

    private static bool PatternHook(HookReport h) =>
        h.Point == HookKind.ModifyExpressionValue && h.Operation is null or At.ArrayWrite ||
        h.Point == HookKind.WrapOperation && h.Operation == null;

    private bool ValidPointSpec(SelectionReport selection, HookReport hook)
    {
        string? spec = selection.PointSpec;
        static bool ValidStringFilter(string text)
        {
            const string start = "StringArg[";
            int end = text.IndexOf("]=", StringComparison.Ordinal);
            return end > start.Length && text.StartsWith(start, StringComparison.Ordinal) && Hash(text[(end + 2)..]) &&
                (text[start.Length..end] == "*" || int.TryParse(text.AsSpan(start.Length, end - start.Length),
                    System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _));
        }
        if (PatternHook(hook))
            return spec?.StartsWith(ExpressionPattern.Prefix, StringComparison.Ordinal) == true;
        if (hook.Point == HookKind.InvokeAssign) return ValidAssignmentSpec(spec, hook.Assignments);
        if (spec != null && hook.Operation == At.Invoke &&
            hook.Point is HookKind.ModifyArg or HookKind.ModifyArgs or HookKind.ModifyExpressionValue or
                HookKind.WrapOperation or HookKind.Redirect or HookKind.WrapWithCondition or HookKind.ModifyReceiver)
            return ValidStringFilter(spec);
        if (hook.Point is HookKind.Invoke or HookKind.Field or HookKind.NewObject && spec != null)
        {
            if (selection.Slices.Length != 0 && !(selection.Slices is [var part] && part?.Selector == spec)) return false;
            const string prefix = "AtOrdinal=";
            bool ranked = spec.StartsWith(prefix, StringComparison.Ordinal);
            if (ranked)
            {
                int end = spec.IndexOf(' ');
                if (selection.Candidates != 1 || end <= prefix.Length ||
                    !int.TryParse(spec.AsSpan(prefix.Length, end - prefix.Length), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out _)) return false;
                spec = spec[(end + 1)..];
            }
            if (!spec.StartsWith(hook.Point + " ", StringComparison.Ordinal)) return false;
            int filter = spec.LastIndexOf(" StringArg[", StringComparison.Ordinal);
            return filter < 0 ? ranked : hook.Point == HookKind.Invoke && ValidStringFilter(spec[(filter + 1)..]);
        }
        return (hook.Point is HookKind.Tail or HookKind.Jump or HookKind.Constant or
            HookKind.Multi or HookKind.ModifyConstant) == !string.IsNullOrWhiteSpace(spec);
    }

    private static void ValidateSlices(SelectionReport selection, HookReport? hook)
    {
        var slices = selection.Slices;
        Require(selection.SliceSha256 == SelectionReport.Digest(slices), "slice digest");
        if (slices.Length == 0)
        {
            Require(hook?.Slice == null, "missing slice bindings");
            return;
        }

        var byId = new Dictionary<string, (string? From, string? To, SliceRange? Range)>(StringComparer.Ordinal);
        var union = new SortedSet<int>();
        bool explicitBoundary = false;
        foreach (var item in slices)
        {
            Require(item != null && Planner.ValidSliceId(item.Id) && !string.IsNullOrWhiteSpace(item.Selector),
                "invalid slice identifier or selector");
            var s = item!;
            var spec = (s.From, s.To, s.Range);
            Require((s.From == null || !string.IsNullOrWhiteSpace(s.From)) &&
                (s.To == null || !string.IsNullOrWhiteSpace(s.To)) &&
                (s.From != null || s.To != null || s.Id.Length == 0) &&
                (byId.TryAdd(s.Id, spec) || byId[s.Id] == spec), "inconsistent slice boundary");
            explicitBoundary |= s.From != null || s.To != null;
            Require((s.Range == null) == (selection.Target == null) &&
                (s.Range == null ? s.CandidateOffsets.Length == 0 :
                s.Range.StartOffset >= 0 && s.Range.EndOffset >= s.Range.StartOffset &&
                (s.From != null || s.Range.StartOffset == 0)), "invalid slice range");
            int previous = -1;
            foreach (int offset in s.CandidateOffsets)
            {
                Require(offset > previous && offset >= s.Range!.StartOffset && offset <= s.Range.EndOffset,
                    "invalid slice candidate");
                previous = offset;
                union.Add(offset);
            }
        }
        Require(explicitBoundary && union.Count == selection.Candidates &&
            slices.SequenceEqual(slices.OrderBy(s => s.Id, StringComparer.Ordinal)
                .ThenBy(s => s.Selector, StringComparer.Ordinal)), "invalid slice union or order");
        if (hook == null) return;

        Require(hook.Slice == (byId.Count == 1 ? slices[0].Range : null) &&
            hook.Point is not (HookKind.Head or HookKind.WrapMethod) && !hook.DirectResult &&
            (slices.Length == 1 || hook.Point is HookKind.Multi or HookKind.InvokeAssign),
            "inconsistent hook slice");
        var selected = selection.Ordinal < 0 ? union.ToArray() : [union.ElementAt(selection.Ordinal)];
        if (hook.Point != HookKind.InvokeAssign)
            Require(selected.SequenceEqual(hook.Offsets), "slice selection and hook offsets disagree");
        else
        {
            Require(hook.Assignments.Length == selected.Length, "missing assignment for slice");
            for (int i = 0; i < selected.Length; i++)
                Require(hook.Assignments[i] != null && selected[i] == hook.Assignments[i].CallOffset &&
                    slices.All(s => Array.BinarySearch(s.CandidateOffsets, selected[i]) < 0 ||
                        hook.Offsets[i] <= s.Range!.EndOffset), "assignment escaped its slice");
        }
    }

    private void ValidateMixinTargets(HashSet<string> mods, HashSet<string> hosts)
    {
        var declarations = new HashSet<(string Mod, string Id, string Assembly, string Type)>();
        var owners = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        var ids = new Dictionary<(string, string), string>();
        foreach (var m in MixinTargets)
            Require(m != null && mods.Contains(m.Mod) && hosts.Contains(m.TargetAssembly) &&
                !string.IsNullOrWhiteSpace(m.Id) && !string.IsNullOrWhiteSpace(m.MixinType) &&
                !string.IsNullOrWhiteSpace(m.TargetType) &&
                declarations.Add((m.Mod, m.Id, m.TargetAssembly, m.TargetType)) &&
                (owners.TryAdd(m.Id, (m.Mod, m.MixinType)) || owners[m.Id] == (m.Mod, m.MixinType)) &&
                (ids.TryAdd((m.Mod, m.MixinType), m.Id) || ids[(m.Mod, m.MixinType)] == m.Id),
                "invalid or duplicate mixin target");

        var selectors = Selections.ToLookup(s => (s.Mod, s.Id, s.TargetAssembly, s.TargetType));
        var mappings = Members.ToLookup(m => (m.Mod, m.Id, m.TargetAssembly, m.TargetType));
        var exposed = Interfaces.ToLookup(c => (c.Mod, c.Id, c.TargetAssembly, c.TargetType));
        Require(declarations.SetEquals(selectors.Select(g => g.Key).Concat(mappings.Select(g => g.Key))
            .Concat(exposed.Select(g => g.Key))), "unbound mixin target");

        var active = Selections.Where(s => s.Selected > 0)
            .ToDictionary(s => (s.Mod, s.Id, s.Handler, s.TargetAssembly, s.Target!), s => s.TargetType);
        var callbacks = Hooks.ToLookup(h => (h.Mod, h.Id, h.TargetAssembly,
            active[(h.Mod, h.Id, h.Handler, h.TargetAssembly, h.Target)]));
        foreach (var key in declarations)
        {
            var methods = mappings[key];
            if (SchemaVersion >= 19) ValidateAssociated(methods, owners[key.Id].Item2);
            var handlers = callbacks[key];
            Require(handlers.Where(h => h.Merged).Select(h => h.Handler).ToHashSet()
                .SetEquals(methods.Where(m => m.Kind == MemberKind.Handler).Select(m => m.Source)),
                "missing or unexpected merged handler");
            if (mappings.Contains(key) || exposed.Contains(key))
                Require((exposed.Contains(key) || methods.Any(m => m.Kind is MemberKind.Overwrite or MemberKind.VirtualOverride) ||
                    SchemaVersion >= 19 && !selectors.Contains(key) && methods.Any(m => m.Unique != null) ||
                    callbacks.Contains(key) && (SchemaVersion >= 20 || methods.Any(m => m.Kind != MemberKind.Handler))) &&
                    handlers.All(h => h.Merged), "inconsistent member bindings");
        }
        foreach (var group in declarations.GroupBy(d => d.Id))
        {
            // Runtime member names may differ per target after remapping.
            var counts = selectors[group.First()].ToLookup(s => s.PrimaryHandler ?? s.Handler);
            foreach (var key in group.Skip(1))
            {
                var other = selectors[key].ToLookup(s => s.PrimaryHandler ?? s.Handler);
                Require(counts.Count == other.Count && counts.All(g => g.Count() == other[g.Key].Count()),
                    "inconsistent multi-target selectors");
            }
        }
    }

    private void ValidateSelections(HashSet<string> mods, HashSet<string> hosts)
    {
        var active = Hooks.ToDictionary(h => (h.Mod, h.Id, h.Handler, h.TargetAssembly, h.Target));
        var selectors = new HashSet<(string, string, string, string, string, string, string?)>();
        var bindings = new HashSet<(string, string, string, string, string)>();
        var policies = new Dictionary<(string, string, string, string, string), (int, int, int, int, string?, InjectionPointReport?, string?, string?)>();
        var points = new Dictionary<string, (string, Guid, string)>(StringComparer.Ordinal);
        foreach (var row in Selections)
        {
            Require(row != null && mods.Contains(row.Mod) && hosts.Contains(row.TargetAssembly) &&
                !string.IsNullOrWhiteSpace(row.Id) && !string.IsNullOrWhiteSpace(row.Handler) &&
                !string.IsNullOrWhiteSpace(row.TargetType) && !string.IsNullOrWhiteSpace(row.Method) &&
                (row.Signature == null || row.Signature.StartsWith('(') && row.Signature.EndsWith(')')) &&
                selectors.Add((row.Mod, row.Id, row.TargetAssembly, row.TargetType, row.PrimaryHandler ?? row.Handler, row.Method, row.Signature)), "invalid or duplicate selector");
            var s = row!;
            if (s.PointSpec?.StartsWith(ExpressionPattern.Prefix, StringComparison.Ordinal) == true)
                Require(SchemaVersion >= 18 && ExpressionPattern.TryParse(s.PointSpec[ExpressionPattern.Prefix.Length..],
                    out _, out _, report: true), "invalid expression selector");
            var key = (s.Mod, s.Id, s.TargetAssembly, s.TargetType, s.PrimaryHandler ?? s.Handler);
            if (s.PrimaryHandler is { } primary)
            {
                static string? OwnerAndMethod(string text)
                {
                    int start = text.IndexOf(' '), end = text.IndexOf('(');
                    return start > 0 && end > start + 1 && text.EndsWith(')') ? text[(start + 1)..end] : null;
                }
                Require(SchemaVersion >= 18 && s.Target != null && primary != s.Handler &&
                    OwnerAndMethod(primary) is { } owner && owner.Contains("::") && owner == OwnerAndMethod(s.Handler),
                    "invalid surrogate declaration");
            }
            string? declared = s.Slices.Length == 0 ? null : JsonSerializer.Serialize(s.Slices
                .Select(b => b == null ? null : new { b.Id, b.Selector, b.From, b.To }));
            var limits = (s.Require, s.Expect, s.Allow, s.Ordinal, s.Group, s.CustomPoint, s.PointSpec, declared);
            if (s.CustomPoint is { } point)
            {
                var identity = (point.Provider, point.ModuleVersionId, point.Revision);
                Require(PluginProfiles.ValidId(point.Id) && !string.IsNullOrWhiteSpace(point.Revision) &&
                    point.ModuleVersionId != Guid.Empty && !string.IsNullOrWhiteSpace(point.Provider) &&
                    (points.TryAdd(point.Id, identity) || points[point.Id] == identity), "invalid injection point identity");
            }
            Require(policies.TryAdd(key, limits) || policies[key] == limits, "inconsistent selection declarations");
            Require(s.Require >= 0 && s.Candidates >= s.Require && s.Candidates <= s.Allow && s.Expect >= -1 &&
                s.Ordinal >= -1 && s.Ordinal < s.Allow && (s.Candidates == 0 || s.Ordinal < s.Candidates) &&
                s.Selected == (s.Ordinal < 0 || s.Candidates == 0 ? s.Candidates : 1), "invalid selection counts");
            if (s.Target == null)
            {
                Require(s.Candidates == 0, "missing required method");
                ValidateSlices(s, null);
                continue;
            }
            var binding = (s.Mod, s.Id, s.Handler, s.TargetAssembly, s.Target);
            Require(s.Target.Contains($" {s.TargetType}::{s.Method}(", StringComparison.Ordinal) &&
                bindings.Add(binding), "invalid or repeated method binding");
            HookReport? h = null;
            if (s.Selected > 0)
                Require(active.Remove(binding, out h) && s.Selected == h.Sites && h.CustomPoint == s.CustomPoint &&
                    (s.PrimaryHandler == null || h.Point is HookKind.Head or HookKind.Return or HookKind.Tail) &&
                    (h.Point is not (HookKind.Head or HookKind.Tail or HookKind.WrapMethod) || s.Ordinal == -1) &&
                    ValidPointSpec(s, h) &&
                    (h.Point is not (HookKind.Head or HookKind.Tail or HookKind.WrapMethod) || s.Candidates == 1), "selection does not match its hook");
            if (h != null)
                Require(h.GenericBinding?.Matches(s) ?? (!s.TargetType.EndsWith('>') && !s.Method.EndsWith('>')),
                    "missing or inconsistent generic binding");
            ValidateSlices(s, h);
        }
        Require(active.Count == 0, "hook with no selector");
        var pending = Selections.Where(s => s.Group != null).GroupBy(s => (s.Mod, s.Id, s.Group!, s.TargetAssembly, s.TargetType))
            .ToDictionary(g => g.Key, g => (Total: g.Count(), Matched: g.Count(s => s.Selected > 0)));
        foreach (var g in Groups)
            Require(g != null && !string.IsNullOrWhiteSpace(g.Name) && g.Min >= 0 &&
                pending.Remove((g.Mod, g.Id, g.Name, g.TargetAssembly, g.TargetType), out var counts) && g.Matched == counts.Matched &&
                g.Total == counts.Total && g.Matched >= g.Min && g.Matched <= g.Max, "invalid injection group");
        Require(pending.Count == 0, "missing injection group");
    }

    private void ValidateConstructors(HashSet<string> hosts)
    {
        var ranks = Profile == null ? null : Mods.Select((mod, i) => (mod.Name, i)).ToDictionary(x => x.Name, x => x.i);
        bool Follows(InitializerReport item, InitializerReport previous) =>
            ranks != null && item.Mod != previous.Mod ? ranks[item.Mod] > ranks[previous.Mod] :
                string.CompareOrdinal(item.Id, previous.Id) > 0;
        var byMethod = new Dictionary<(string, string), ConstructorReport>();
        var active = new HashSet<(string, string, bool)>();
        var fields = Members.Where(m => m.HasInitializer)
            .ToLookup(m => (m.TargetAssembly, m.TargetType, m.IsStatic), m => (m.Mod, m.Id, m.Source));
        var roots = new Dictionary<(string, string, bool), InitializerReport[]>();
        foreach (var c in Constructors)
        {
            Require(c != null && Enum.IsDefined(c.Kind) && hosts.Contains(c.TargetAssembly) &&
                !string.IsNullOrWhiteSpace(c.TargetType) && Hash(c.BodySha256) &&
                byMethod.TryAdd((c.TargetAssembly, c.Method), c), "invalid or duplicate constructor");
            bool isStatic = c!.Kind == ConstructorKind.Static;
            var key = (c.TargetAssembly, c.TargetType, isStatic);
            active.Add(key);
            string prefix = $"System.Void {c.TargetType}::";
            Require(isStatic ? c.Method == prefix + ".cctor()" && c.Calls == null :
                !c.Synthesized && !c.BeforeFieldInit && c.Method.StartsWith(prefix + ".ctor(", StringComparison.Ordinal) &&
                c.Method.EndsWith(')') && c.Calls != null && c.Calls.Contains("::.ctor(", StringComparison.Ordinal) &&
                (c.Kind == ConstructorKind.Delegating) == c.Calls.StartsWith(prefix + ".ctor(", StringComparison.Ordinal),
                "constructor shape");
            if (c.Kind == ConstructorKind.Delegating)
            {
                Require(c.Initializers.Length == 0, "delegating constructor has field stores");
                continue;
            }
            var pending = fields[key].ToHashSet();
            InitializerReport? previous = null;
            foreach (var item in c.Initializers)
            {
                Require(item != null && Hash(item.BodySha256) && pending.Remove((item.Mod, item.Id, item.Field)),
                    "invalid or repeated field initializer");
                if (previous != null)
                    Require(item!.Id == previous.Id ?
                        item.Priority == previous.Priority && item.Mod == previous.Mod && item.BodySha256 == previous.BodySha256 :
                        item.Priority < previous.Priority || item.Priority == previous.Priority &&
                        Follows(item, previous), "initializer order");
                previous = item;
            }
            Require(pending.Count == 0, "missing initialized field");
            if (!roots.TryAdd(key, c.Initializers))
                Require(roots[key].SequenceEqual(c.Initializers), "inconsistent stores across constructors");
        }
        foreach (var c in Constructors)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var current = c;
            while (current.Kind == ConstructorKind.Delegating)
            {
                Require(seen.Add(current.Method), "cyclic constructor chain");
                Require(byMethod.TryGetValue((current.TargetAssembly, current.Calls!), out var next),
                    "unresolved delegated constructor");
                current = next!;
            }
        }
        var expected = fields.Select(g => g.Key).ToHashSet();
        var targets = Targets.ToDictionary(t => (t.Assembly, t.Method));
        foreach (var hook in Hooks.Where(h => h.Target.Contains("::.ctor(", StringComparison.Ordinal) ||
            h.Target.Contains("::.cctor(", StringComparison.Ordinal)))
        {
            var key = (hook.TargetAssembly, hook.Target);
            Require(byMethod.TryGetValue(key, out var c) && hook.Point == HookKind.Return &&
                !hook.Cancellable && !hook.DirectResult && targets[key].BodySha256 == c.BodySha256,
                "invalid constructor callback");
            expected.Add((c!.TargetAssembly, c.TargetType, c.Kind == ConstructorKind.Static));
        }
        Require(active.SetEquals(expected) && active.SetEquals(roots.Keys), "missing or unexpected constructor plan");
    }
}
