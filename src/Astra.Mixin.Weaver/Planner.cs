using Mono.Cecil;
using Mono.Cecil.Cil;
using Astra.Mixin.Patterns;

namespace Astra.Mixin.Weaver;

// Shared only within one plan, before the emitter changes instructions or offsets.
internal sealed class TargetInfo(MethodDefinition method, GenericProjection? projection, PortableSymbols symbols)
{
    public MethodDefinition Method { get; } = method;
    public string Name { get; } = projection?.Name ?? method.FullName;
    public GenericProjection? Projection { get; } = projection;
    public TypeReference Receiver => Projection?.Owner.Receiver ?? Method.DeclaringType;
    public Instruction[] Returns => field ??= Method.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray();
    public Planner.StackSources Stack => field ??= new(Method);
    public Planner.ExpressionSites Expressions => field ??= new(this);
    public Planner.LocalFlow Flow => field ??= new(Method.Body);
    public NamedSlot[]? Names => symbols.Names(Projection?.Original ?? Method);
}

internal sealed record Hook(string Id, TargetInfo Info, MethodDefinition Handler,
    HookKind Point, int Priority, int Order, bool Cancellable, bool Instance, bool Arguments,
    Instruction[] Sites, int? ArgumentIndex = null)
{
    public MethodDefinition Target => Info.Method;
    public int Candidates { get; init; } = Sites.Length;
    public Planner.MemberPlan? Merge { get; init; }
    public MethodReference Callee => Merge?.Callee(Handler) ?? Target.Module.ImportReference(Handler);
    public string HandlerName { get; } = Handler.FullName;
    public Shift? Shift { get; init; }
    public FieldAccess? Access { get; init; }
    public SliceRange? Slice { get; init; }
    public SliceBindingReport[] Slices { get; init; } = [];
    public bool CaptureReceiver { get; init; }
    public int? LocalIndex { get; init; }
    public int? LocalTypeOrdinal { get; init; }
    public LocalName? LocalSymbol { get; init; }
    public LocalAccess? LocalAccess { get; init; }
    public BoundCapture[] Captures { get; init; } = [];
    public SharedSlot[] Shares { get; init; } = [];
    public At? Operation { get; init; }
    public ArrayType? Array { get; init; }
    public bool ArrayContext { get; init; }
    public InjectionPointReport? CustomPoint { get; init; }
    public Instruction[] Calls { get; init; } = [];
    public HashSet<Instruction>? InvertedBranches { get; init; }
    public string? Expression { get; init; }
    public bool UsesCallbackRef { get; init; }
    public string? CallbackId { get; init; }
    public bool CancelOnSet { get; init; }
    public bool DirectResult => Point == HookKind.Return && Handler.ReturnType.MetadataType != MetadataType.Void;
    public HookReport Report() => new(Id, Handler.Module.Assembly.Name.Name, Info.Name, Point,
        HandlerName, Priority, Order, Cancellable, Sites.Length, Sites.Select(i => i.Offset).ToArray(), ArgumentIndex, DirectResult)
    {
        TargetAssembly = Target.Module.Assembly.Name.Name,
        GenericBinding = Info.Projection?.Report,
        CallbackId = CallbackId,
        CancelOnSet = CancelOnSet,
        Merged = Merge != null,
        CustomPoint = CustomPoint,
        Shift = Shift,
        Access = Access,
        Slice = Slice,
        CaptureReceiver = CaptureReceiver,
        LocalIndex = LocalIndex,
        LocalTypeOrdinal = LocalTypeOrdinal,
        LocalSymbol = LocalSymbol,
        LocalAccess = LocalAccess,
        Operation = Operation,
        ArrayType = Array == null ? null : TargetFingerprint.TypeName(Array),
        ArrayContext = ArrayContext,
        CapturedLocals = Captures.Select(v => new CapturedLocal(v.Local.Index, TargetFingerprint.TypeName(v.Local.VariableType))
        { TypeOrdinal = v.TypeOrdinal, Writable = v.Writable, Symbol = v.Symbol }).ToArray(),
        Shares = Shares.Length == 0 ? null : Shares.Select(s => new SharedValue(s.Id, TargetFingerprint.TypeName(s.Type), s.Namespace)).ToArray(),
        ModifiedArguments = Point == HookKind.ModifyArgs
            ? GenericTypes.EffectiveCall((MethodReference)Sites[0].Operand).Parameters.Select(p => TargetFingerprint.TypeName(p.ParameterType)).ToArray() : [],
        Assignments = Calls.Select((c, n) => Planner.DescribeAssignment(c, Sites[n])).ToArray(),
        Members = Point == HookKind.InvokeAssign ? Calls.Select(c => GenericTypes.Describe((MethodReference)c.Operand)).ToArray() :
            Operation is At.Invoke or At.Field or At.NewObject or At.Custom
            ? Sites.Select(s => GenericTypes.Describe((MemberReference)s.Operand)).ToArray() : []
    };
}

