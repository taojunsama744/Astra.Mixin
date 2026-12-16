# Astra Mixin 公开 API 清单

本清单记录 1.7.0-preview.1 构建出的契约、织入器和运行时程序集。按程序集、类型和签名排序。回归测试会比较公开签名、特性适用范围、枚举值和参数默认值。不包含隐式构造器、记录类型的编译器辅助方法、命令行选项和方法实现。

用 `dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --public-api` 查看当前构建结果。更新清单前请先核对差异并记录插件的迁移方式。[离线包检查](../eng/Commands/CheckPublicApi.cs)还会从新建的 NuGet 使用方重读签名，逐字节核对便携 CLI、工具包和三个库的副本。1.0 的[冻结清单](../eng/frozen-1.0.json)保留原貌，1.1 和 1.2 的增量分别核对。

## Astra.Mixin

```text
[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.AccessorAttribute : System.Attribute
    public AccessorAttribute()
    public AccessorAttribute(System.Type declaringType)
    public AccessorAttribute(System.Type declaringType, string field)
    public AccessorAttribute(string field)
    public System.Type? DeclaringType { get; }
    public string Field { get; }

[AttributeUsage(Class, AllowMultiple=True, Inherited=False)]
public sealed class Astra.Mixin.AddMixinAttribute : System.Attribute
    public AddMixinAttribute(params System.Type[] sources)
    public System.Type[] Sources { get; }

[AttributeUsage(Method, AllowMultiple=True, Inherited=False)]
public sealed class Astra.Mixin.AlsoAtAttribute : System.Attribute
    public AlsoAtAttribute(Astra.Mixin.At at)
    public Astra.Mixin.At At { get; }
    public Astra.Mixin.FieldAccess Access { get; init; }
    public Astra.Mixin.JumpKind Jump { get; init; }
    public System.Type? Owner { get; init; }
    public System.Type[]? CallGenericArguments { get; init; }
    public System.Type[]? CallParameterTypes { get; init; }
    public int AtOrdinal { get; init; }
    public int StringArgIndex { get; init; }
    public object? Constant { get; init; }
    public string Slice { get; init; }
    public string? Member { get; init; }
    public string? StringArg { get; init; }

[AttributeUsage(Method, AllowMultiple=True, Inherited=False)]
public sealed class Astra.Mixin.AlsoTargetAttribute : System.Attribute
    public AlsoTargetAttribute(string method)
    public System.Type[]? GenericArguments { get; init; }
    public System.Type[]? ParameterTypes { get; init; }
    public string Method { get; }

public enum Astra.Mixin.ArrayAccess : int
    Read = 0
    Write = 1

public enum Astra.Mixin.At : int
    ArrayRead = 5
    ArrayWrite = 6
    Constant = 10
    Custom = 7
    Field = 3
    Head = 0
    Invoke = 2
    InvokeAssign = 11
    Jump = 9
    NewObject = 4
    Return = 1
    Tail = 8

public abstract class Astra.Mixin.CallSiteAttribute : Astra.Mixin.SiteAttribute
    protected CallSiteAttribute(string method, System.Type owner, string callee)
    public System.Type Owner { get; }
    public System.Type[]? CallGenericArguments { get; init; }
    public System.Type[]? CallParameterTypes { get; init; }
    public int StringArgIndex { get; init; }
    public string Callee { get; }
    public string? StringArg { get; init; }

public class Astra.Mixin.CallbackInfo
    public Astra.Mixin.At Point { get; }
    public CallbackInfo(bool cancellable)
    public CallbackInfo(bool cancellable, string id, Astra.Mixin.At point)
    public bool Cancellable { get; }
    public bool IsCancelled { get; }
    public string Id { get; }
    public void Cancel()

public sealed class Astra.Mixin.CallbackInfo<T> : Astra.Mixin.CallbackInfo
    public CallbackInfo(T result, bool cancellable)
    public CallbackInfo(T result, bool cancellable, string id, Astra.Mixin.At point, bool cancelOnSet)
    public CallbackInfo(bool cancellable)
    public CallbackInfo(bool cancellable, string id)
    public T ReturnValue { get; set; }
    public void CancelWith(T value)

public readonly ref struct Astra.Mixin.CallbackRef
    public Astra.Mixin.At Point { get; }
    public CallbackRef(bool cancellable, ref bool cancelled)
    public CallbackRef(bool cancellable, ref bool cancelled, string id, Astra.Mixin.At point)
    public bool Cancellable { get; }
    public bool IsCancelled { get; }
    public string Id { get; }
    public void Cancel()

public readonly ref struct Astra.Mixin.CallbackRef<T>
    public Astra.Mixin.At Point { get; }
    public CallbackRef(bool cancellable, ref bool cancelled, ref T value, bool atHead)
    public CallbackRef(bool cancellable, ref bool cancelled, ref T value, string id, Astra.Mixin.At point, bool cancelOnSet)
    public T ReturnValue { get; set; }
    public bool Cancellable { get; }
    public bool IsCancelled { get; }
    public string Id { get; }
    public void Cancel()
    public void CancelWith(T value)

public static class Astra.Mixin.Constructors
    public const string Instance = ".ctor"
    public const string Static = ".cctor"

[AttributeUsage(Method, AllowMultiple=True, Inherited=False)]
public sealed class Astra.Mixin.DefinitionAttribute : System.Attribute
    public DefinitionAttribute(string id)
    public System.Type? Type { get; init; }
    public System.Type[]? ParameterTypes { get; init; }
    public int Argument { get; init; }
    public int Local { get; init; }
    public string Id { get; }
    public string? Field { get; init; }
    public string? Method { get; init; }

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.ExpressionAttribute : System.Attribute
    public ExpressionAttribute(string pattern)
    public string Pattern { get; }

public enum Astra.Mixin.FieldAccess : int
    Read = 0
    Write = 1

[AttributeUsage(Class, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.GenerateMixinAttribute : System.Attribute
    public GenerateMixinAttribute()

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.GroupAttribute : System.Attribute
    public GroupAttribute(string name)
    public int Max { get; init; }
    public int Min { get; init; }
    public string Name { get; }

public interface Astra.Mixin.IMixinConfigPlugin : Astra.Mixin.IMixinExtension
    Astra.Mixin.MixinVote ShouldApplyMixin(Astra.Mixin.MixinContext context, Astra.Mixin.MixinCandidate candidate)
    void OnLoad(Astra.Mixin.MixinContext context)
    void OnPlanReady(Astra.Mixin.MixinContext context, System.Collections.Generic.IReadOnlyList<Astra.Mixin.MixinCandidate> selected)

public interface Astra.Mixin.IMixinExtension
    string Id { get; }
    string Revision { get; }

public interface Astra.Mixin.IMixinRegistry
    void Add(Astra.Mixin.IMixinConfigPlugin plugin)
    void Add(Astra.Mixin.InjectionPoint point)

public interface Astra.Mixin.IMixinService : Astra.Mixin.IMixinExtension
    void Configure(Astra.Mixin.MixinContext context, Astra.Mixin.IMixinRegistry registry)

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.InjectAttribute : Astra.Mixin.SiteAttribute
    public Astra.Mixin.At At { get; }
    public Astra.Mixin.FieldAccess Access { get; init; }
    public Astra.Mixin.JumpKind Jump { get; init; }
    public Astra.Mixin.Shift Shift { get; init; }
    public InjectAttribute(string method, Astra.Mixin.At at)
    public System.Type? Owner { get; init; }
    public System.Type[]? CallGenericArguments { get; init; }
    public System.Type[]? CallParameterTypes { get; init; }
    public bool CancelOnSet { get; init; }
    public bool Cancellable { get; init; }
    public bool CaptureInstance { get; init; }
    public bool RequireStore { get; init; }
    public int AssignmentWindow { get; init; }
    public int AtOrdinal { get; init; }
    public int StringArgIndex { get; init; }
    public object? Constant { get; init; }
    public string? Id { get; init; }
    public string? Member { get; init; }
    public string? StringArg { get; init; }

public sealed record Astra.Mixin.InjectionInstruction : System.IEquatable<Astra.Mixin.InjectionInstruction>
    public InjectionInstruction(int Offset, string OpCode, string? OwnerAssembly, string? Owner, string? Member, string? Signature, int? Int32Value, string? StringValue, int? LocalIndex)
    public int Offset { get; init; }
    public int? Int32Value { get; init; }
    public int? LocalIndex { get; init; }
    public string OpCode { get; init; }
    public string? Member { get; init; }
    public string? Owner { get; init; }
    public string? OwnerAssembly { get; init; }
    public string? Signature { get; init; }
    public string? StringValue { get; init; }

public abstract class Astra.Mixin.InjectionPoint
    protected InjectionPoint(string id, string revision = "1")
    public abstract System.Collections.Generic.IEnumerable<int> Find(Astra.Mixin.InjectionPointContext context)
    public string Id { get; }
    public string Revision { get; }

public sealed record Astra.Mixin.InjectionPointContext : System.IEquatable<Astra.Mixin.InjectionPointContext>
    public Astra.Mixin.MixinEnvironment Environment { get; init; }
    public InjectionPointContext(string TargetAssembly, string Target, string? Argument, System.Collections.Generic.IReadOnlyList<Astra.Mixin.InjectionInstruction> Instructions, System.Collections.Generic.IReadOnlyList<Astra.Mixin.InjectionInstruction> Candidates)
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.InjectionInstruction> Candidates { get; init; }
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.InjectionInstruction> Instructions { get; init; }
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.InjectionPointSlice> Slices { get; init; }
    public string Target { get; init; }
    public string TargetAssembly { get; init; }
    public string? Argument { get; init; }

public sealed record Astra.Mixin.InjectionPointSlice : System.IEquatable<Astra.Mixin.InjectionPointSlice>
    public InjectionPointSlice(string Id, int StartOffset, int EndOffset)
    public int EndOffset { get; init; }
    public int StartOffset { get; init; }
    public string Id { get; init; }

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.IntrinsicAttribute : System.Attribute
    public IntrinsicAttribute(string? name = null)
    public bool Displace { get; init; }
    public string? Name { get; }

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.InvokerAttribute : System.Attribute
    public InvokerAttribute()
    public InvokerAttribute(System.Type declaringType)
    public InvokerAttribute(System.Type declaringType, string method)
    public InvokerAttribute(string method)
    public System.Type? DeclaringType { get; }
    public string Method { get; }

public enum Astra.Mixin.JumpKind : int
    Any = 0
    Conditional = 1
    Equal = 5
    False = 4
    GreaterThan = 7
    GreaterThanOrEqual = 8
    LessThan = 9
    LessThanOrEqual = 10
    NotEqual = 6
    True = 3
    Unconditional = 2

public enum Astra.Mixin.LocalAccess : int
    Load = 0
    Store = 1

[AttributeUsage(Parameter, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.LocalCaptureAttribute : System.Attribute
    public LocalCaptureAttribute(System.Type type)
    public LocalCaptureAttribute(int index)
    public LocalCaptureAttribute(string name)
    public System.Type? LocalType { get; }
    public bool Writable { get; init; }
    public int Index { get; }
    public int TypeOrdinal { get; init; }
    public string? Name { get; }

public abstract class Astra.Mixin.MethodPatchAttribute : System.Attribute
    protected MethodPatchAttribute(string method)
    public System.Type[]? GenericArguments { get; init; }
    public System.Type[]? ParameterTypes { get; init; }
    public int Allow { get; init; }
    public int Expect { get; init; }
    public int Order { get; init; }
    public int Require { get; init; }
    public string Method { get; }

[AttributeUsage(Class, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.MixinAttribute : System.Attribute
    public Astra.Mixin.MixinSide Side { get; init; }
    public MixinAttribute(System.Type target)
    public MixinAttribute(System.Type target, params System.Type[] additionalTargets)
    public System.Type Target { get; }
    public System.Type[] Targets { get; }
    public bool AutoMerge { get; init; }
    public int Priority { get; init; }
    public string? Id { get; init; }

public sealed record Astra.Mixin.MixinCandidate : System.IEquatable<Astra.Mixin.MixinCandidate>
    public MixinCandidate(string Mod, string Id, string MixinType, string TargetAssembly, string TargetType)
    public string Id { get; init; }
    public string MixinType { get; init; }
    public string Mod { get; init; }
    public string TargetAssembly { get; init; }
    public string TargetType { get; init; }

public sealed record Astra.Mixin.MixinContext : System.IEquatable<Astra.Mixin.MixinContext>
    public Astra.Mixin.MixinEnvironment Environment { get; init; }
    public MixinContext(Astra.Mixin.MixinEnvironment Environment, string Host, string HostVersion, string HostSha256, string? MappingEnvironment, System.Collections.Generic.IReadOnlyList<string> Mods, System.Collections.Generic.IReadOnlyList<string> ProfileFeatures)
    public System.Collections.Generic.IReadOnlyList<string> Mods { get; init; }
    public System.Collections.Generic.IReadOnlyList<string> ProfileFeatures { get; init; }
    public string Host { get; init; }
    public string HostSha256 { get; init; }
    public string HostVersion { get; init; }
    public string? MappingEnvironment { get; init; }

public sealed class Astra.Mixin.MixinEnvironment
    public Astra.Mixin.MixinSide Side { get; }
    public MixinEnvironment(Astra.Mixin.MixinSide side = Any, System.Collections.Generic.IEnumerable<string>? flags = null)
    public System.Collections.Generic.IReadOnlyList<string> Flags { get; }
    public bool HasFlag(string name)

[AttributeUsage(Class, AllowMultiple=True, Inherited=False)]
public sealed class Astra.Mixin.MixinInterfaceAttribute : System.Attribute
    public MixinInterfaceAttribute()
    public MixinInterfaceAttribute(System.Type contract)
    public System.Type? Contract { get; }
    public string? Prefix { get; init; }

public enum Astra.Mixin.MixinSide : int
    Any = 0
    Client = 1
    Server = 2

public sealed record Astra.Mixin.MixinVote : System.IEquatable<Astra.Mixin.MixinVote>
    public MixinVote(bool Apply, string Reason)
    public bool Apply { get; init; }
    public static Astra.Mixin.MixinVote Allow(string reason)
    public static Astra.Mixin.MixinVote Skip(string reason)
    public string Reason { get; init; }

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.ModifyArgAttribute : Astra.Mixin.CallSiteAttribute
    public ModifyArgAttribute(string method, System.Type owner, string callee)
    public ModifyArgAttribute(string method, System.Type owner, string callee, int index)
    public bool CaptureReceiver { get; init; }
    public int Index { get; }

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.ModifyArgsAttribute : Astra.Mixin.CallSiteAttribute
    public ModifyArgsAttribute(string method, System.Type owner, string callee)
    public bool CaptureReceiver { get; init; }

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.ModifyArrayAttribute : Astra.Mixin.SiteAttribute
    public Astra.Mixin.ArrayAccess Access { get; }
    public ModifyArrayAttribute(string method, System.Type arrayType, Astra.Mixin.ArrayAccess access)
    public System.Type ArrayType { get; }

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.ModifyConstantAttribute : Astra.Mixin.SiteAttribute
    public ModifyConstantAttribute(string method, double value)
    public ModifyConstantAttribute(string method, float value)
    public ModifyConstantAttribute(string method, int value)
    public ModifyConstantAttribute(string method, long value)
    public ModifyConstantAttribute(string method, string value)
    public object Value { get; }

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.ModifyExpressionValueAttribute : Astra.Mixin.CallSiteAttribute
    public Astra.Mixin.At Kind { get; init; }
    public ModifyExpressionValueAttribute(string method)
    public ModifyExpressionValueAttribute(string method, System.Type owner, string member)

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.ModifyReceiverAttribute : Astra.Mixin.CallSiteAttribute
    public Astra.Mixin.FieldAccess? FieldAccess { get; }
    public ModifyReceiverAttribute(string method, System.Type owner, string callee)
    public ModifyReceiverAttribute(string method, System.Type owner, string field, Astra.Mixin.FieldAccess access)

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.ModifyReturnValueAttribute : Astra.Mixin.MethodPatchAttribute
    public ModifyReturnValueAttribute(string method)

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.ModifyVariableAttribute : Astra.Mixin.SiteAttribute
    public Astra.Mixin.LocalAccess Access { get; }
    public ModifyVariableAttribute(string method, System.Type type, Astra.Mixin.LocalAccess access)
    public ModifyVariableAttribute(string method, int index, Astra.Mixin.LocalAccess access)
    public ModifyVariableAttribute(string method, string name, Astra.Mixin.LocalAccess access)
    public System.Type? LocalType { get; }
    public int Index { get; }
    public int TypeOrdinal { get; init; }
    public string? Name { get; }

[AttributeUsage(Class, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.OptionalMixinAttribute : System.Attribute
    public Astra.Mixin.MixinSide Side { get; init; }
    public OptionalMixinAttribute(string assembly, string typeName)
    public bool AutoMerge { get; init; }
    public int Priority { get; init; }
    public string Assembly { get; }
    public string TypeName { get; }
    public string? Id { get; init; }

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.OverwriteAttribute : System.Attribute
    public OverwriteAttribute(string? name = null)
    public string? Name { get; }

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.RedirectAttribute : Astra.Mixin.CallSiteAttribute
    public Astra.Mixin.ArrayAccess? ArrayAccess { get; }
    public Astra.Mixin.FieldAccess? FieldAccess { get; }
    public RedirectAttribute(string method, System.Type arrayType, Astra.Mixin.ArrayAccess access)
    public RedirectAttribute(string method, System.Type owner, string callee)
    public RedirectAttribute(string method, System.Type owner, string field, Astra.Mixin.FieldAccess access)

[AttributeUsage(Method, Field, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.ShadowAttribute : System.Attribute
    public ShadowAttribute(string? name = null)
    public System.Type? DeclaringType { get; init; }
    public bool SearchBaseTypes { get; init; }
    public string? Name { get; }
    public string? Prefix { get; init; }
    public string[] Aliases { get; init; }

[AttributeUsage(Parameter, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.ShareAttribute : System.Attribute
    public ShareAttribute(string id)
    public string Id { get; }
    public string? Namespace { get; init; }

public enum Astra.Mixin.Shift : int
    After = 1
    Before = 0

public abstract class Astra.Mixin.SiteAttribute : Astra.Mixin.MethodPatchAttribute
    protected SiteAttribute(string method)
    public int Ordinal { get; init; }
    public string Slice { get; init; }
    public string? Point { get; init; }
    public string? PointArgument { get; init; }

[AttributeUsage(Method, AllowMultiple=True, Inherited=False)]
public sealed class Astra.Mixin.SliceAttribute : System.Attribute
    public Astra.Mixin.At FromKind { get; init; }
    public Astra.Mixin.At ToKind { get; init; }
    public Astra.Mixin.FieldAccess FromAccess { get; init; }
    public Astra.Mixin.FieldAccess ToAccess { get; init; }
    public Astra.Mixin.JumpKind FromJump { get; init; }
    public Astra.Mixin.JumpKind ToJump { get; init; }
    public Astra.Mixin.Shift FromShift { get; init; }
    public Astra.Mixin.Shift ToShift { get; init; }
    public SliceAttribute()
    public System.Type? FromOwner { get; init; }
    public System.Type? ToOwner { get; init; }
    public System.Type[]? FromParameterTypes { get; init; }
    public System.Type[]? ToParameterTypes { get; init; }
    public int FromOrdinal { get; init; }
    public int ToOrdinal { get; init; }
    public object? FromConstant { get; init; }
    public object? ToConstant { get; init; }
    public string Id { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.SurrogateAttribute : System.Attribute
    public SurrogateAttribute()

[AttributeUsage(Method, Property, Field, Event, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.UniqueAttribute : System.Attribute
    public Astra.Mixin.UniqueConflict Conflict { get; init; }
    public UniqueAttribute()

public enum Astra.Mixin.UniqueConflict : int
    Error = 2
    Isolate = 0
    Rename = 1

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.VirtualOverrideAttribute : System.Attribute
    public VirtualOverrideAttribute(string? name = null)
    public string? Name { get; }

[AttributeUsage(Assembly, AllowMultiple=False, Inherited=True)]
public sealed class Astra.Mixin.WovenAttribute : System.Attribute
    public WovenAttribute()

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.WrapMethodAttribute : Astra.Mixin.MethodPatchAttribute
    public WrapMethodAttribute(string method)

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.WrapOperationAttribute : Astra.Mixin.CallSiteAttribute
    public Astra.Mixin.ArrayAccess? ArrayAccess { get; }
    public Astra.Mixin.FieldAccess? FieldAccess { get; }
    public WrapOperationAttribute(string method)
    public WrapOperationAttribute(string method, System.Type arrayType, Astra.Mixin.ArrayAccess access)
    public WrapOperationAttribute(string method, System.Type owner, string callee)
    public WrapOperationAttribute(string method, System.Type owner, string field, Astra.Mixin.FieldAccess access)

[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.WrapWithConditionAttribute : Astra.Mixin.CallSiteAttribute
    public Astra.Mixin.FieldAccess? FieldAccess { get; }
    public WrapWithConditionAttribute(string method, System.Type owner, string callee)
    public WrapWithConditionAttribute(string method, System.Type owner, string field, Astra.Mixin.FieldAccess access)

```

