namespace Astra.Mixin;

/// <summary>Target one or more host classes under the same mixin ID. Larger priorities execute first.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class MixinAttribute(Type target) : Attribute
{
    /// <summary>Apply this declaration independently to the first type and each additional type.</summary>
    public MixinAttribute(Type target, params Type[] additionalTargets) : this(target) =>
        Targets = [target, .. additionalTargets];

    /// <summary>The first declared target type.</summary>
    public Type Target { get; } = target;
    /// <summary>All declared targets, including the first. Each must satisfy the selectors.</summary>
    public Type[] Targets { get; } = [target];
    /// <summary>Isolate ordinary private fields, helpers, properties and events without requiring an explicit Unique marker.</summary>
    public bool AutoMerge { get; init; }
    /// <summary>A side-specific mixin requires an explicit matching host side.</summary>
    public MixinSide Side { get; init; }
    /// <summary>A stable ID for ordering and diagnostics. Defaults to the assembly and mixin type names.</summary>
    public string? Id { get; init; }
    /// <summary>Higher priorities run first within an injection stage. Defaults to zero.</summary>
    public int Priority { get; init; }
}

/// <summary>Apply only when this exact class exists in the host or its managed dependencies.
/// Use the simple assembly name without .dll and the deployed type name. No assembly is loaded by name.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class OptionalMixinAttribute(string assembly, string typeName) : Attribute
{
    /// <summary>Use the same opt-in private member isolation as MixinAttribute.AutoMerge.</summary>
    public bool AutoMerge { get; init; }
    /// <summary>The simple assembly name without the .dll extension.</summary>
    public string Assembly { get; } = assembly;
    /// <summary>The deployed CLR type name. Separate an enclosing class and nested class with a plus sign.</summary>
    public string TypeName { get; } = typeName;
    /// <summary>Restrict this optional target to a client or server environment.</summary>
    public MixinSide Side { get; init; }
    /// <summary>The ID used in plans, manifests and conflict reports.</summary>
    public string? Id { get; init; }
    /// <summary>Higher priorities run first at the same stage.</summary>
    public int Priority { get; init; }
}

/// <summary>Bind to the first exact host field or method. Names and aliases are tried in declaration order.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Method, Inherited = false)]
public sealed class ShadowAttribute(string? name = null) : Attribute
{
    /// <summary>The host member to bind. Omit it to use the stub name, after removing any method prefix.</summary>
    public string? Name { get; } = name;
    /// <summary>Fallback names to try in order if the primary member does not bind.</summary>
    public string[] Aliases { get; init; } = [];
    /// <summary>Strip this prefix from the method stub name. Cannot be combined with a primary name.</summary>
    public string? Prefix { get; init; }
    /// <summary>For each name, search this host and then accessible members of its base classes.</summary>
    public bool SearchBaseTypes { get; init; }
    /// <summary>Restrict lookup to a single class in the host hierarchy, including the host itself.</summary>
    public Type? DeclaringType { get; init; }
}

/// <summary>How to handle a name collision when merging a private member.</summary>
public enum UniqueConflict
{
    /// <summary>Always use a private, deterministic per-mixin name.</summary>
    Isolate,
    /// <summary>Keep the original private name when free. Rename all competing declarations on a collision.</summary>
    Rename,
    /// <summary>Keep the original private name or reject the entire plan on a collision.</summary>
    Error
}

/// <summary>Merge private storage, a helper, property or event. Accessors and backing stores are isolated per mixin.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Event, Inherited = false)]
public sealed class UniqueAttribute : Attribute
{
    /// <summary>The collision policy. The default gives each mixin its own private name.</summary>
    public UniqueConflict Conflict { get; init; }
}

/// <summary>Expose interfaces through explicit CLR dispatch. A contract and prefix enable a soft implementation.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
public sealed class MixinInterfaceAttribute : Attribute
{
    /// <summary>Expose the interfaces implemented by the template.</summary>
    public MixinInterfaceAttribute() { }
    /// <summary>Expose a specific interface through methods supplied by the template.</summary>
    public MixinInterfaceAttribute(Type contract) => Contract = contract;
    /// <summary>An explicitly selected interface, or null to use the template interfaces.</summary>
    public Type? Contract { get; }
    /// <summary>Prefix on template implementation names, such as Report_ for Report_Total.</summary>
    public string? Prefix { get; init; }
}