internal static partial class Planner
{
    internal static bool IsPatch(CustomAttribute a) => Is<InjectAttribute>(a) || Is<ModifyReturnValueAttribute>(a) ||
        Is<ModifyConstantAttribute>(a) || Is<ModifyArgAttribute>(a) || Is<ModifyArgsAttribute>(a) || Is<RedirectAttribute>(a) ||
        Is<WrapMethodAttribute>(a) || Is<ModifyArrayAttribute>(a) ||
        Is<WrapOperationAttribute>(a) || Is<ModifyExpressionValueAttribute>(a) || Is<ModifyVariableAttribute>(a) ||
        Is<WrapWithConditionAttribute>(a) || Is<ModifyReceiverAttribute>(a);

    internal static bool Is<T>(CustomAttribute attr) =>
        attr.AttributeType.FullName == typeof(T).FullName && attr.AttributeType.Scope.Name == "Astra.Mixin";

    internal static bool IsMixin(CustomAttribute attr) => Is<MixinAttribute>(attr) || Is<OptionalMixinAttribute>(attr);

    private static CustomAttributeNamedArgument? Property(CustomAttribute attr, string name)
    {
        foreach (var property in attr.Properties)
            if (property.Name == name) return property;
        return null;
    }

    private static T? Option<T>(CustomAttribute attr, string name) =>
        Property(attr, name)?.Argument.Value is T value ? value : default;

    private static string Scope(TypeReference type) => type.Scope is ModuleDefinition mod
        ? mod.Assembly.Name.Name : type.Scope.Name;

    internal static bool Matches(TypeReference a, TypeReference b)
    {
        if (a.FullName != b.FullName) return false;
        if (Scope(a) != Scope(b))
        {
            // A netstandard library and a .NET consumer can reference the same CLR type
            // through different facades. Follow only platform forwarders through Cecil.
            if (!AssemblyGraph.IsFramework(Scope(a)) || !AssemblyGraph.IsFramework(Scope(b)) ||
                a.Resolve() is not { } left || b.Resolve() is not { } right ||
                left.FullName != right.FullName ||
                left.Module.Assembly.Name.FullName != right.Module.Assembly.Name.FullName) return false;
        }
        if (a is GenericInstanceType x && b is GenericInstanceType y)
            return x.GenericArguments.Zip(y.GenericArguments).All(p => Matches(p.First, p.Second));
        if (a is TypeSpecification sa && b is TypeSpecification sb)
            return Matches(sa.ElementType, sb.ElementType);
        return true;
    }

    internal static int Stage(HookKind point, Shift? shift, At? operation) => point switch
    {
        HookKind.WrapMethod => -1,
        HookKind.Head => 0,
        HookKind.ModifyVariable => 1,
        HookKind.ModifyConstant => 4,
        HookKind.Invoke or HookKind.Field or HookKind.NewObject or HookKind.ArrayRead or HookKind.ArrayWrite or HookKind.Custom or
            HookKind.Jump or HookKind.Constant or HookKind.InvokeAssign or HookKind.Multi
            => shift == Shift.Before ? 2 : 9,
        HookKind.ModifyReceiver => 3,
        HookKind.ModifyArray => operation == At.ArrayWrite ? 4 : 8,
        HookKind.ModifyArg or HookKind.ModifyArgs => 4,
        HookKind.WrapWithCondition => 5,
        HookKind.WrapOperation => 6,
        HookKind.Redirect => 7,
        HookKind.ModifyExpressionValue => operation == At.ArrayWrite ? 4 : 8,
        _ => 10
    };

    internal static string MixinId(TypeDefinition type, CustomAttribute marker) =>
        Option<string>(marker, "Id") ?? $"{Scope(type)}/{type.FullName}";

