using System.Text.Json;
using System.Text.Json.Serialization;

namespace Astra.Mixin.Weaver;

public enum AuditStatus { Ready, Review, Blocked }
public enum FindingSeverity { Info, Review, Error }

/// <summary>One exclusive claim. An existing host implementation has no mixin ID.</summary>
public sealed record ConflictParticipant(string Assembly, string? Id, string Role, string Member,
    int? Priority = null, int? Order = null)
{
    internal static ConflictParticipant FromHook(Hook hook) =>
        new(hook.Handler.Module.Assembly.Name.Name, hook.Id, hook.Point.ToString(), hook.HandlerName,
            hook.Priority, hook.Order);
}

public sealed record AuditFinding(FindingSeverity Severity, string Code, string Message,
    string? Assembly = null, string? Target = null, int? Offset = null,
    string? Mod = null, string? Id = null, string? Handler = null,
    string? Before = null, string? After = null)
{
    public ConflictParticipant[] Participants { get; init; } = [];
    public string? Resolution { get; init; }
}

public sealed record SiteParticipant(string Mod, string Id, string Handler, HookKind Point,
    Shift? Shift, int? ArgumentIndex, int Priority, int Order, int? LocalIndex, LocalAccess? LocalAccess,
    CapturedLocal[] CapturedLocals, string[] ModifiedArguments, bool CaptureReceiver,
    At? Operation, string? ArrayType, bool ArrayContext)
{
    public GenericBindingReport? GenericBinding { get; init; }
    public string? CallbackId { get; init; }
    public bool CancelOnSet { get; init; }
    public InjectionPointReport? CustomPoint { get; init; }
    public AssignmentReport? Assignment { get; init; }
    public FieldAccess? Access { get; init; }
    public int? LocalTypeOrdinal { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalName? LocalSymbol { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SharedValue[]? Shares { get; init; }
}

public sealed record AuditedSite(string Assembly, string Target, int Offset, string Instruction,
    bool Conflict, SiteParticipant[] Chain);

public sealed record AuditReport(string Host, int HookCount, AuditedSite[] Sites, AuditFinding[] Findings)
{
    public MemberReport[] Members { get; init; } = [];
    public InterfaceReport[] Interfaces { get; init; } = [];
    public ConstructorReport[] Constructors { get; init; } = [];
    public SelectionReport[] Selections { get; init; } = [];
    public GroupReport[] Groups { get; init; } = [];
    public EnvironmentReport Environment { get; init; } = EnvironmentReport.Empty;
    public PluginProfile? Profile { get; init; }
    public MixinTargetReport[] MixinTargets { get; init; } = [];
    public RefmapReport[] Refmaps { get; init; } = [];
    public bool ComparedToBaseline { get; init; }
    public AuditStatus Status => Findings.Any(f => f.Severity == FindingSeverity.Error) ? AuditStatus.Blocked :
        Findings.Any(f => f.Severity == FindingSeverity.Review) ? AuditStatus.Review : AuditStatus.Ready;
    public string ToJson() => JsonSerializer.Serialize(this, PlanSnapshot.Options);
}

internal sealed class AuditCollector(string host)
{
    public string Host { get; set; } = host;
    public EnvironmentReport Environment { get; set; } = EnvironmentReport.Empty;
    public PluginProfile? Profile { get; set; }
    public MixinTargetReport[] MixinTargets { get; set; } = [];
    public RefmapReport[] Refmaps { get; set; } = [];
    public bool ComparedToBaseline { get; set; }
    public HookReport[] Hooks { get; set; } = [];
    public MemberReport[] Members { get; set; } = [];
    public InterfaceReport[] Interfaces { get; set; } = [];
    public ConstructorReport[] Constructors { get; set; } = [];
    public SelectionReport[] Selections { get; set; } = [];
    public GroupReport[] Groups { get; set; } = [];
    public TargetFingerprint[] Targets { get; set; } = [];
    public List<AuditFinding> Findings { get; } = [];
    public AuditFinding[] SharedWrites { get; set; } = [];

    public void Error(MixinException error, string? mod = null, string? id = null, string? handler = null,
        string? assembly = null, string? target = null) =>
        Findings.Add(new(FindingSeverity.Error, error.Code, error.Message, assembly, target, Mod: mod, Id: id, Handler: handler));

    public void Conflict(MixinException error, ConflictParticipant[] participants, string resolution,
        string? assembly = null, string? target = null, int? offset = null, string? mod = null, string? id = null) =>
        Findings.Add(new(FindingSeverity.Error, error.Code, error.Message, assembly, target, offset, mod, id)
        { Participants = participants, Resolution = resolution });

    public AuditReport Finish()
    {
        var denied = SharedWrites.Where(f => f.Severity == FindingSeverity.Error)
            .Select(f => (f.Assembly, f.Target, f.Offset)).ToHashSet();
        var originals = Targets.SelectMany(t => t.Sites.Select(site =>
            (Key: (t.Assembly, t.Method, site.Offset), site.Instruction))).ToDictionary(s => s.Key, s => s.Instruction);
        // The existing plan order is the dispatch order at each physical site.
        var sites = Hooks.SelectMany(h => h.Offsets.Select(offset => (h, offset)))
            .GroupBy(p => (p.h.TargetAssembly, p.h.Target, p.offset), p => p.h)
            .OrderBy(g => g.Key.TargetAssembly, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Target, StringComparer.Ordinal).ThenBy(g => g.Key.offset)
            .Select(g => new AuditedSite(g.Key.TargetAssembly, g.Key.Target, g.Key.offset,
                originals.GetValueOrDefault(g.Key, ""), g.Count(h => h.Point == HookKind.Redirect) > 1 ||
                    denied.Contains((g.Key.TargetAssembly, g.Key.Target, g.Key.offset)),
                g.Select(h => new SiteParticipant(h.Mod, h.Id, h.Handler, h.Point, h.Shift, h.ArgumentIndex,
                    h.Priority, h.Order, h.LocalIndex, h.LocalAccess,
                    h.CapturedLocals, h.ModifiedArguments, h.CaptureReceiver, h.Operation, h.ArrayType, h.ArrayContext)
                {
                    GenericBinding = h.GenericBinding,
                    CallbackId = h.CallbackId,
                    CancelOnSet = h.CancelOnSet,
                    CustomPoint = h.CustomPoint,
                    Access = h.Access,
                    LocalTypeOrdinal = h.LocalTypeOrdinal,
                    LocalSymbol = h.LocalSymbol,
                    Shares = h.Shares,
                    Assignment = h.Assignments.Length == 0 ? null :
                            h.Assignments[Array.BinarySearch(h.Offsets, g.Key.offset)]
                }).ToArray())).ToArray();
        // Compare the baseline first. A shared site must never obscure the reason
        // for rejecting a plan, even when only one sharing policy is strict.
        var findings = Findings.Concat(SharedWrites.Where(f => f.Severity == FindingSeverity.Error))
            .Concat(SharedWrites.Where(f => f.Severity != FindingSeverity.Error))
            .Concat(Selections.Where(s => s.ExpectationMissed).Select(s => s.ExpectationFinding()));
        return new(Host, Hooks.Length, sites, findings.ToArray())
        {
            Environment = Environment,
            Profile = Profile,
            MixinTargets = MixinTargets,
            Refmaps = Refmaps,
            ComparedToBaseline = ComparedToBaseline,
            Members = Members,
            Interfaces = Interfaces,
            Constructors = Constructors,
            Selections = Selections,
            Groups = Groups
        };
    }
}