## Astra.Mixin.Weaver

```text
public sealed record Astra.Mixin.Weaver.AssignmentReport : System.IEquatable<Astra.Mixin.Weaver.AssignmentReport>
    public AssignmentReport(int CallOffset, int? LocalIndex)
    public int CallOffset { get; init; }
    public int? LocalIndex { get; init; }
    public string? Through { get; init; }

public sealed record Astra.Mixin.Weaver.AuditFinding : System.IEquatable<Astra.Mixin.Weaver.AuditFinding>
    public Astra.Mixin.Weaver.ConflictParticipant[] Participants { get; init; }
    public Astra.Mixin.Weaver.FindingSeverity Severity { get; init; }
    public AuditFinding(Astra.Mixin.Weaver.FindingSeverity Severity, string Code, string Message, string? Assembly = null, string? Target = null, int? Offset = null, string? Mod = null, string? Id = null, string? Handler = null, string? Before = null, string? After = null)
    public int? Offset { get; init; }
    public string Code { get; init; }
    public string Message { get; init; }
    public string? After { get; init; }
    public string? Assembly { get; init; }
    public string? Before { get; init; }
    public string? Handler { get; init; }
    public string? Id { get; init; }
    public string? Mod { get; init; }
    public string? Resolution { get; init; }
    public string? Target { get; init; }

public sealed record Astra.Mixin.Weaver.AuditReport : System.IEquatable<Astra.Mixin.Weaver.AuditReport>
    public Astra.Mixin.Weaver.AuditFinding[] Findings { get; init; }
    public Astra.Mixin.Weaver.AuditStatus Status { get; }
    public Astra.Mixin.Weaver.AuditedSite[] Sites { get; init; }
    public Astra.Mixin.Weaver.ConstructorReport[] Constructors { get; init; }
    public Astra.Mixin.Weaver.EnvironmentReport Environment { get; init; }
    public Astra.Mixin.Weaver.GroupReport[] Groups { get; init; }
    public Astra.Mixin.Weaver.InterfaceReport[] Interfaces { get; init; }
    public Astra.Mixin.Weaver.MemberReport[] Members { get; init; }
    public Astra.Mixin.Weaver.MixinTargetReport[] MixinTargets { get; init; }
    public Astra.Mixin.Weaver.PluginProfile? Profile { get; init; }
    public Astra.Mixin.Weaver.RefmapReport[] Refmaps { get; init; }
    public Astra.Mixin.Weaver.SelectionReport[] Selections { get; init; }
    public AuditReport(string Host, int HookCount, Astra.Mixin.Weaver.AuditedSite[] Sites, Astra.Mixin.Weaver.AuditFinding[] Findings)
    public bool ComparedToBaseline { get; init; }
    public int HookCount { get; init; }
    public string Host { get; init; }
    public string ToJson()

public enum Astra.Mixin.Weaver.AuditStatus : int
    Blocked = 2
    Ready = 0
    Review = 1

public sealed record Astra.Mixin.Weaver.AuditedSite : System.IEquatable<Astra.Mixin.Weaver.AuditedSite>
    public Astra.Mixin.Weaver.SiteParticipant[] Chain { get; init; }
    public AuditedSite(string Assembly, string Target, int Offset, string Instruction, bool Conflict, Astra.Mixin.Weaver.SiteParticipant[] Chain)
    public bool Conflict { get; init; }
    public int Offset { get; init; }
    public string Assembly { get; init; }
    public string Instruction { get; init; }
    public string Target { get; init; }

public sealed record Astra.Mixin.Weaver.CapturedLocal : System.IEquatable<Astra.Mixin.Weaver.CapturedLocal>
    public Astra.Mixin.Weaver.LocalName? Symbol { get; init; }
    public CapturedLocal(int Index, string Type)
    public bool Writable { get; init; }
    public int Index { get; init; }
    public int? TypeOrdinal { get; init; }
    public string Type { get; init; }

public sealed record Astra.Mixin.Weaver.ConflictParticipant : System.IEquatable<Astra.Mixin.Weaver.ConflictParticipant>
    public ConflictParticipant(string Assembly, string? Id, string Role, string Member, int? Priority = null, int? Order = null)
    public int? Order { get; init; }
    public int? Priority { get; init; }
    public string Assembly { get; init; }
    public string Member { get; init; }
    public string Role { get; init; }
    public string? Id { get; init; }

public enum Astra.Mixin.Weaver.ConstructorKind : int
    Delegating = 1
    Root = 0
    Static = 2

public sealed record Astra.Mixin.Weaver.ConstructorReport : System.IEquatable<Astra.Mixin.Weaver.ConstructorReport>
    public Astra.Mixin.Weaver.ConstructorKind Kind { get; init; }
    public Astra.Mixin.Weaver.InitializerReport[] Initializers { get; init; }
    public ConstructorReport(string TargetAssembly, string TargetType, string Method, Astra.Mixin.Weaver.ConstructorKind Kind, string? Calls, bool Synthesized, bool BeforeFieldInit, string BodySha256, Astra.Mixin.Weaver.InitializerReport[] Initializers)
    public bool BeforeFieldInit { get; init; }
    public bool Synthesized { get; init; }
    public string BodySha256 { get; init; }
    public string Method { get; init; }
    public string TargetAssembly { get; init; }
    public string TargetType { get; init; }
    public string? Calls { get; init; }

public sealed record Astra.Mixin.Weaver.DependencyImage : System.IEquatable<Astra.Mixin.Weaver.DependencyImage>
    public Astra.Mixin.Weaver.ModuleImage Image { get; init; }
    public DependencyImage(Astra.Mixin.Weaver.ModuleImage Image, string Version, string OriginalSha256, bool IsHostLibrary, bool Woven)
    public bool IsHostLibrary { get; init; }
    public bool Woven { get; init; }
    public string OriginalSha256 { get; init; }
    public string Version { get; init; }

public sealed record Astra.Mixin.Weaver.EnvironmentReport : System.IEquatable<Astra.Mixin.Weaver.EnvironmentReport>
    public Astra.Mixin.MixinSide Side { get; init; }
    public Astra.Mixin.Weaver.ExtensionReport[] ConfigPlugins { get; init; }
    public Astra.Mixin.Weaver.ExtensionReport[] ServicePoints { get; init; }
    public Astra.Mixin.Weaver.ExtensionReport[] Services { get; init; }
    public Astra.Mixin.Weaver.TargetDecision[] Decisions { get; init; }
    public EnvironmentReport(Astra.Mixin.MixinSide Side, string[] Flags, Astra.Mixin.Weaver.ExtensionReport[] Services, Astra.Mixin.Weaver.ExtensionReport[] ConfigPlugins, Astra.Mixin.Weaver.ExtensionReport[] ServicePoints, Astra.Mixin.Weaver.TargetDecision[] Decisions)
    public string[] Flags { get; init; }

public sealed record Astra.Mixin.Weaver.ExtensionReport : System.IEquatable<Astra.Mixin.Weaver.ExtensionReport>
    public ExtensionReport(string Id, string Provider, System.Guid ModuleVersionId, string Revision, string? Service)
    public System.Guid ModuleVersionId { get; init; }
    public string Id { get; init; }
    public string Provider { get; init; }
    public string Revision { get; init; }
    public string? Service { get; init; }

public enum Astra.Mixin.Weaver.FindingSeverity : int
    Error = 2
    Info = 0
    Review = 1

public sealed record Astra.Mixin.Weaver.GenericBindingReport : System.IEquatable<Astra.Mixin.Weaver.GenericBindingReport>
    public GenericBindingReport(string Definition, string[] TypeArguments, string[] MethodArguments, string Helper)
    public string Definition { get; init; }
    public string Helper { get; init; }
    public string[] MethodArguments { get; init; }
    public string[] TypeArguments { get; init; }

public sealed record Astra.Mixin.Weaver.GroupReport : System.IEquatable<Astra.Mixin.Weaver.GroupReport>
    public GroupReport(string Mod, string Id, string Name, int Min, int Max, int Matched, int Total)
    public int Matched { get; init; }
    public int Max { get; init; }
    public int Min { get; init; }
    public int Total { get; init; }
    public required string TargetAssembly { get; init; }
    public required string TargetType { get; init; }
    public string Id { get; init; }
    public string Mod { get; init; }
    public string Name { get; init; }

public enum Astra.Mixin.Weaver.HookKind : int
    ArrayRead = 12
    ArrayWrite = 13
    Constant = 19
    Custom = 16
    Field = 6
    Head = 0
    Invoke = 5
    InvokeAssign = 20
    Jump = 18
    ModifyArg = 2
    ModifyArgs = 10
    ModifyArray = 14
    ModifyConstant = 1
    ModifyExpressionValue = 8
    ModifyReceiver = 23
    ModifyVariable = 9
    Multi = 21
    NewObject = 11
    Redirect = 3
    Return = 4
    Tail = 17
    WrapMethod = 15
    WrapOperation = 7
    WrapWithCondition = 22

public sealed record Astra.Mixin.Weaver.HookReport : System.IEquatable<Astra.Mixin.Weaver.HookReport>
    public Astra.Mixin.FieldAccess? Access { get; init; }
    public Astra.Mixin.LocalAccess? LocalAccess { get; init; }
    public Astra.Mixin.Shift? Shift { get; init; }
    public Astra.Mixin.Weaver.AssignmentReport[] Assignments { get; init; }
    public Astra.Mixin.Weaver.GenericBindingReport? GenericBinding { get; init; }
    public Astra.Mixin.Weaver.HookKind Point { get; init; }
    public Astra.Mixin.Weaver.InjectionPointReport? CustomPoint { get; init; }
    public Astra.Mixin.Weaver.LocalName? LocalSymbol { get; init; }
    public Astra.Mixin.Weaver.SharedValue[]? Shares { get; init; }
    public Astra.Mixin.Weaver.SliceRange? Slice { get; init; }
    public HookReport(string Id, string Mod, string Target, Astra.Mixin.Weaver.HookKind Point, string Handler, int Priority, int Order, bool Cancellable, int Sites, int[] Offsets, int? ArgumentIndex, bool DirectResult)
    public bool ArrayContext { get; init; }
    public bool CancelOnSet { get; init; }
    public bool Cancellable { get; init; }
    public bool CaptureReceiver { get; init; }
    public bool DirectResult { get; init; }
    public bool Merged { get; init; }
    public int Order { get; init; }
    public int Priority { get; init; }
    public int Sites { get; init; }
    public int? ArgumentIndex { get; init; }
    public int? LocalIndex { get; init; }
    public int? LocalTypeOrdinal { get; init; }
    public int[] Offsets { get; init; }
    public required Astra.Mixin.At? Operation { get; init; }
    public required Astra.Mixin.Weaver.CapturedLocal[] CapturedLocals { get; init; }
    public required string[] ModifiedArguments { get; init; }
    public string Handler { get; init; }
    public string Id { get; init; }
    public string Mod { get; init; }
    public string Target { get; init; }
    public string TargetAssembly { get; init; }
    public string? ArrayType { get; init; }
    public string? CallbackId { get; init; }
    public string[] Members { get; init; }

public sealed record Astra.Mixin.Weaver.InitializerReport : System.IEquatable<Astra.Mixin.Weaver.InitializerReport>
    public InitializerReport(string Mod, string Id, int Priority, string Field, string BodySha256)
    public int Priority { get; init; }
    public string BodySha256 { get; init; }
    public string Field { get; init; }
    public string Id { get; init; }
    public string Mod { get; init; }

public sealed record Astra.Mixin.Weaver.InjectionPointReport : System.IEquatable<Astra.Mixin.Weaver.InjectionPointReport>
    public InjectionPointReport(string Id, string Provider, System.Guid ModuleVersionId, string Revision, string? Argument)
    public System.Guid ModuleVersionId { get; init; }
    public string Id { get; init; }
    public string Provider { get; init; }
    public string Revision { get; init; }
    public string? Argument { get; init; }

public sealed record Astra.Mixin.Weaver.InterfaceReport : System.IEquatable<Astra.Mixin.Weaver.InterfaceReport>
    public Astra.Mixin.Weaver.InterfaceSlot[] Slots { get; init; }
    public InterfaceReport(string Mod, string Id, string TargetAssembly, string TargetType, string ContractAssembly, string Contract, Astra.Mixin.Weaver.InterfaceSlot[] Slots)
    public string Contract { get; init; }
    public string ContractAssembly { get; init; }
    public string Id { get; init; }
    public string Mod { get; init; }
    public string TargetAssembly { get; init; }
    public string TargetType { get; init; }
    public string? Prefix { get; init; }

public sealed record Astra.Mixin.Weaver.InterfaceSlot : System.IEquatable<Astra.Mixin.Weaver.InterfaceSlot>
    public InterfaceSlot(string Method, string Implementation)
    public string Implementation { get; init; }
    public string Method { get; init; }

public static class Astra.Mixin.Weaver.LocalInspection
    public static Astra.Mixin.Weaver.MethodLocals[] Inspect(string hostPath, string type, string method, params string[] libraries)

public sealed record Astra.Mixin.Weaver.LocalName : System.IEquatable<Astra.Mixin.Weaver.LocalName>
    public LocalName(string Name, int StartOffset, int EndOffset)
    public int EndOffset { get; init; }
    public int StartOffset { get; init; }
    public string Name { get; init; }

public sealed record Astra.Mixin.Weaver.LocalSiteInfo : System.IEquatable<Astra.Mixin.Weaver.LocalSiteInfo>
    public Astra.Mixin.JumpKind? Jump { get; init; }
    public LocalSiteInfo(int Offset, string Instruction, int[] Assigned)
    public int Offset { get; init; }
    public int? LoadedLocal { get; init; }
    public int? StoredLocal { get; init; }
    public int[] Assigned { get; init; }
    public int[] Live { get; init; }
    public int[] LiveAfter { get; init; }
    public string Instruction { get; init; }
    public string? ArrayType { get; init; }
    public string? Diagnostic { get; init; }

public sealed record Astra.Mixin.Weaver.LocalSlotInfo : System.IEquatable<Astra.Mixin.Weaver.LocalSlotInfo>
    public Astra.Mixin.Weaver.LocalName[] Names { get; init; }
    public LocalSlotInfo(int Index, string Type, bool Supported, int[] Stores)
    public bool Supported { get; init; }
    public int Index { get; init; }
    public int[] Stores { get; init; }
    public string Type { get; init; }

public sealed record Astra.Mixin.Weaver.LocalStoreFingerprint : System.IEquatable<Astra.Mixin.Weaver.LocalStoreFingerprint>
    public LocalStoreFingerprint(int Index, int Offset, string Context)
    public int Index { get; init; }
    public int Offset { get; init; }
    public string Context { get; init; }

public enum Astra.Mixin.Weaver.MemberKind : int
    Handler = 4
    InterfaceMethod = 5
    Intrinsic = 11
    IntrinsicDisplace = 12
    NestedType = 9
    Overwrite = 6
    ShadowField = 0
    ShadowMethod = 1
    UniqueEvent = 8
    UniqueField = 2
    UniqueMethod = 3
    UniqueProperty = 7
    VirtualOverride = 10

public sealed record Astra.Mixin.Weaver.MemberReport : System.IEquatable<Astra.Mixin.Weaver.MemberReport>
    public Astra.Mixin.Weaver.MemberKind Kind { get; init; }
    public Astra.Mixin.Weaver.ShadowBinding? Shadow { get; init; }
    public Astra.Mixin.Weaver.UniqueBinding? Unique { get; init; }
    public MemberReport(string Mod, string Id, Astra.Mixin.Weaver.MemberKind Kind, string Source, string TargetAssembly, string TargetType, string Name, bool IsStatic, bool IsReadOnly, string? BodySha256)
    public bool HasInitializer { get; init; }
    public bool IsReadOnly { get; init; }
    public bool IsStatic { get; init; }
    public string Id { get; init; }
    public string Mod { get; init; }
    public string Name { get; init; }
    public string Source { get; init; }
    public string TargetAssembly { get; init; }
    public string TargetType { get; init; }
    public string? BodySha256 { get; init; }
    public string? TargetMethod { get; init; }

public enum Astra.Mixin.Weaver.MemberVisibility : int
    Internal = 3
    Private = 1
    PrivateProtected = 2
    Protected = 4
    ProtectedInternal = 5
    Public = 6

public sealed record Astra.Mixin.Weaver.MethodLocals : System.IEquatable<Astra.Mixin.Weaver.MethodLocals>
    public Astra.Mixin.Weaver.LocalSiteInfo[] Sites { get; init; }
    public Astra.Mixin.Weaver.LocalSlotInfo[] Locals { get; init; }
    public MethodLocals(string Assembly, string Method, Astra.Mixin.Weaver.LocalSlotInfo[] Locals, Astra.Mixin.Weaver.LocalSiteInfo[] Sites)
    public string Assembly { get; init; }
    public string Method { get; init; }

public sealed record Astra.Mixin.Weaver.MixinDecision : System.IEquatable<Astra.Mixin.Weaver.MixinDecision>
    public Astra.Mixin.Weaver.MixinStatus Status { get; init; }
    public MixinDecision(string Id, string? Feature, string? WhenPlugin, Astra.Mixin.Weaver.MixinStatus Status)
    public string Id { get; init; }
    public string? Feature { get; init; }
    public string? WhenPlugin { get; init; }

public sealed class Astra.Mixin.Weaver.MixinException : System.Exception
    public MixinException(string code, string message, System.Exception? inner = null)
    public string Code { get; }

public enum Astra.Mixin.Weaver.MixinStatus : int
    Active = 0
    Disabled = 1
    FeatureOff = 2
    PluginAbsent = 3

public sealed record Astra.Mixin.Weaver.MixinTargetReport : System.IEquatable<Astra.Mixin.Weaver.MixinTargetReport>
    public MixinTargetReport(string Mod, string Id, string MixinType, string TargetAssembly, string TargetType)
    public string Id { get; init; }
    public string MixinType { get; init; }
    public string Mod { get; init; }
    public string TargetAssembly { get; init; }
    public string TargetType { get; init; }

public static class Astra.Mixin.Weaver.MixinWeaver
    public static Astra.Mixin.Weaver.AuditReport Audit(Astra.Mixin.Weaver.WeaveRequest request, Astra.Mixin.Weaver.PlanSnapshot? baseline = null)
    public static Astra.Mixin.Weaver.WeaveResult Weave(Astra.Mixin.Weaver.WeaveRequest request)
    public static Astra.Mixin.Weaver.WeaveResult Weave(string hostPath, params string[] modPaths)

public sealed record Astra.Mixin.Weaver.ModuleImage : System.IEquatable<Astra.Mixin.Weaver.ModuleImage>
    public ModuleImage(string Name, string FilePath, System.ReadOnlyMemory<byte> Bytes)
    public System.ReadOnlyMemory<byte> Bytes { get; init; }
    public string FilePath { get; init; }
    public string Name { get; init; }
    public string Sha256 { get; }

public sealed record Astra.Mixin.Weaver.PlanDependency : System.IEquatable<Astra.Mixin.Weaver.PlanDependency>
    public PlanDependency(string Name, string Version, bool IsHostLibrary, bool Woven, string OriginalSha256, string OutputSha256)
    public bool IsHostLibrary { get; init; }
    public bool Woven { get; init; }
    public string Name { get; init; }
    public string OriginalSha256 { get; init; }
    public string OutputSha256 { get; init; }
    public string Version { get; init; }

public sealed record Astra.Mixin.Weaver.PlanMod : System.IEquatable<Astra.Mixin.Weaver.PlanMod>
    public PlanMod(string Name, string Sha256)
    public string Name { get; init; }
    public string Sha256 { get; init; }

public sealed record Astra.Mixin.Weaver.PlanSnapshot : System.IEquatable<Astra.Mixin.Weaver.PlanSnapshot>
    public Astra.Mixin.Weaver.AuditReport CompareTo(Astra.Mixin.Weaver.PlanSnapshot baseline)
    public Astra.Mixin.Weaver.ConstructorReport[] Constructors { get; init; }
    public Astra.Mixin.Weaver.EnvironmentReport Environment { get; init; }
    public Astra.Mixin.Weaver.GroupReport[] Groups { get; init; }
    public Astra.Mixin.Weaver.HookReport[] Hooks { get; init; }
    public Astra.Mixin.Weaver.InterfaceReport[] Interfaces { get; init; }
    public Astra.Mixin.Weaver.MemberReport[] Members { get; init; }
    public Astra.Mixin.Weaver.MixinTargetReport[] MixinTargets { get; init; }
    public Astra.Mixin.Weaver.PlanDependency[] Dependencies { get; init; }
    public Astra.Mixin.Weaver.PlanMod[] Mods { get; init; }
    public Astra.Mixin.Weaver.PluginProfile? Profile { get; init; }
    public Astra.Mixin.Weaver.RefmapReport[] Refmaps { get; init; }
    public Astra.Mixin.Weaver.SelectionReport[] Selections { get; init; }
    public Astra.Mixin.Weaver.TargetFingerprint[] Targets { get; init; }
    public PlanSnapshot(string Host, string OriginalSha256, string OutputSha256, Astra.Mixin.Weaver.PlanMod[] Mods, Astra.Mixin.Weaver.PlanDependency[] Dependencies, Astra.Mixin.Weaver.HookReport[] Hooks, int SchemaVersion, Astra.Mixin.Weaver.TargetFingerprint[] Targets, Astra.Mixin.Weaver.MemberReport[] Members, Astra.Mixin.Weaver.InterfaceReport[] Interfaces, Astra.Mixin.Weaver.ConstructorReport[] Constructors, Astra.Mixin.Weaver.SelectionReport[] Selections, Astra.Mixin.Weaver.GroupReport[] Groups)
    public const int CurrentSchema = 21
    public int SchemaVersion { get; init; }
    public static Astra.Mixin.Weaver.PlanSnapshot Parse(string json)
    public string Host { get; init; }
    public string OriginalSha256 { get; init; }
    public string OutputSha256 { get; init; }
    public string ToJson()

public sealed record Astra.Mixin.Weaver.PluginProfile : System.IEquatable<Astra.Mixin.Weaver.PluginProfile>
    public Astra.Mixin.Weaver.PluginReport[] Plugins { get; init; }
    public PluginProfile(string[] Features, Astra.Mixin.Weaver.PluginReport[] Plugins, string[] LoadOrder)
    public static Astra.Mixin.Weaver.PluginProfile Resolve(string profilePath)
    public static bool IsValidId(string id)
    public string ToJson()
    public string[] Features { get; init; }
    public string[] LoadOrder { get; init; }

public sealed record Astra.Mixin.Weaver.PluginReport : System.IEquatable<Astra.Mixin.Weaver.PluginReport>
    public Astra.Mixin.Weaver.MixinDecision[] Mixins { get; init; }
    public Astra.Mixin.Weaver.PluginRequirement[] Dependencies { get; init; }
    public PluginReport(string Id, string Name, string Version, string Assembly, bool Disabled, Astra.Mixin.Weaver.PluginRequirement[] Dependencies, string[] Before, string[] After, Astra.Mixin.Weaver.MixinDecision[] Mixins)
    public bool Disabled { get; init; }
    public string Assembly { get; init; }
    public string Id { get; init; }
    public string Name { get; init; }
    public string Version { get; init; }
    public string[] After { get; init; }
    public string[] Before { get; init; }

public sealed record Astra.Mixin.Weaver.PluginRequirement : System.IEquatable<Astra.Mixin.Weaver.PluginRequirement>
    public PluginRequirement(string Id, string? Min, string? MaxExclusive, bool Optional)
    public bool Optional { get; init; }
    public string Id { get; init; }
    public string? MaxExclusive { get; init; }
    public string? Min { get; init; }

public sealed record Astra.Mixin.Weaver.RefmapEntry : System.IEquatable<Astra.Mixin.Weaver.RefmapEntry>
    public RefmapEntry(string Kind, string Source, string Target)
    public string Kind { get; init; }
    public string Source { get; init; }
    public string Target { get; init; }

public sealed record Astra.Mixin.Weaver.RefmapReport : System.IEquatable<Astra.Mixin.Weaver.RefmapReport>
    public Astra.Mixin.Weaver.RefmapEntry[] Entries { get; init; }
    public RefmapReport(string Mod, string Environment, string OriginalSha256, string OutputSha256, string MappingSha256, Astra.Mixin.Weaver.RefmapEntry[] Entries)
    public string Environment { get; init; }
    public string MappingSha256 { get; init; }
    public string Mod { get; init; }
    public string OriginalSha256 { get; init; }
    public string OutputSha256 { get; init; }

public static class Astra.Mixin.Weaver.Refmaps
    public static string Extract(string modPath, string? environment = null)

public sealed record Astra.Mixin.Weaver.SelectionReport : System.IEquatable<Astra.Mixin.Weaver.SelectionReport>
    public Astra.Mixin.Weaver.InjectionPointReport? CustomPoint { get; init; }
    public Astra.Mixin.Weaver.SliceBindingReport[] Slices { get; init; }
    public SelectionReport(string Mod, string Id, string Handler, string TargetAssembly, string TargetType, string Method, string? Signature, string? Target, int Require, int Expect, int Allow, int Ordinal, int Candidates, int Selected, string? Group)
    public bool ExpectationMissed { get; }
    public int Allow { get; init; }
    public int Candidates { get; init; }
    public int Expect { get; init; }
    public int Ordinal { get; init; }
    public int Require { get; init; }
    public int Selected { get; init; }
    public string Handler { get; init; }
    public string Id { get; init; }
    public string Method { get; init; }
    public string Mod { get; init; }
    public string Selector { get; }
    public string TargetAssembly { get; init; }
    public string TargetType { get; init; }
    public string? Group { get; init; }
    public string? PointSpec { get; init; }
    public string? PrimaryHandler { get; init; }
    public string? Signature { get; init; }
    public string? SliceSha256 { get; init; }
    public string? Target { get; init; }

public sealed record Astra.Mixin.Weaver.ShadowBinding : System.IEquatable<Astra.Mixin.Weaver.ShadowBinding>
    public Astra.Mixin.Weaver.MemberVisibility Visibility { get; init; }
    public Astra.Mixin.Weaver.ShadowSearch Search { get; init; }
    public ShadowBinding(string PrimaryName, string[] Aliases, string? Prefix, Astra.Mixin.Weaver.ShadowSearch Search, string DeclaringAssembly, string DeclaringType, int Depth, Astra.Mixin.Weaver.MemberVisibility Visibility, bool IsVirtual)
    public bool IsVirtual { get; init; }
    public int Depth { get; init; }
    public string DeclaringAssembly { get; init; }
    public string DeclaringType { get; init; }
    public string PrimaryName { get; init; }
    public string? Prefix { get; init; }
    public string[] Aliases { get; init; }

public enum Astra.Mixin.Weaver.ShadowSearch : int
    Declared = 0
    Exact = 2
    Hierarchy = 1

public sealed record Astra.Mixin.Weaver.SharedValue : System.IEquatable<Astra.Mixin.Weaver.SharedValue>
    public SharedValue(string Id, string Type, string? Namespace = null)
    public string Id { get; init; }
    public string Type { get; init; }
    public string? Namespace { get; init; }

public sealed record Astra.Mixin.Weaver.SiteFingerprint : System.IEquatable<Astra.Mixin.Weaver.SiteFingerprint>
    public SiteFingerprint(int Offset, string Instruction, string Context)
    public int Offset { get; init; }
    public string Context { get; init; }
    public string Instruction { get; init; }

public sealed record Astra.Mixin.Weaver.SiteParticipant : System.IEquatable<Astra.Mixin.Weaver.SiteParticipant>
    public Astra.Mixin.At? Operation { get; init; }
    public Astra.Mixin.FieldAccess? Access { get; init; }
    public Astra.Mixin.LocalAccess? LocalAccess { get; init; }
    public Astra.Mixin.Shift? Shift { get; init; }
    public Astra.Mixin.Weaver.AssignmentReport? Assignment { get; init; }
    public Astra.Mixin.Weaver.CapturedLocal[] CapturedLocals { get; init; }
    public Astra.Mixin.Weaver.GenericBindingReport? GenericBinding { get; init; }
    public Astra.Mixin.Weaver.HookKind Point { get; init; }
    public Astra.Mixin.Weaver.InjectionPointReport? CustomPoint { get; init; }
    public Astra.Mixin.Weaver.LocalName? LocalSymbol { get; init; }
    public Astra.Mixin.Weaver.SharedValue[]? Shares { get; init; }
    public SiteParticipant(string Mod, string Id, string Handler, Astra.Mixin.Weaver.HookKind Point, Astra.Mixin.Shift? Shift, int? ArgumentIndex, int Priority, int Order, int? LocalIndex, Astra.Mixin.LocalAccess? LocalAccess, Astra.Mixin.Weaver.CapturedLocal[] CapturedLocals, string[] ModifiedArguments, bool CaptureReceiver, Astra.Mixin.At? Operation, string? ArrayType, bool ArrayContext)
    public bool ArrayContext { get; init; }
    public bool CancelOnSet { get; init; }
    public bool CaptureReceiver { get; init; }
    public int Order { get; init; }
    public int Priority { get; init; }
    public int? ArgumentIndex { get; init; }
    public int? LocalIndex { get; init; }
    public int? LocalTypeOrdinal { get; init; }
    public string Handler { get; init; }
    public string Id { get; init; }
    public string Mod { get; init; }
    public string? ArrayType { get; init; }
    public string? CallbackId { get; init; }
    public string[] ModifiedArguments { get; init; }

public sealed record Astra.Mixin.Weaver.SliceBindingReport : System.IEquatable<Astra.Mixin.Weaver.SliceBindingReport>
    public Astra.Mixin.Weaver.SliceRange? Range { get; init; }
    public SliceBindingReport(string Id, string Selector, string? From, string? To, Astra.Mixin.Weaver.SliceRange? Range, int[] CandidateOffsets)
    public int[] CandidateOffsets { get; init; }
    public override string ToString()
    public string Id { get; init; }
    public string Selector { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }

public sealed record Astra.Mixin.Weaver.SliceRange : System.IEquatable<Astra.Mixin.Weaver.SliceRange>
    public SliceRange(int StartOffset, int EndOffset)
    public int EndOffset { get; init; }
    public int StartOffset { get; init; }

public sealed record Astra.Mixin.Weaver.TargetDecision : System.IEquatable<Astra.Mixin.Weaver.TargetDecision>
    public Astra.Mixin.MixinCandidate Candidate { get; init; }
    public Astra.Mixin.MixinSide RequiredSide { get; init; }
    public Astra.Mixin.Weaver.VoteReport[] Votes { get; init; }
    public TargetDecision(Astra.Mixin.MixinCandidate Candidate, Astra.Mixin.MixinSide RequiredSide, bool Apply, Astra.Mixin.Weaver.VoteReport[] Votes)
    public bool Apply { get; init; }

public sealed record Astra.Mixin.Weaver.TargetFingerprint : System.IEquatable<Astra.Mixin.Weaver.TargetFingerprint>
    public Astra.Mixin.Weaver.LocalStoreFingerprint[] CaptureStores { get; init; }
    public Astra.Mixin.Weaver.SiteFingerprint[] Sites { get; init; }
    public TargetFingerprint(string Assembly, string Method, string BodySha256, string[] Locals, Astra.Mixin.Weaver.SiteFingerprint[] Sites, Astra.Mixin.Weaver.LocalStoreFingerprint[] CaptureStores)
    public string Assembly { get; init; }
    public string BodySha256 { get; init; }
    public string Method { get; init; }
    public string[] Locals { get; init; }

public sealed record Astra.Mixin.Weaver.UniqueBinding : System.IEquatable<Astra.Mixin.Weaver.UniqueBinding>
    public Astra.Mixin.UniqueConflict Conflict { get; init; }
    public UniqueBinding(string OriginalName, Astra.Mixin.UniqueConflict Conflict, bool HostConflict, bool MixinConflict, int Suffix)
    public bool HostConflict { get; init; }
    public bool MixinConflict { get; init; }
    public int Suffix { get; init; }
    public string OriginalName { get; init; }

public sealed record Astra.Mixin.Weaver.VoteReport : System.IEquatable<Astra.Mixin.Weaver.VoteReport>
    public VoteReport(string Plugin, bool Apply, string Reason)
    public bool Apply { get; init; }
    public string Plugin { get; init; }
    public string Reason { get; init; }

public sealed record Astra.Mixin.Weaver.WeaveRequest : System.IEquatable<Astra.Mixin.Weaver.WeaveRequest>
    public Astra.Mixin.MixinEnvironment Environment { get; init; }
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.InjectionPoint> InjectionPoints { get; init; }
    public System.Collections.Generic.IReadOnlyList<System.Func<Astra.Mixin.IMixinConfigPlugin>> ConfigPlugins { get; init; }
    public System.Collections.Generic.IReadOnlyList<System.Func<Astra.Mixin.IMixinService>> Services { get; init; }
    public System.Collections.Generic.IReadOnlyList<string> LibraryDirectories { get; init; }
    public System.Collections.Generic.IReadOnlyList<string> ModPaths { get; init; }
    public System.Collections.Generic.IReadOnlyList<string> RefmapPaths { get; init; }
    public WeaveRequest(string HostPath, System.Collections.Generic.IReadOnlyList<string> ModPaths, System.Collections.Generic.IReadOnlyList<string> LibraryDirectories)
    public bool StrictExpressions { get; init; }
    public string HostPath { get; init; }
    public string? MappingEnvironment { get; init; }
    public string? ProfilePath { get; init; }

public sealed record Astra.Mixin.Weaver.WeaveResult : System.IEquatable<Astra.Mixin.Weaver.WeaveResult>
    public Astra.Mixin.Weaver.EnvironmentReport Environment { get; init; }
    public Astra.Mixin.Weaver.ModuleImage Host { get; init; }
    public Astra.Mixin.Weaver.PlanSnapshot Snapshot()
    public Astra.Mixin.Weaver.PluginProfile? Profile { get; init; }
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.Weaver.ConstructorReport> Constructors { get; init; }
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.Weaver.DependencyImage> Dependencies { get; init; }
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.Weaver.GroupReport> Groups { get; init; }
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.Weaver.HookReport> Hooks { get; init; }
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.Weaver.InterfaceReport> Interfaces { get; init; }
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.Weaver.MemberReport> Members { get; init; }
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.Weaver.MixinTargetReport> MixinTargets { get; init; }
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.Weaver.ModuleImage> Mods { get; init; }
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.Weaver.RefmapReport> Refmaps { get; init; }
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.Weaver.SelectionReport> Selections { get; init; }
    public System.Collections.Generic.IReadOnlyList<Astra.Mixin.Weaver.TargetFingerprint> Targets { get; init; }
    public WeaveResult(Astra.Mixin.Weaver.ModuleImage Host, string OriginalSha256, System.Collections.Generic.IReadOnlyList<Astra.Mixin.Weaver.ModuleImage> Mods, System.Collections.Generic.IReadOnlyList<Astra.Mixin.Weaver.HookReport> Hooks)
    public string OriginalSha256 { get; init; }

```

## Astra.Mixin.Runtime

```text
public sealed class Astra.Mixin.Runtime.MixinRuntime : System.IDisposable
    public Astra.Mixin.MixinEnvironment Environment { get; }
    public MixinRuntime(Astra.Mixin.Weaver.WeaveResult result)
    public System.Reflection.Assembly Host { get; }
    public System.Threading.Tasks.Task<int> RunAsync(params string[] args)
    public static Astra.Mixin.Runtime.MixinRuntime Load(Astra.Mixin.Weaver.WeaveRequest request)
    public static Astra.Mixin.Runtime.MixinRuntime Load(string host, params string[] mods)
    public void Dispose()

```