    public static Hook[] Build(AssemblyGraph graph, IEnumerable<AssemblyDefinition> mods, AuditCollector? audit,
        List<MemberPlan> merges, LifecyclePlan lifecycle, SelectionPlan selections, ResolvedProfile? profile, ConflictSources sources)
    {
        var hooks = new List<Hook>();
        var targets = new Dictionary<MethodDefinition, TargetInfo>();
        var ids = new Dictionary<string, ConflictParticipant>(StringComparer.Ordinal);
        var duplicates = new Dictionary<string, List<ConflictParticipant>>(StringComparer.Ordinal);
        var reserved = new HashSet<(TypeDefinition, string)>();
        foreach (var mod in mods)
        {
            bool found = false;
            foreach (var type in mod.MainModule.GetTypes())
            {
                var markers = type.CustomAttributes.Where(IsMixin).ToArray();
                if (markers.Length > 1)
                    throw new MixinException("AM310", $"{type.FullName}: use either Mixin or OptionalMixin, exactly once.");
                var mixin = markers.FirstOrDefault();
                if (mixin != null && profile != null && !profile.Includes(mod.Name.Name, MixinId(type, mixin)))
                    continue;
                var handlers = type.Methods.Where(m => m.CustomAttributes.Any(a => IsPatch(a) || ExpressionMarker(a) || Is<SliceAttribute>(a) ||
                    Is<GroupAttribute>(a) || Is<AlsoTargetAttribute>(a) || Is<AlsoAtAttribute>(a) || Is<SurrogateAttribute>(a)) ||
                    m.Parameters.Any(p => p.CustomAttributes.Any(a => Is<LocalCaptureAttribute>(a) || Is<ShareAttribute>(a)))).ToArray();
                bool merge = HasMemberDeclarations(type);
                if (mixin == null && handlers.Length == 0 && !merge) continue;
                found = true;
                string owner = $"{mod.Name.Name}/{type.FullName}";
                string id = mixin == null ? owner : MixinId(type, mixin);
                try
                {
                    var surrogates = CollectSurrogates(ref handlers);
                    if (mixin == null || !type.IsPublic || type.HasGenericParameters || handlers.Length == 0 && !merge)
                        throw new MixinException("AM110", $"{owner}: use a public top-level non-generic [Mixin] class with a handler or a member to merge.");

                    if (string.IsNullOrWhiteSpace(id))
                        throw new MixinException("AM111", $"{owner}: empty mixin ID.");
                    var entry = new ConflictParticipant(mod.Name.Name, id, "Mixin", type.FullName,
                        Option<int>(mixin, "Priority"));
                    if (!ids.TryAdd(id, entry))
                    {
                        if (audit == null)
                            throw new MixinException("AM111", $"Duplicate mixin ID '{id}' from " +
                                $"{ids[id].Assembly}/{ids[id].Member} and {owner}.");
                        if (!duplicates.TryGetValue(id, out var claims))
                            duplicates[id] = claims = [ids[id]];
                        claims.Add(entry);
                        continue;
                    }

                    var priority = Option<int>(mixin, "Priority");
                    foreach (var application in ResolveTargets(graph, mixin, owner, id, type, selections.Session))
                    {
                        var target = application.Definition;
                        selections.MixinTargets.Add(new(mod.Name.Name, id, type.FullName, Scope(target), application.Name));
                        try
                        {
                            var members = merge ? new MemberPlan(id, priority, type, application, reserved, graph) : null;
                            if (handlers.Length == 0 && members != null && members.Interfaces.Count == 0 &&
                                !members.Reports.Any(r => r.Unique != null || r.Kind is MemberKind.Overwrite or MemberKind.VirtualOverride))
                                throw new MixinException("AM110", $"{owner}: a Shadow alone does not modify the target.");
                            int first = hooks.Count;
                            foreach (var handler in handlers)
                            {
                                try { hooks.AddRange(Plan(id, application, handler, priority, targets, members, lifecycle, selections,
                                    surrogates?.GetValueOrDefault(handler))); }
                                catch (MixinException e) when (audit != null)
                                {
                                    audit.Error(e, mod.Name.Name, id, handler.FullName, Scope(target), application.Name);
                                }
                            }
                            if (members != null && (handlers.Length == 0 || hooks.Count > first || members.Overwrites.Any() ||
                                members.Overrides.Any() || members.Interfaces.Count != 0))
                            {
                                members.RemoveInactiveHandlers(hooks.Skip(first).Select(h => h.Handler).ToHashSet());
                                merges.Add(members);
                            }
                        }
                        catch (MixinException e) when (audit != null)
                        {
                            audit.Error(e, mod.Name.Name, id, assembly: Scope(target), target: application.Name);
                        }
                    }
                }
                catch (MixinException e) when (audit != null && e.Code != "AM323") { audit.Error(e, mod.Name.Name, id); }
            }
            if (!found)
            {
                var error = new MixinException("AM114", $"No [Mixin] handlers in '{mod.Name.Name}'. Only supply plugin DLLs.");
                if (audit == null) throw error;
                audit.Error(error, mod.Name.Name);
            }
        }

        foreach (var (id, claims) in duplicates)
        {
            var names = string.Join(", ", claims.Select(c => $"{c.Assembly}/{c.Member}"));
            audit!.Conflict(new MixinException("AM111", $"Duplicate mixin ID '{id}' from {names}."),
                claims.ToArray(), "Assign a distinct Mixin.Id to each class or remove duplicate copies.", id: id);
        }
        selections.Finish(audit);
        CheckShares(hooks, audit, sources);
        CheckWrapperOverlaps(hooks, audit);
        ResolveUniqueNames(merges, audit);
        CheckOwnership(merges, hooks, audit, sources);
        try { CheckReferences(graph, hooks, merges); }
        catch (MixinException e) when (audit != null) { audit.Error(e); }
        foreach (var group in hooks.Where(h => h.Point == HookKind.Redirect)
                     .SelectMany(h => h.Sites.Select(site => (site, h))).GroupBy(pair => pair.site))
        {
            if (group.Count() > 1)
            {
                string advice = group.First().h.Operation switch
                {
                    At.ArrayRead or At.ArrayWrite => "Keep one Redirect and compose value changes with ModifyArray.",
                    At.Field when group.First().h.Access == FieldAccess.Read => "Keep one Redirect and compose read results with ModifyExpressionValue.",
                    At.Field => "Keep one Redirect for the field write. Use Inject to observe it.",
                    _ => "Keep one Redirect and use WrapOperation for composable handlers."
                };
                var conflict = new MixinException("AM134", $"Conflicting redirections in {group.First().h.Target.FullName} " +
                    $"at IL_{group.Key.Offset:X4} ({group.Key.Operand}): " +
                    string.Join(", ", group.Select(p => $"{p.h.Id}/{p.h.Handler.Name} [{p.h.Handler.Module.Assembly.Name.Name}.dll]")) +
                    ". " + advice + sources.Describe(group.Select(p => (p.h.Id, p.h.Handler))));
                if (audit == null) throw conflict;
                var first = group.First().h;
                audit.Conflict(conflict, group.Select(p => ConflictParticipant.FromHook(p.h)).ToArray(),
                    advice,
                    Scope(first.Target.DeclaringType), first.Info.Name, group.Key.Offset);
            }
        }
        return hooks.OrderBy(h => HookOrder.From(h, profile)).ToArray();
    }