/// <summary>Replace one directly declared host method with the same managed signature. Exclusive per method.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class OverwriteAttribute(string? name = null) : Attribute
{
    /// <summary>The host method to replace. Defaults to the replacement method name.</summary>
    public string? Name { get; } = name;
}

/// <summary>Override an accessible inherited virtual slot on the selected host. A shadow of that slot calls its base implementation.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class VirtualOverrideAttribute(string? name = null) : Attribute
{
    /// <summary>Inherited method name, or the template method's name by default.</summary>
    public string? Name { get; } = name;
}

/// <summary>Use the existing host method for an interface slot, or provide its implementation if absent.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class IntrinsicAttribute(string? name = null) : Attribute
{
    /// <summary>Host name. The default is the interface method name without any soft prefix.</summary>
    public string? Name { get; } = name;
    /// <summary>Install the implementation in place of the original and route its direct self or shadow calls to the saved body.</summary>
    public bool Displace { get; init; }
}

/// <summary>Where a callback runs in the original IL.</summary>
public enum At
{
    /// <summary>Run before the body. A cancellable handler may return early.</summary>
    Head,
    /// <summary>Run on normal returns, optionally selecting an exit by ordinal.</summary>
    Return,
    /// <summary>Observe a method call. Shift selects before or after the call.</summary>
    Invoke,
    /// <summary>Observe a field read or write.</summary>
    Field,
    /// <summary>Observe object creation with newobj.</summary>
    NewObject,
    /// <summary>Observe a read from a one-dimensional array.</summary>
    ArrayRead,
    /// <summary>Observe a write to a one-dimensional array.</summary>
    ArrayWrite,
    /// <summary>Select eligible instructions using a registered injection point.</summary>
    Custom,
    /// <summary>Run at the last physical return in the selected range. Earlier returns may bypass it.</summary>
    Tail,
    /// <summary>Observe a branch before control transfers to either successor.</summary>
    Jump,
    /// <summary>Observe a literal load before or after the operation.</summary>
    Constant,
    /// <summary>Observe a non-void call after its local store, or after the call when no store is required.</summary>
    InvokeAssign
}

/// <summary>CLR branch families, including their short encodings. Excludes switch and exception transfers.</summary>
public enum JumpKind
{
    /// <summary>Match every supported branch family.</summary>
    Any,
    /// <summary>Match branches that test a condition.</summary>
    Conditional,
    /// <summary>Match br and br.s.</summary>
    Unconditional,
    /// <summary>Branch on a true or nonzero value.</summary>
    True,
    /// <summary>Branch on a false or zero value.</summary>
    False,
    /// <summary>Match beq and its short form.</summary>
    Equal,
    /// <summary>Match bne.un and its short form.</summary>
    NotEqual,
    /// <summary>Match greater-than branches.</summary>
    GreaterThan,
    /// <summary>Match greater-than-or-equal branches.</summary>
    GreaterThanOrEqual,
    /// <summary>Match less-than branches.</summary>
    LessThan,
    /// <summary>Match less-than-or-equal branches.</summary>
    LessThanOrEqual
}
/// <summary>The direction of a vector element access.</summary>
public enum ArrayAccess
{
    /// <summary>Read an array element.</summary>
    Read,
    /// <summary>Write an array element.</summary>
    Write
}

/// <summary>Constructor selectors for non-cancellable Inject callbacks at At.Return.</summary>
public static class Constructors
{
    /// <summary>Select an instance constructor. Use ParameterTypes to distinguish overloads.</summary>
    public const string Instance = ".ctor";
    /// <summary>Select the type initializer, which has no parameters or instance.</summary>
    public const string Static = ".cctor";
}

