using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Astra.Mixin.Weaver;

public sealed class MixinException(string code, string message, Exception? inner = null)
    : Exception($"{code}: {message}", inner)
{
    public string Code { get; } = code;
}

public enum HookKind
{
    Head, ModifyConstant, ModifyArg, Redirect, Return, Invoke, Field,
    WrapOperation, ModifyExpressionValue, ModifyVariable, ModifyArgs,
    NewObject, ArrayRead, ArrayWrite, ModifyArray, WrapMethod, Custom,
    Tail, Jump, Constant, InvokeAssign, Multi, WrapWithCondition, ModifyReceiver
}

public sealed record SliceRange(int StartOffset, int EndOffset);
public sealed record CapturedLocal(int Index, string Type)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalName? Symbol { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Writable { get; init; }
    /// <summary>Null for an explicit index, -1 for a unique live slot, otherwise its rank by type.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TypeOrdinal { get; init; }
}

/// <summary>Per-invocation storage. A null namespace means the declaring mixin ID.</summary>
public sealed record SharedValue(string Id, string Type, string? Namespace = null);

/// <summary>Source call for each InvokeAssign anchor in Offsets. No local means the call itself is the anchor.</summary>
public sealed record AssignmentReport(int CallOffset, int? LocalIndex)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Through { get; init; }
}

public sealed record HookReport(
    string Id, string Mod, string Target, HookKind Point, string Handler, int Priority, int Order,
    bool Cancellable, int Sites, int[] Offsets, int? ArgumentIndex, bool DirectResult)
{
    [JsonRequired] public GenericBindingReport? GenericBinding { get; init; }
    [JsonRequired] public string? CallbackId { get; init; }
    [JsonRequired] public bool CancelOnSet { get; init; }
    [JsonRequired] public InjectionPointReport? CustomPoint { get; init; }
    public string TargetAssembly { get; init; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Merged { get; init; }
    public Shift? Shift { get; init; }
    public FieldAccess? Access { get; init; }
    public SliceRange? Slice { get; init; }
    public bool CaptureReceiver { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LocalIndex { get; init; }
    [JsonRequired] public int? LocalTypeOrdinal { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalName? LocalSymbol { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalAccess? LocalAccess { get; init; }
    [JsonRequired] public AssignmentReport[] Assignments { get; init; } = [];
    public string[] Members { get; init; } = [];
    public required CapturedLocal[] CapturedLocals { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SharedValue[]? Shares { get; init; }
    public required At? Operation { get; init; }
    public string? ArrayType { get; init; }
    public bool ArrayContext { get; init; }
    public required string[] ModifiedArguments { get; init; }
}

public sealed record ModuleImage(string Name, string FilePath, ReadOnlyMemory<byte> Bytes)
{
    public string Sha256 => Convert.ToHexString(SHA256.HashData(Bytes.Span));
}

public sealed record WeaveRequest(string HostPath, IReadOnlyList<string> ModPaths, IReadOnlyList<string> LibraryDirectories)
{
    // File-loaded game modules need the CLI's separate on-disk launch path.
    internal IReadOnlyList<string> HostModules { get; init; } = [];
    internal bool ReportSharedWrites { get; init; }
    internal bool StrictReturns { get; init; }
    /// <summary>Block overlapping expression edits from different mod assemblies before emitting any code.</summary>
    public bool StrictExpressions { get; init; }
    public MixinEnvironment Environment { get; init; } = new();
    /// <summary>Factories must return fresh instances. The planner disposes request-owned extensions.</summary>
    public IReadOnlyList<Func<IMixinConfigPlugin>> ConfigPlugins { get; init; } = [];
    public IReadOnlyList<Func<IMixinService>> Services { get; init; } = [];
    public string? ProfilePath { get; init; }
    /// <summary>Select an embedded mapping environment. Leave unset for development names.</summary>
    public string? MappingEnvironment { get; init; }
    /// <summary>Explicit, plugin-scoped refmaps overriding embedded data for this request.</summary>
    public IReadOnlyList<string> RefmapPaths { get; init; } = [];
    /// <summary>Explicitly trusted executable selectors, scoped to this request.</summary>
    public IReadOnlyList<InjectionPoint> InjectionPoints { get; init; } = [];
}

public sealed record DependencyImage(ModuleImage Image, string Version, string OriginalSha256,
    bool IsHostLibrary, bool Woven);

public sealed record WeaveResult(ModuleImage Host, string OriginalSha256,
    IReadOnlyList<ModuleImage> Mods, IReadOnlyList<HookReport> Hooks)
{
    internal AuditFinding[] SharedWrites { get; init; } = [];
    public EnvironmentReport Environment { get; init; } = EnvironmentReport.Empty;
    public PluginProfile? Profile { get; init; }
    public IReadOnlyList<MixinTargetReport> MixinTargets { get; init; } = [];
    public IReadOnlyList<RefmapReport> Refmaps { get; init; } = [];
    public IReadOnlyList<DependencyImage> Dependencies { get; init; } = [];
    public IReadOnlyList<TargetFingerprint> Targets { get; init; } = [];
    public IReadOnlyList<MemberReport> Members { get; init; } = [];
    public IReadOnlyList<InterfaceReport> Interfaces { get; init; } = [];
    public IReadOnlyList<SelectionReport> Selections { get; init; } = [];
    public IReadOnlyList<GroupReport> Groups { get; init; } = [];
    public IReadOnlyList<ConstructorReport> Constructors { get; init; } = [];

    /// <summary>A path-independent record of this weave, captured before IL edits.</summary>
    public PlanSnapshot Snapshot() => new(Host.Name, OriginalSha256, Host.Sha256,
        Mods.Select(m => new PlanMod(m.Name, m.Sha256)).ToArray(),
        Dependencies.Select(d => new PlanDependency(d.Image.Name, d.Version, d.IsHostLibrary,
            d.Woven, d.OriginalSha256, d.Image.Sha256)).ToArray(), Hooks.ToArray(),
        PlanSnapshot.CurrentSchema, Targets.ToArray(), Members.ToArray(), Interfaces.ToArray(), Constructors.ToArray(),
        Selections.ToArray(), Groups.ToArray())
    { Environment = Environment, Profile = Profile, Refmaps = Refmaps.ToArray(), MixinTargets = MixinTargets.ToArray() };
}