    internal static bool ValidCallbackId(string? id) => !string.IsNullOrWhiteSpace(id) && !id.Any(char.IsControl);

    private static List<Hook> Plan(string id, TargetClass application, MethodDefinition handler, int priority,
        Dictionary<MethodDefinition, TargetInfo> targets, MemberPlan? merge, LifecyclePlan lifecycle, SelectionPlan selections,
        MethodDefinition[]? surrogates)
    {
        var type = application.Definition;
        if (handler.CallingConvention != MethodCallingConvention.Default ||
            handler.CustomAttributes.Any(a => a.AttributeType.FullName ==
                "System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute"))
            throw new MixinException("AM116", $"{id}/{handler.FullName}: expected an ordinary managed call with a fixed signature.");
        var patches = handler.CustomAttributes.Where(IsPatch).ToArray();
        if (patches.Length == 0 && handler.CustomAttributes.Any(ExpressionMarker))
            throw new MixinException("AM340", $"{id}/{handler.FullName}: Expression requires ModifyExpressionValue(method) or WrapOperation(method).");
        if (patches.Length != 1)
            throw new MixinException("AM115", $"{id}/{handler.FullName}: use exactly one patch attribute per handler.");
        var inject = patches[0];
        bool direct = Is<ModifyReturnValueAttribute>(inject);
        var point = Is<WrapMethodAttribute>(inject) ? At.Head : direct ? At.Return : Is<InjectAttribute>(inject) ? (At)(int)inject.ConstructorArguments[1].Value : (At?)null;
        bool instance = Option<bool>(inject, "CaptureInstance");
        string? group = selections.Register(id, handler, application);
        var bound = new HashSet<MethodDefinition>();
        var requested = new HashSet<(string, string?)>();
        var hooks = new List<Hook>();
        var rows = new List<SelectionReport>();

        foreach (var selector in handler.CustomAttributes.Where(Is<AlsoTargetAttribute>).Prepend(inject))
        {
            var name = selections.Graph.Selector(type, selector).ConstructorArguments[0].Value as string;
            MixinException Fail(string code, string why) => new(code,
                $"{id} / {handler.FullName} -> {application.Name}::{name} ({point?.ToString() ?? inject.AttributeType.Name}): {why}");
            if (Is<InjectAttribute>(inject))
            {
                bool invoke = point == At.Invoke && Option<bool>(inject, "Cancellable");
                if (Has(inject, "Id") && !ValidCallbackId(Option<string>(inject, "Id")) ||
                    (Has(inject, "Id") && !invoke || Has(inject, "CancelOnSet")) && point is not (At.Head or At.Return or At.Tail))
                    throw Fail("AM311", "Use a non-blank Id on Head, Return, Tail or cancellable Invoke. CancelOnSet is not a site option.");
                if (Option<bool>(inject, "CancelOnSet") &&
                    (point is not (At.Return or At.Tail) || !Option<bool>(inject, "Cancellable") ||
                     !CallbackType(handler.Parameters.LastOrDefault()?.ParameterType, out _, out var value) || value == null))
                    throw Fail("AM311", "CancelOnSet requires a cancellable Return or Tail with a typed result.");
            }
            var expression = ReadExpression(handler, inject, Fail);
            var policy = MatchPolicy.Read(inject, point, Fail);
            var custom = selections.Points.Bind(inject, point, Fail);
            var signature = ReadTypes(selector, "ParameterTypes", Fail);
            string? description = DescribeSignature(signature);
            var methodArgs = GenericArguments(selector, "GenericArguments", Fail)
                .Select(t => GenericTypes.Import(type.Module, t)).ToArray();
            string display = name + GenericSuffix(methodArgs);
            if (string.IsNullOrWhiteSpace(name) || !requested.Add((display, description)))
                throw Fail("AM199", "Use distinct, non-empty method selectors.");
            bool constructor = name is Constructors.Instance or Constructors.Static;
            bool specialize = application.Closed != null || methodArgs.Length != 0;
            if (specialize && (constructor || Is<WrapMethodAttribute>(inject) || Is<WrapOperationAttribute>(inject)))
                throw Fail("AM333", "Closed bindings do not support constructors or wrappers.");
            var primary = HandlerInputs.Read(handler, inject, point, constructor, Fail);
            var alternatives = surrogates == null ? null : PrepareSurrogates(handler, surrogates, inject, point,
                application.Receiver, merge != null, constructor, primary.Extras, Fail);
            if (Is<ModifyArgsAttribute>(inject)) CheckBatchSignature(handler, inject, primary.Captures.Length, Fail);
            if (constructor && (!Is<InjectAttribute>(inject) || point != At.Return || Option<bool>(inject, "Cancellable")))
                throw Fail("AM190", "Constructors support only non-cancellable Inject at At.Return.");
            if (point is At.Head or At.Return or At.Tail)
            {
                if ((point == At.Head || direct || constructor) && handler.CustomAttributes.Any(Is<SliceAttribute>))
                    throw Fail("AM137", "Slice requires an instruction-level patch or a Return/Tail observer on an ordinary method.");
                if (inject.Properties.Any(p => p.Name is "Owner" or "Member" or "Shift" or "Access" or
                    "Jump" or "Constant" or "CallParameterTypes" or "CallGenericArguments" || p.Name == "Ordinal" && point != At.Return))
                    throw Fail("AM135", "Use member and shift filters on instruction observers. Only Return accepts a callback Ordinal.");
            }
            else if (point != null && point is not (At.Invoke or At.Field or At.NewObject or At.ArrayRead or At.ArrayWrite or At.Custom or
                At.Jump or At.Constant or At.InvokeAssign))
                throw Fail("AM122", "Unknown injection point.");
            var observer = ReadObserver(handler, inject, point, Fail);
            var stringFilter = point == null && (Has(inject, "StringArg") || Has(inject, "StringArgIndex"))
                ? StringFilter.Read(inject, OperationSelector(inject, Fail).Kind, Fail) : null;
            if (observer != null && Option<bool>(inject, "Cancellable") &&
                (point != At.Invoke || observer.Parts?.Any(p => p.Operation != At.Invoke) == true ||
                !CallbackType(handler.Parameters.LastOrDefault()?.ParameterType, out _, out _)))
                throw Fail("AM136", "Cancellation requires only Invoke selectors and a final CallbackInfo or CallbackRef for the enclosing method.");
            var scopes = ReadScopes(handler, inject, point, observer, Fail);
            if (name == Constructors.Static && signature is { Length: > 0 })
                throw Fail("AM120", "Static constructors have no parameters.");
            MethodDefinition[] candidates = name == Constructors.Static ? [lifecycle.Static(type)] :
                selections.Candidates(type, name);
            var arity = candidates.Length == 1 && candidates[0].GenericParameters.Count == methodArgs.Length
                ? candidates : candidates.Where(m => m.GenericParameters.Count == methodArgs.Length).ToArray();
            if (arity.Length == 0 && candidates.Length > 0)
                throw methodArgs.Length == 0 ? Fail("AM121", "Set GenericArguments for a generic method.") :
                    Fail("AM331", $"No overload has {methodArgs.Length} method type parameter(s).");
            var matched = signature == null ? arity : arity.Where(m =>
                signature.Length == m.Parameters.Count && signature.Zip(m.Parameters)
                    .All(p => p.First.Value is TypeReference arg && Matches(arg,
                        GenericTypes.Substitute(p.Second.ParameterType, application.Arguments, methodArgs)))).ToArray();
            if (matched.Length > 1 || matched.Length == 0 && policy.Require != 0)
                throw Fail("AM120", $"Expected one method, matched {matched.Length}. Use ParameterTypes for overloads. Candidates: " +
                    string.Join(", ", candidates.Select(m => m.FullName)));

            Hook? hook = null;
            if (matched.Length == 1)
            {
                var definition = matched[0];
                GenericProjection? projection = null;
                if (specialize)
                {
                    if (!OrdinaryBody(definition) || definition.IsConstructor || definition.IsSynchronized ||
                        definition.CallingConvention is not (MethodCallingConvention.Generic or MethodCallingConvention.Default) ||
                        definition.GenericParameters.Concat(type.GenericParameters).Any(p => ((int)p.Attributes & 0x20) != 0))
                        throw Fail("AM333", "Closed bindings require synchronous managed IL without byref-like generic parameters.");
                    var key = (definition, application.Name, display);
                    if (!selections.Projections.TryGetValue(key, out projection))
                        selections.Projections.Add(key, projection = new GenericProjection(definition, application, methodArgs, display));
                    else if (!Matches(application.Receiver, projection.Owner.Receiver) ||
                        !projection.SameArguments(methodArgs))
                        throw Fail("AM330", "Type arguments with the same names from different assemblies are ambiguous.");
                }
                var selected = projection?.Method ?? definition;
                if (!bound.Add(selected))
                    throw Fail("AM199", $"Two selectors resolve to the same method '{matched[0].FullName}'.");
                Hook Apply(HandlerInputs input)
                {
                    var result = Bind(id, selected, projection, input.Method, priority, targets, selections.Graph.Symbols,
                        merge != null, inject, point, direct, instance, constructor, input.Extras, policy, custom, observer,
                        stringFilter, expression, scopes, Fail);
                    return result.Sites.Length == 0 || merge == null && input.Extras == 0 ? result : result with
                    {
                        Merge = merge,
                        Captures = BindCaptures(result, input.Captures, Fail),
                        Shares = input.Shares
                    };
                }
                hook = alternatives == null ? Apply(primary) : BindPreferred(primary, alternatives, Apply, Fail);
                if (hook.Sites.Length > 0) hooks.Add(hook);
            }
            else if (alternatives == null)
                CheckMissing(handler, inject, point, merge != null, application.Receiver, signature, constructor, primary.Extras, Fail);

            var scopeReports = hook?.Slices ?? scopes.Select(s => s.Report(null, [])).ToArray();
            rows.Add(new(handler.Module.Assembly.Name.Name, id, hook?.HandlerName ?? handler.FullName, Scope(type), application.Name,
                display, description, hook?.Info.Name, policy.Require, policy.Expect, policy.Allow, policy.Ordinal,
                hook?.Candidates ?? 0, hook?.Sites.Length ?? 0, group)
            {
                CustomPoint = custom?.Report,
                PrimaryHandler = hook != null && hook.Handler != handler ? handler.FullName : null,
                Slices = scopeReports,
                SliceSha256 = SelectionReport.Digest(scopeReports),
                PointSpec = expression != null ? ExpressionPattern.Prefix + expression.Text :
                    observer?.Spec ?? stringFilter?.Description ?? (point == At.Tail ? "Tail" :
                    Is<ModifyConstantAttribute>(inject) ? TransformLiteral(inject, handler, Fail).Label : null)
            });
        }
        selections.Reports.AddRange(rows);
        return hooks;
    }