/// <summary>Timing relative to the selected instruction.</summary>
public enum Shift
{
    /// <summary>Run before the operation.</summary>
    Before,
    /// <summary>Run after normal completion of the operation.</summary>
    After
}
/// <summary>The direction of a field access.</summary>
public enum FieldAccess
{
    /// <summary>Read a field value.</summary>
    Read,
    /// <summary>Assign a field value.</summary>
    Write
}
/// <summary>The direction of a local variable access.</summary>
public enum LocalAccess
{
    /// <summary>Transform the loaded value without changing the slot.</summary>
    Load,
    /// <summary>Transform the value before it is stored in the slot.</summary>
    Store
}

/// <summary>A typed ref slot for one target invocation. The ID is private to the mixin unless
/// handlers opt into the same explicit namespace. Place after LocalCapture and before a callback.</summary>
[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
public sealed class ShareAttribute(string id) : Attribute
{
    /// <summary>A key shared by participating handlers within one target invocation.</summary>
    public string Id { get; } = id;
    /// <summary>Opt into sharing across mixins by specifying the same namespace and ID. Omit to isolate this mixin.</summary>
    public string? Namespace { get; init; }
}

/// <summary>Read an original IL local, or opt into write-back with Writable and ref.
/// Place captures after ordinary arguments, before any Share or callback parameter.</summary>
[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
public sealed class LocalCaptureAttribute(int index) : Attribute
{
    /// <summary>Select a local inside its lexical scope using a matching Portable PDB.</summary>
    public LocalCaptureAttribute(string name) : this(-1) => Name = name;
    /// <summary>A case-sensitive local name from a matching Portable PDB, if selected by name.</summary>
    public string? Name { get; }
    /// <summary>Pick a definitely assigned, live local by its exact type at each selected site.</summary>
    public LocalCaptureAttribute(Type type) : this(-1) => LocalType = type;
    /// <summary>The exact CLR type used for selection by type, otherwise null.</summary>
    public Type? LocalType { get; }
    /// <summary>Zero-based among matching slots. Omit to require a single candidate.</summary>
    public int TypeOrdinal { get; init; } = -1;
    /// <summary>The original local slot, or -1 when selecting by name or type.</summary>
    public int Index { get; } = index;
    /// <summary>Set to true on Inject and pass the local by ref to update its slot. By default the handler gets a copy.</summary>
    public bool Writable { get; init; }
}

/// <summary>Common method selection, ordering and match-count rules for patch handlers.</summary>
public abstract class MethodPatchAttribute(string method) : Attribute
{
    /// <summary>The method name on the target class. Use nameof for accessible methods.</summary>
    public string Method { get; } = method;
    /// <summary>Exact target parameter types in declaration order. An empty array selects a parameterless overload.</summary>
    public Type[]? ParameterTypes { get; init; }
    /// <summary>Exact closed generic arguments of the target method, in declaration order.</summary>
    public Type[]? GenericArguments { get; init; }
    /// <summary>Lower values run first within the same stage and priority. Defaults to zero.</summary>
    public int Order { get; init; }
    /// <summary>Minimum candidate count per target. Zero permits missing methods and empty selections.</summary>
    public int Require { get; init; } = 1;
    /// <summary>Advisory count before Ordinal. -1 disables the diagnostic.</summary>
    public int Expect { get; init; } = -1;
    /// <summary>Inclusive maximum. -1 defaults to max(1, Require) for instruction patches and no cap for callbacks.</summary>
    public int Allow { get; init; } = -1;
}

/// <summary>Apply this handler to another method on the same host, with its own overload filter.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = true)]
public sealed class AlsoTargetAttribute(string method) : Attribute
{
    /// <summary>An additional method on the same target type.</summary>
    public string Method { get; } = method;
    /// <summary>The exact parameter list for this additional target only.</summary>
    public Type[]? ParameterTypes { get; init; }
    /// <summary>Exact closed generic arguments of the target method, in declaration order.</summary>
    public Type[]? GenericArguments { get; init; }
}

/// <summary>Alternative overload of a same-named Inject (Head/Return/Tail) or ModifyReturnValue.
/// The primary wins when compatible. Otherwise exactly one alternative must bind.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class SurrogateAttribute : Attribute;

/// <summary>Count active handler and target pairs within one mixin. Each pair counts once regardless of site count.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class GroupAttribute(string name) : Attribute
{
    /// <summary>The group name within this mixin and target type.</summary>
    public string Name { get; } = name;
    /// <summary>Minimum number of active bindings in this group. Defaults to one.</summary>
    public int Min { get; init; } = 1;
    /// <summary>Maximum number of active bindings. Defaults to no practical upper bound.</summary>
    public int Max { get; init; } = int.MaxValue;
}

/// <summary>Mark a void callback. Merged Head, Return and Tail handlers may use the host as their implicit receiver.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class InjectAttribute(string method, At at) : SiteAttribute(method)
{
    /// <summary>The primary location in the original method body.</summary>
    public At At { get; } = at;
    /// <summary>Match this exact string literal in the original method call before any edits.</summary>
    public string? StringArg { get; init; }
    /// <summary>Zero-based argument index, excluding the receiver. Omit to infer a single string parameter.</summary>
    public int StringArgIndex { get; init; } = -1;
    /// <summary>Zero-based match in this instruction selector's slice, before AlsoAt union. -1 selects all.</summary>
    public int AtOrdinal { get; init; } = -1;
    /// <summary>At Invoke, append a callback matching the enclosing method to allow an early return.</summary>
    public bool Cancellable { get; init; }
    /// <summary>Defaults to the enclosing method name for Head, Return, Tail and cancellable Invoke.</summary>
    public string? Id { get; init; }
    /// <summary>On cancellable, non-void Return or Tail, assigning ReturnValue also stops the remaining callbacks.</summary>
    public bool CancelOnSet { get; init; }
    /// <summary>Pass the target instance as the first input to a static handler. Requires an instance target.</summary>
    public bool CaptureInstance { get; init; }
    /// <summary>Type that declares the selected call, constructor or field.</summary>
    public Type? Owner { get; init; }
    /// <summary>Member name on Owner. Use Constructors.Instance for object creation.</summary>
    public string? Member { get; init; }
    /// <summary>Select the exact overload of the inner call, excluding its receiver.</summary>
    public Type[]? CallParameterTypes { get; init; }
    /// <summary>Exact closed generic arguments of the called method, in declaration order.</summary>
    public Type[]? CallGenericArguments { get; init; }
    /// <summary>InvokeAssign runs after the assignment or call. All other instruction observers default to Before.</summary>
    public Shift Shift { get; init; } = at == At.InvokeAssign ? Shift.After : Shift.Before;
    /// <summary>InvokeAssign only. Maximum number of instructions following the call, including the store.</summary>
    public int AssignmentWindow { get; init; } = 1;
    /// <summary>Reject a matched InvokeAssign call without a proven local store in the window.</summary>
    public bool RequireStore { get; init; }
    /// <summary>Branch family for At.Jump. The default matches all supported branches.</summary>
    public JumpKind Jump { get; init; }
    /// <summary>Match a typed IL literal. Omit to select all supported loads. Explicit null selects ldnull.</summary>
    public object? Constant { get; init; }
    /// <summary>Choose a field read or write. Defaults to a read.</summary>
    public FieldAccess Access { get; init; } = FieldAccess.Read;
}

/// <summary>Union additional instruction selectors with Inject before filtering, counting and applying Ordinal.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = true)]
public sealed class AlsoAtAttribute(At at) : Attribute
{
    /// <summary>Zero-based match within this selector only. -1 selects all.</summary>
    public int AtOrdinal { get; init; } = -1;
    /// <summary>Use this selector's own slice. The empty ID selects the default range.</summary>
    public string Slice { get; init; } = "";
    /// <summary>An additional selector combined with the primary injection point. Overlapping hits run once.</summary>
    public At At { get; } = at;
    /// <summary>Match this exact string literal in the original method call before any edits.</summary>
    public string? StringArg { get; init; }
    /// <summary>Zero-based argument index, excluding the receiver. Omit to infer a single string parameter.</summary>
    public int StringArgIndex { get; init; } = -1;
    /// <summary>Type declaring the member for this additional selector.</summary>
    public Type? Owner { get; init; }
    /// <summary>Name of the selected call or field on Owner.</summary>
    public string? Member { get; init; }
    /// <summary>The exact inner parameter types, excluding the receiver.</summary>
    public Type[]? CallParameterTypes { get; init; }
    /// <summary>Exact closed generic arguments of the called method, in declaration order.</summary>
    public Type[]? CallGenericArguments { get; init; }
    /// <summary>The branch family to match at this additional jump point.</summary>
    public JumpKind Jump { get; init; }
    /// <summary>The literal to match. Explicit null selects a null load.</summary>
    public object? Constant { get; init; }
    /// <summary>Choose a read or write when selecting a field.</summary>
    public FieldAccess Access { get; init; } = FieldAccess.Read;
}

/// <summary>Restrict an instruction patch or Return/Tail observer to a range of the original IL. Endpoints are inclusive by default.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = true)]
public sealed class SliceAttribute : Attribute
{
    /// <summary>Case-sensitive identifier local to the handler. Empty declares the default range.</summary>
    public string Id { get; init; } = "";
    /// <summary>Type declaring the member at the start of the slice.</summary>
    public Type? FromOwner { get; init; }
    /// <summary>Member name at the start boundary. Pair it with the declaring type.</summary>
    public string? From { get; init; }
    /// <summary>Branch family when the start boundary is a jump.</summary>
    public JumpKind FromJump { get; init; }
    /// <summary>Literal used to locate the start boundary.</summary>
    public object? FromConstant { get; init; }
    /// <summary>Operation that identifies the start boundary. Defaults to a call.</summary>
    public At FromKind { get; init; } = At.Invoke;
    /// <summary>Exact parameter types for the start boundary call.</summary>
    public Type[]? FromParameterTypes { get; init; }
    /// <summary>Read or write direction for a field at the start boundary.</summary>
    public FieldAccess FromAccess { get; init; } = FieldAccess.Read;
    /// <summary>Zero-based occurrence at the start boundary. Use an explicit index for repeated matches.</summary>
    public int FromOrdinal { get; init; } = -1;
    /// <summary>Place the start of the slice before or after its boundary. Defaults to before.</summary>
    public Shift FromShift { get; init; } = Shift.Before;

    /// <summary>Type declaring the member at the end of the slice.</summary>
    public Type? ToOwner { get; init; }
    /// <summary>Member name at the end boundary. Pair it with the declaring type.</summary>
    public string? To { get; init; }
    /// <summary>Branch family when the end boundary is a jump.</summary>
    public JumpKind ToJump { get; init; }
    /// <summary>Literal used to locate the end boundary.</summary>
    public object? ToConstant { get; init; }
    /// <summary>Operation that identifies the end boundary. Defaults to a call.</summary>
    public At ToKind { get; init; } = At.Invoke;
    /// <summary>Exact parameter types for the end boundary call.</summary>
    public Type[]? ToParameterTypes { get; init; }
    /// <summary>Read or write direction for a field at the end boundary.</summary>
    public FieldAccess ToAccess { get; init; } = FieldAccess.Read;
    /// <summary>Zero-based occurrence at the end boundary. Use an explicit index for repeated matches.</summary>
    public int ToOrdinal { get; init; } = -1;
    /// <summary>Place the end of the slice before or after its boundary. Defaults to after.</summary>
    public Shift ToShift { get; init; } = Shift.After;
}

/// <summary>Transform each normal return. Take the current value, optionally followed by all target
/// arguments as they were after Head. No callback object is created.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ModifyReturnValueAttribute(string method) : MethodPatchAttribute(method);

/// <summary>Check the candidate count before applying the optional zero-based ordinal.</summary>
public abstract class SiteAttribute(string method) : MethodPatchAttribute(method)
{
    /// <summary>Choose a declared slice. Empty uses the default slice or the entire method.</summary>
    public string Slice { get; init; } = "";
    /// <summary>Zero-based position among the combined candidates. The default of -1 selects all matches.</summary>
    public int Ordinal { get; init; } = -1;
    /// <summary>Request a registered injection point, resolved during planning and before count checks.</summary>
    public string? Point { get; init; }
    /// <summary>Optional public configuration for the point. Included in plans and audits.</summary>
    public string? PointArgument { get; init; }
}

/// <summary>Transform a literal load with a handler that takes and returns its exact type.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ModifyConstantAttribute : SiteAttribute
{
    /// <summary>Match an Int32 literal, including its compact IL encodings.</summary>
    public ModifyConstantAttribute(string method, int value) : base(method) => Value = value;
    /// <summary>Match an Int64 literal loaded with ldc.i8.</summary>
    public ModifyConstantAttribute(string method, long value) : base(method) => Value = value;
    /// <summary>Match a Single literal by its exact floating-point bits.</summary>
    public ModifyConstantAttribute(string method, float value) : base(method) => Value = value;
    /// <summary>Match a Double literal by its exact floating-point bits.</summary>
    public ModifyConstantAttribute(string method, double value) : base(method) => Value = value;
    /// <summary>Match a string literal using ordinal comparison.</summary>
    public ModifyConstantAttribute(string method, string value) : base(method) => Value = value;
    /// <summary>The original literal to select before any transformations.</summary>
    public object Value { get; }
}

/// <summary>Select an operation by the containing method, declaring type and member name.</summary>
public abstract class CallSiteAttribute(string method, Type owner, string callee) : SiteAttribute(method)
{
    /// <summary>The declaring type of the selected operation.</summary>
    public Type Owner { get; } = owner;
    /// <summary>The member on Owner. Use Constructors.Instance to select object creation where supported.</summary>
    public string Callee { get; } = callee;
    /// <summary>Match this exact string literal in the original method call before any edits.</summary>
    public string? StringArg { get; init; }
    /// <summary>Zero-based argument index, excluding the receiver. Omit to infer a single string parameter.</summary>
    public int StringArgIndex { get; init; } = -1;
    /// <summary>Exact parameter types of the inner call, without its receiver.</summary>
    public Type[]? CallParameterTypes { get; init; }
    /// <summary>Exact closed generic arguments of the called method, in declaration order.</summary>
    public Type[]? CallGenericArguments { get; init; }
}

/// <summary>Replace one evaluated argument. Index zero is the first explicit argument of the inner call.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ModifyArgAttribute(string method, Type owner, string callee, int index)
    : CallSiteAttribute(method, owner, callee)
{
    /// <summary>Infer the index if exactly one parameter matches the handler's return type.</summary>
    public ModifyArgAttribute(string method, Type owner, string callee) : this(method, owner, callee, -1) { }
    /// <summary>The zero-based argument position, or -1 to infer a unique match from the return type.</summary>
    public int Index { get; } = index;
    /// <summary>Include the instance receiver before the argument values in the handler signature.</summary>
    public bool CaptureReceiver { get; init; }
}

/// <summary>Modify the evaluated arguments of one call through typed ref parameters in declaration order.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ModifyArgsAttribute(string method, Type owner, string callee)
    : CallSiteAttribute(method, owner, callee)
{
    /// <summary>Include the instance receiver by value before the ref arguments.</summary>
    public bool CaptureReceiver { get; init; }
}

/// <summary>Replace one operation. A second redirect at the same instruction causes AM134.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class RedirectAttribute(string method, Type owner, string callee)
    : CallSiteAttribute(method, owner, callee)
{
    /// <summary>Replace a field read or write. Instance operations take the owner first.</summary>
    public RedirectAttribute(string method, Type owner, string field, FieldAccess access)
        : this(method, owner, field) => FieldAccess = access;
    /// <summary>Replace a vector operation after checking null and bounds.</summary>
    public RedirectAttribute(string method, Type arrayType, ArrayAccess access)
        : this(method, arrayType, "") => ArrayAccess = access;
    /// <summary>Field direction when redirecting a field access, otherwise null.</summary>
    public FieldAccess? FieldAccess { get; }
    /// <summary>Element access direction when redirecting a vector operation, otherwise null.</summary>
    public ArrayAccess? ArrayAccess { get; }
}

/// <summary>Allow a void call or a field write only if every condition returns true.
/// Take the instance receiver (if any) followed by the operation inputs, by value.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class WrapWithConditionAttribute(string method, Type owner, string callee)
    : CallSiteAttribute(method, owner, callee)
{
    /// <summary>Guard a field assignment. Only FieldAccess.Write is supported.</summary>
    public WrapWithConditionAttribute(string method, Type owner, string field, FieldAccess access)
        : this(method, owner, field) => FieldAccess = access;
    /// <summary>The field write selector, or null when guarding a void call.</summary>
    public FieldAccess? FieldAccess { get; }
}

/// <summary>Transform the reference receiver of an instance call or field access.
/// Optionally receive all operation inputs after the current receiver.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ModifyReceiverAttribute(string method, Type owner, string callee)
    : CallSiteAttribute(method, owner, callee)
{
    /// <summary>Transform the instance used for a field read or write.</summary>
    public ModifyReceiverAttribute(string method, Type owner, string field, FieldAccess access)
        : this(method, owner, field) => FieldAccess = access;
    /// <summary>The selected field access direction, or null for an instance call.</summary>
    public FieldAccess? FieldAccess { get; }
}

/// <summary>Wrap the entire method. Instance targets take an explicit receiver before the arguments.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class WrapMethodAttribute(string method) : MethodPatchAttribute(method);

/// <summary>Transform a vector element after a read or before a write. Supply the vector type, e.g. typeof(int[]).</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ModifyArrayAttribute(string method, Type arrayType, ArrayAccess access) : SiteAttribute(method)
{
    /// <summary>The exact vector type, such as typeof(int[]).</summary>
    public Type ArrayType { get; } = arrayType;
    /// <summary>Transform a value after an element read or before an element write.</summary>
    public ArrayAccess Access { get; } = access;
}

/// <summary>Wrap one operation. The final Func or Action takes all operands and proceeds to the next wrapper or original instruction.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class WrapOperationAttribute(string method, Type owner, string callee)
    : CallSiteAttribute(method, owner, callee)
{
    /// <summary>Choose the operation with Expression, including an inner capture.</summary>
    public WrapOperationAttribute(string method) : this(method, typeof(void), "") { }
    /// <summary>Wrap a field read or write.</summary>
    public WrapOperationAttribute(string method, Type owner, string field, FieldAccess access)
        : this(method, owner, field) => FieldAccess = access;
    /// <summary>Wrap a vector read or write with a checked index.</summary>
    public WrapOperationAttribute(string method, Type arrayType, ArrayAccess access)
        : this(method, arrayType, "") => ArrayAccess = access;
    /// <summary>Access mode for a field selector.</summary>
    public FieldAccess? FieldAccess { get; }
    /// <summary>Access mode for a vector selector.</summary>
    public ArrayAccess? ArrayAccess { get; }
}

/// <summary>Name a slot, type or exact member in the handler's expression.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class DefinitionAttribute(string id) : Attribute
{
    /// <summary>Unique identifier in this expression.</summary>
    public string Id { get; } = id;
    /// <summary>Zero-based input excluding the receiver.</summary>
    public int Argument { get; init; } = -1;
    /// <summary>Zero-based IL local slot.</summary>
    public int Local { get; init; } = -1;
    /// <summary>Type alias, exact member owner or optional slot type constraint.</summary>
    public Type? Type { get; init; }
    /// <summary>Field name on Type. Use the alias after the receiver.</summary>
    public string? Field { get; init; }
    /// <summary>Method name on Type.</summary>
    public string? Method { get; init; }
    /// <summary>Optional exact parameter types, excluding the receiver.</summary>
    public Type[]? ParameterTypes { get; init; }
}

/// <summary>Match an original operation. Use @(...) to change an inner result and ? to match one operand.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ExpressionAttribute(string pattern) : Attribute
{
    /// <summary>Arithmetic, comparison, field or call pattern. Names refer to the deployed method, not the handler.</summary>
    public string Pattern { get; } = pattern;
}

/// <summary>Transform an expression, call result or field read before the enclosing expression consumes it.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ModifyExpressionValueAttribute(string method, Type owner, string member)
    : CallSiteAttribute(method, owner, member)
{
    /// <summary>Select the method and supply the expression separately with Expression. Take the current value and optionally all enclosing arguments by value. Owner and Callee are unused.</summary>
    public ModifyExpressionValueAttribute(string method) : this(method, typeof(void), "") { }

    /// <summary>Choose a call, object creation or field read. Defaults to a call.</summary>
    public At Kind { get; init; } = At.Invoke;
}

/// <summary>Transform a value loaded from or stored into an original IL local slot.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ModifyVariableAttribute(string method, int index, LocalAccess access) : SiteAttribute(method)
{
    /// <summary>Select a local by its source name using a matching Portable PDB.</summary>
    public ModifyVariableAttribute(string method, string name, LocalAccess access)
        : this(method, -1, access) => Name = name;
    /// <summary>The source local name when selecting by Portable PDB scope.</summary>
    public string? Name { get; }
    /// <summary>Select a local by its exact type and, if necessary, its rank among locals of that type.</summary>
    public ModifyVariableAttribute(string method, Type type, LocalAccess access)
        : this(method, -1, access) => LocalType = type;
    /// <summary>The CLR type selector, or null when using a slot number or name.</summary>
    public Type? LocalType { get; }
    /// <summary>Slot rank within the selected type and access in the slice. Ordinal selects a site afterwards.</summary>
    public int TypeOrdinal { get; init; } = -1;
    /// <summary>The zero-based local slot, or -1 for a type or name selector.</summary>
    public int Index { get; } = index;
    /// <summary>Select loads from the local or stores to it.</summary>
    public LocalAccess Access { get; } = access;
}

/// <summary>Explicit opt-in to copying ordinary source members within the current compilation.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class GenerateMixinAttribute : Attribute;

/// <summary>Copy source members into a partial class during this compilation. Sources opt in with GenerateMixin.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
public sealed class AddMixinAttribute(params Type[] sources) : Attribute
{
    /// <summary>The source types that contribute members to this partial class.</summary>
    public Type[] Sources { get; } = sources;
}

/// <summary>Marks an in-memory or exported host to prevent accidental double weaving.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class WovenAttribute : Attribute;

/// <summary>Generate a typed field getter or a void setter. A declaring type selects a static field.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class AccessorAttribute(string field) : Attribute
{
    /// <summary>Infer an instance field from a Get, Set or boolean Is method.</summary>
    public AccessorAttribute() : this("") { }
    /// <summary>Infer a static field on the given class.</summary>
    public AccessorAttribute(Type declaringType) : this(declaringType, "") { }
    /// <summary>Bind a named static field on an explicit declaring class.</summary>
    public AccessorAttribute(Type declaringType, string field) : this(field) => DeclaringType = declaringType;
    /// <summary>The static field owner, or null if the first parameter supplies an instance.</summary>
    public Type? DeclaringType { get; }
    /// <summary>The exact field name, or an empty string for name inference.</summary>
    public string Field { get; } = field;
}

/// <summary>Generate a typed method call. A declaring type selects a static method.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class InvokerAttribute(string method) : Attribute
{
    /// <summary>Infer an instance method from an Invoke or Call prefix.</summary>
    public InvokerAttribute() : this("") { }
    /// <summary>Infer a static method on the given class. Use Constructors.Instance explicitly for a factory.</summary>
    public InvokerAttribute(Type declaringType) : this(declaringType, "") { }
    /// <summary>Bind a named static method or an explicitly selected instance constructor.</summary>
    public InvokerAttribute(Type declaringType, string method) : this(method) => DeclaringType = declaringType;
    /// <summary>An explicit owner for a static method or factory. Ordinary instance methods infer it from the receiver.</summary>
    public Type? DeclaringType { get; }
    /// <summary>The target name, Constructors.Instance for a factory, or an empty string for name inference.</summary>
    public string Method { get; } = method;
}