    private static Hook Bind(string id, MethodDefinition method, GenericProjection? projection, MethodDefinition handler, int priority,
        Dictionary<MethodDefinition, TargetInfo> targets, PortableSymbols symbols, bool merge, CustomAttribute inject, At? point, bool direct,
        bool instance, bool constructor, int captureCount, MatchPolicy policy, PointBinding? custom, Observer? observer,
        StringFilter? stringFilter, ExpressionPattern? expression, ScopedSelector[] scopes, Func<string, string, MixinException> Fail)
    {
        bool implicitReceiver = merge && !handler.IsStatic;
        if (implicitReceiver && (method.IsStatic || instance || point is not (At.Head or At.Return or At.Tail)))
            throw Fail("AM175", "An instance handler needs an instance Head, Return, Tail or ModifyReturnValue target. Omit CaptureInstance.");
        if (!targets.TryGetValue(method, out var info))
        {
            if (method.IsConstructor != constructor || !Supported(method, constructor))
                throw Fail("AM121", "Unsupported body or signature. Use an ordinary synchronous, non-generic IL method without ref/out or pointers.");
            targets.Add(method, info = new TargetInfo(method, projection, symbols));
        }
        var slices = new SliceWindows(info, scopes, Fail);
        if (point is not (At.Head or At.Return or At.Tail))
            return PlanSite(id, priority, info, handler, inject, point, captureCount, policy, custom, observer, stringFilter, expression, slices, Fail);
        var range = slices.Window.Range;
        Instruction[] sites = point == At.Head ? [method.Body.Instructions[0]] : info.Returns;
        if (range != null)
            sites = sites.Where(s => s.Offset >= range.StartOffset && s.Offset <= range.EndOffset).ToArray();
        if (point == At.Tail && sites.Length > 1) sites = [sites[^1]];
        if (!policy.Accepts(sites.Length))
            throw Fail(sites.Length == 0 ? "AM122" : "AM131",
                $"Expected {policy.Require}..{policy.Allow} normal injection site(s), found {sites.Length}.");
        int candidates = sites.Length;
        var sliceReports = slices.Report(sites);
        if (policy.Ordinal >= 0 && candidates != 0) sites = [sites[policy.Ordinal]];
        if (Is<WrapMethodAttribute>(inject))
        {
            CheckWholeMethod(method, handler, Fail);
            return new Hook(id, info, handler, HookKind.WrapMethod, priority, Option<int>(inject, "Order"),
                false, false, false, sites);
        }
        if (direct)
        {
            bool includeArguments = handler.Parameters.Count > 1 + captureCount;
            if ((!implicitReceiver && (!handler.IsPublic || !handler.IsStatic)) || handler.HasGenericParameters || !handler.HasBody ||
                IsStateMachine(handler) || handler.Parameters.Count <= captureCount || method.ReturnType.MetadataType == MetadataType.Void ||
                includeArguments && !ParametersMatch(handler, 1, method.Parameters, captureCount) ||
                !Matches(handler.Parameters[0].ParameterType, method.ReturnType) || !Matches(handler.ReturnType, method.ReturnType))
                throw Fail("AM128", $"ModifyReturnValue expects {method.ReturnType} Handler({method.ReturnType} value)" +
                    $" optionally followed by all target arguments by value. Target: {info.Name}.");
            return new Hook(id, info, handler, HookKind.Return, priority, Option<int>(inject, "Order"), false, false, includeArguments, sites);
        }
        if (instance && method.IsStatic)
            throw Fail("AM123", "A static target has no receiver.");
        if ((!implicitReceiver && (!handler.IsPublic || !handler.IsStatic)) || handler.HasGenericParameters ||
            handler.ReturnType.MetadataType != MetadataType.Void || !handler.HasBody ||
            handler.IsAbstract || IsStateMachine(handler) || handler.Parameters.Count == 0)
            throw Fail("AM124", "Expected a public static non-generic synchronous void callback.");

        if (!CallbackType(handler.Parameters[^1].ParameterType, out bool stack, out var resultType) ||
            (resultType == null ? method.ReturnType.MetadataType != MetadataType.Void : !Matches(resultType, method.ReturnType)))
            throw Fail("AM125", $"Use a by-value CallbackInfo or CallbackRef matching return type {method.ReturnType.FullName}.");
        var offset = instance ? 1 : 0;
        if (instance && !MatchesReceiver(handler, handler.Parameters[0].ParameterType, info.Receiver))
            throw Fail("AM126", "CaptureInstance requires the target class as first parameter.");
        int count = handler.Parameters.Count - offset - 1 - captureCount;
        if (count != 0 && count != method.Parameters.Count)
            throw Fail("AM126", "Supply either all target parameters in order or none.");
        for (int i = 0; i < count; i++)
        {
            var arg = handler.Parameters[i + offset];
            var parameter = arg.ParameterType;
            if (parameter is ByReferenceType byRef)
            {
                if (point != At.Head || arg.IsOut || arg.IsIn)
                    throw Fail("AM127", "Only Head callbacks may use ref parameters. in/out are unsupported.");
                parameter = byRef.ElementType;
            }
            if (!Matches(parameter, method.Parameters[i].ParameterType))
                throw Fail("AM126", $"Parameter {i} must match {method.Parameters[i].ParameterType}.");
        }
        return new Hook(id, info, handler, point == At.Head ? HookKind.Head : point == At.Tail ? HookKind.Tail : HookKind.Return, priority,
            Option<int>(inject, "Order"), Option<bool>(inject, "Cancellable"), instance, count > 0, sites)
        {
            UsesCallbackRef = stack,
            Candidates = candidates,
            Slice = range,
            Slices = sliceReports,
            CallbackId = Option<string>(inject, "Id") ?? method.Name,
            CancelOnSet = Option<bool>(inject, "CancelOnSet")
        };
    }

    // Only the final by-value callback parameter may be stack-only. Keep the same exact
    // assembly and generic argument checks for merged, optional and ordinary handlers.
    private static bool CallbackType(TypeReference? type, out bool stack, out TypeReference? result)
    {
        result = null;
        stack = false;
        if (type == null || Scope(type) != "Astra.Mixin") return false;
        if (type is GenericInstanceType { GenericArguments.Count: 1 } generic)
        {
            result = generic.GenericArguments[0];
            stack = generic.ElementType.FullName == typeof(CallbackRef<>).FullName;
            return stack || generic.ElementType.FullName == typeof(CallbackInfo<>).FullName;
        }
        stack = type.FullName == typeof(CallbackRef).FullName;
        return stack || type.FullName == typeof(CallbackInfo).FullName;
    }

    private static bool IsStateMachine(MethodDefinition method) => method.CustomAttributes.Any(a =>
        a.AttributeType.FullName is "System.Runtime.CompilerServices.AsyncStateMachineAttribute"
            or "System.Runtime.CompilerServices.IteratorStateMachineAttribute"
            or "System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute");

    private static bool OrdinaryBody(MethodDefinition m) =>
        m.HasBody && !m.IsPInvokeImpl && !IsStateMachine(m) &&
        !m.Body.Instructions.Any(i => i.OpCode == OpCodes.Tail || i.OpCode == OpCodes.Jmp);

    internal static bool Supported(MethodDefinition m, bool allowConstructor = false) =>
        OrdinaryBody(m) && (allowConstructor || !m.IsConstructor) && !m.HasGenericParameters &&
        m.CallingConvention == MethodCallingConvention.Default &&
        m.Parameters.All(p => SafeType(p.ParameterType)) && SafeType(m.ReturnType);

    internal static bool SafeType(TypeReference t)
    {
        if (t.IsByReference || t.IsPointer || t.IsFunctionPointer || t.ContainsGenericParameter ||
            t.IsRequiredModifier || t.IsOptionalModifier || t.MetadataType == MetadataType.TypedByReference)
            return false;
        return t.MetadataType is not (MetadataType.ValueType or MetadataType.GenericInstance) ||
            !t.IsValueType || t.Resolve()?.CustomAttributes.Any(a =>
                a.AttributeType.FullName == "System.Runtime.CompilerServices.IsByRefLikeAttribute") == false;
    }
}
