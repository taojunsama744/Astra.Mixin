using System.Collections.Immutable;
using Astra.Mixin.Compiler;
using Astra.Mixin.Patterns;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Astra.Mixin.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed partial class HookAnalyzer : DiagnosticAnalyzer
{
    private static DiagnosticDescriptor Rule(string id, string message) =>
        new(id, "Invalid Astra Mixin declaration", message, "Astra.Mixin", DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor Shape = Rule("ASA001",
        "'{0}' must be public static void, synchronous, non-generic, and callable with a fixed managed signature in a public top-level [Mixin] class");
    private static readonly DiagnosticDescriptor Result = Rule("ASA002",
        "'{0}' must end with a by-value {1} parameter");
    private static readonly DiagnosticDescriptor Ambiguous = Rule("ASA003",
        "Method '{0}' is overloaded. Set ParameterTypes on the selector. {1} (AM120)");
    private static readonly DiagnosticDescriptor Arguments = Rule("ASA004",
        "Arguments of '{0}' do not match '{1}'. Supply all or no target arguments. ModifyReturnValue takes the current value first. Inject takes callback info last");

    private static readonly DiagnosticDescriptor Selector = Rule("ASA005",
        "Invalid instruction selector on '{0}'. Check the point, member, slice, StringArg and its zero-based index, shift and counts");
    private static readonly DiagnosticDescriptor ExpressionRule = Rule("ASA045",
        "Invalid expression on '{0}'. {1} (AM340)");
    private static readonly DiagnosticDescriptor Associated = Rule("ASA046",
        "'{0}' needs an ordinary property or event with by-value accessors. Use Unique once or implement a MixinInterface slot (AM341)");
    private static readonly DiagnosticDescriptor GenericHelper = Rule("ASA047",
        "'{0}' needs a synchronous non-virtual Unique method with ordinary by-value type parameters (AM342)");
    private static readonly DiagnosticDescriptor NestedHelper = Rule("ASA048",
        "'{0}' must be a private, single-level, non-generic helper class derived from object (AM343)");
    private static readonly DiagnosticDescriptor OverrideRule = Rule("ASA049",
        "'{0}' needs an inherited, non-final virtual method with the same signature and a body (AM344)");
    private static readonly DiagnosticDescriptor IntrinsicRule = Rule("ASA050",
        "'{0}' must be a concrete instance method implementing a MixinInterface slot (AM345)");
    private static readonly DiagnosticDescriptor Observer = Rule("ASA006",
        "Observer '{0}' takes an optional receiver and all or no by-value arguments. Only cancellable Invoke requires a final callback matching the enclosing method");

    private static readonly DiagnosticDescriptor Wrapper = Rule("ASA007",
        "Wrapper '{0}' must be public static and end with a Func or Action matching its preceding by-value inputs and return type");
    private static readonly DiagnosticDescriptor Transform = Rule("ASA008",
        "Transform '{0}' must be public static T Handler(T value) with a by-value input and result");
    private static readonly DiagnosticDescriptor Member = Rule("ASA009",
        "'{0}' requires one Shadow or Unique declaration in a public top-level [Mixin] class. Only Unique fields may have initializers");
    private static readonly DiagnosticDescriptor Receiver = Rule("ASA010",
        "Merged instance handler '{0}' needs an instance Head, Return, Tail or ModifyReturnValue target without CaptureInstance");
    private static readonly DiagnosticDescriptor Contract = Rule("ASA011",
        "'{0}' needs a public top-level [Mixin] class implementing public, fully closed interfaces with abstract instance methods, properties or events");
    private static readonly DiagnosticDescriptor Replacement = Rule("ASA012",
        "'{0}' must be an ordinary by-value managed Overwrite method with no other member or patch role");
    private static readonly DiagnosticDescriptor Constructor = Rule("ASA013",
        "'{0}' must use non-cancellable Inject at constructor Return. Static constructors take only CallbackInfo or CallbackRef");
    private static readonly DiagnosticDescriptor TemplateConstructor = Rule("ASA014",
        "'{0}' must leave template constructors empty. Use Unique field initializers or Inject at constructor Return");

    private static readonly DiagnosticDescriptor Counts = Rule("ASA015",
        "'{0}' needs non-negative Require, Allow >= Require and Expect >= -1. Omit Allow for the default bound");
    private static readonly DiagnosticDescriptor Group = Rule("ASA016",
        "'{0}' needs one patch and a named Group with consistent 0 <= Min <= Max within the mixin");
    private static readonly DiagnosticDescriptor Target = Rule("ASA017",
        "'{0}' needs one patch and distinct, non-empty targets with valid ParameterTypes");

    private static readonly DiagnosticDescriptor Capture = Rule("ASA018",
        "'{0}' needs distinct LocalCapture inputs before Share or callback parameters. Use Writable = true with ref only on Inject");
    private static readonly DiagnosticDescriptor Surrogate = Rule("ASA044",
        "Overload '{0}' needs one same-named Head, Return, Tail or ModifyReturnValue primary and exactly one compatible fallback when that primary cannot bind (AM219)");
    private static readonly DiagnosticDescriptor Share = Rule("ASA043",
        "'{0}' needs distinct Share IDs and contiguous ref inputs before the callback, on ordinary Inject or ModifyReturnValue handlers (AM217)");
    private static readonly DiagnosticDescriptor Batch = Rule("ASA019",
        "'{0}' needs a public static void handler with an optional receiver by value and one ref parameter per call argument");

    private static readonly DiagnosticDescriptor Whole = Rule("ASA020",
        "'{0}' must match its target's receiver, parameters, result and final Func or Action");
    private static readonly DiagnosticDescriptor Vector = Rule("ASA021",
        "'{0}' needs a vector type and T Handler(T value) or T Handler(T[] array, int index, T value)");
    private static readonly DiagnosticDescriptor Creation = Rule("ASA022",
        "'{0}' needs a concrete non-generic class and no receiver at a NewObject site");

    private static readonly DiagnosticDescriptor PointRule = Rule("ASA023",
        "'{0}' requires a valid Point ID on an instruction patch. At.Custom cannot specify another member selector");

    private static readonly DiagnosticDescriptor ShadowRule = Rule("ASA024",
        "'{0}' needs distinct non-empty shadow names, a matching method prefix and a single host lookup mode");
    private static readonly DiagnosticDescriptor UniqueRule = Rule("ASA025",
        "'{0}' needs a valid UniqueConflict policy (Isolate, Rename or Error)");
    private static readonly DiagnosticDescriptor SoftContract = Rule("ASA026",
        "'{0}' needs a distinct public interface, a non-empty Prefix and exact non-virtual implementations of every prefixed slot");

    private static readonly DiagnosticDescriptor LiteralTransform = Rule("ASA027",
        "'{0}' must be a public static T Handler(T value) with the exact non-null literal type");
    private static readonly DiagnosticDescriptor AccessRedirect = Rule("ASA028",
        "'{0}' must match the selected field or vector access, including its optional receiver, index, value and result");

    private static readonly DiagnosticDescriptor SliceRule = Rule("ASA029",
        "Invalid slice on '{0}': {1}");

    private static readonly DiagnosticDescriptor MultiTargetRule = Rule("ASA030",
        "'{0}' needs distinct closed target classes or one OptionalMixin with a simple assembly name and deployed class name");
    private static readonly DiagnosticDescriptor SideRule = Rule("ASA032",
        "'{0}' needs a known MixinSide (Any, Client or Server)");
    private static readonly DiagnosticDescriptor CallbackRule = Rule("ASA031",
        "Invalid callback ID or CancelOnSet policy on '{0}'");

    private static readonly DiagnosticDescriptor GenericRule = Rule("ASA033",
        "'{0}' requires closed type arguments matching the generic arity. Use CallGenericArguments only for method calls");

    private static bool ValidTypeArgument(ITypeSymbol symbol) =>
        !InvalidValue(symbol) && symbol.SpecialType != SpecialType.System_Void &&
        (symbol is INamedTypeSymbol { IsUnboundGenericType: false } ||
            symbol is IArrayTypeSymbol { IsSZArray: true } array && ValidTypeArgument(array.ElementType));

    private static bool ValidTypeLists(AttributeData attribute)
    {
        foreach (var (name, value) in attribute.NamedArguments)
        {
            if (name is not ("GenericArguments" or "CallGenericArguments")) continue;
            if (value is not { Kind: TypedConstantKind.Array, IsNull: false } || value.Values.IsEmpty ||
                value.Values.Any(item => item.Value is not ITypeSymbol type || !ValidTypeArgument(type))) return false;
            if (name == "CallGenericArguments")
            {
                var args = attribute.ConstructorArguments;
                if (args is [{ Value: int point }] && point is not (2 or 11) ||
                    args is [_, { Value: int at }] && at is not (2 or 11) ||
                    args.Length >= 3 && args[2].Value is not string or ".ctor" ||
                    args.Length == 4 && args[3].Type?.TypeKind == TypeKind.Enum ||
                    attribute.NamedArguments.Any(a => a.Key == "Kind" && a.Value.Value is not 2)) return false;
            }
        }
        return true;
    }

    private static ITypeSymbol[] MethodArguments(AttributeData attribute)
    {
        var args = attribute.NamedArguments.FirstOrDefault(a => a.Key == "GenericArguments");
        return args.Key == null ? [] : args.Value.Values.Select(v => (ITypeSymbol)v.Value!).ToArray();
    }

    private static INamedTypeSymbol[]? Targets(AttributeData marker, Compilation? compilation = null)
    {
        var args = marker.ConstructorArguments;
        if (marker.AttributeClass?.ToDisplayString() == "Astra.Mixin.OptionalMixinAttribute")
        {
            if (args is not [{ Value: string assembly }, { Value: string typeName }] ||
                !OptionalTargetName.Valid(assembly, typeName)) return null;
            var targetType = compilation?.SourceModule.ReferencedAssemblySymbols.FirstOrDefault(
                a => string.Equals(a.Name, assembly, StringComparison.OrdinalIgnoreCase))?.GetTypeByMetadataName(typeName);
            return targetType == null ? [] : [targetType];
        }
        if (args.Length is < 1 or > 2 || args.Length == 2 &&
            (args[1].Kind != TypedConstantKind.Array || args[1].IsNull)) return null;
        var unique = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var types = new List<INamedTypeSymbol>();
        foreach (var arg in args.Length == 1 ? args : args[1].Values.Insert(0, args[0]))
        {
            if (arg.Kind != TypedConstantKind.Type ||
                arg.Value is not INamedTypeSymbol { TypeKind: TypeKind.Class, IsUnboundGenericType: false } target ||
                target.ContainingType?.IsGenericType == true ||
                !unique.Add(target)) return null;
            types.Add(target);
        }
        return types.ToArray();
    }

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [Shape, Result, Ambiguous, Arguments, Selector, Observer, Wrapper, Transform, Member, Receiver, Contract, Replacement,
            Constructor, TemplateConstructor, Counts, Group, Target, Capture, Batch, Whole, Vector, Creation, PointRule,
            ShadowRule, UniqueRule, SoftContract, LiteralTransform, AccessRedirect, SliceRule, MultiTargetRule, CallbackRule, SideRule, GenericRule,
            MissingTarget, Constraint, Closed, ArgumentCall, RedirectCall, Unsupported, UnboundMember, ConditionCall, ReceiverCall, Share, Surrogate,
            ExpressionRule, Associated, GenericHelper, NestedHelper, OverrideRule, IntrinsicRule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var lookup = new MemberLookup(start.Compilation);
            var modifyArg = start.Compilation.GetTypeByMetadataName("Astra.Mixin.ModifyArgAttribute");
            var inject = start.Compilation.GetTypeByMetadataName("Astra.Mixin.InjectAttribute");
            var capture = start.Compilation.GetTypeByMetadataName("Astra.Mixin.LocalCaptureAttribute");
            var share = start.Compilation.GetTypeByMetadataName("Astra.Mixin.ShareAttribute");
            var surrogate = start.Compilation.GetTypeByMetadataName("Astra.Mixin.SurrogateAttribute");
            var batch = start.Compilation.GetTypeByMetadataName("Astra.Mixin.ModifyArgsAttribute");
            var group = start.Compilation.GetTypeByMetadataName("Astra.Mixin.GroupAttribute");
            var sliceType = start.Compilation.GetTypeByMetadataName("Astra.Mixin.SliceAttribute");
            var alsoAt = start.Compilation.GetTypeByMetadataName("Astra.Mixin.AlsoAtAttribute");
            var also = start.Compilation.GetTypeByMetadataName("Astra.Mixin.AlsoTargetAttribute");
            var mixin = start.Compilation.GetTypeByMetadataName("Astra.Mixin.MixinAttribute");
            var optionalMixin = start.Compilation.GetTypeByMetadataName("Astra.Mixin.OptionalMixinAttribute");
            var shadow = start.Compilation.GetTypeByMetadataName("Astra.Mixin.ShadowAttribute");
            var unique = start.Compilation.GetTypeByMetadataName("Astra.Mixin.UniqueAttribute");
            var overwrite = start.Compilation.GetTypeByMetadataName("Astra.Mixin.OverwriteAttribute");
            var virtualOverride = start.Compilation.GetTypeByMetadataName("Astra.Mixin.VirtualOverrideAttribute");
            var intrinsic = start.Compilation.GetTypeByMetadataName("Astra.Mixin.IntrinsicAttribute");
            var expose = start.Compilation.GetTypeByMetadataName("Astra.Mixin.MixinInterfaceAttribute");
            var direct = start.Compilation.GetTypeByMetadataName("Astra.Mixin.ModifyReturnValueAttribute");
            var patch = start.Compilation.GetTypeByMetadataName("Astra.Mixin.MethodPatchAttribute");
            var wrapMethod = start.Compilation.GetTypeByMetadataName("Astra.Mixin.WrapMethodAttribute");
            var modifyArray = start.Compilation.GetTypeByMetadataName("Astra.Mixin.ModifyArrayAttribute");
            var wrap = start.Compilation.GetTypeByMetadataName("Astra.Mixin.WrapOperationAttribute");
            var expression = start.Compilation.GetTypeByMetadataName("Astra.Mixin.ModifyExpressionValueAttribute");
            var pattern = start.Compilation.GetTypeByMetadataName("Astra.Mixin.ExpressionAttribute");
            var definition = start.Compilation.GetTypeByMetadataName("Astra.Mixin.DefinitionAttribute");
            var literal = start.Compilation.GetTypeByMetadataName("Astra.Mixin.ModifyConstantAttribute");
            var redirect = start.Compilation.GetTypeByMetadataName("Astra.Mixin.RedirectAttribute");
            var condition = start.Compilation.GetTypeByMetadataName("Astra.Mixin.WrapWithConditionAttribute");
            var changeReceiver = start.Compilation.GetTypeByMetadataName("Astra.Mixin.ModifyReceiverAttribute");
            var variable = start.Compilation.GetTypeByMetadataName("Astra.Mixin.ModifyVariableAttribute");
            var plain = start.Compilation.GetTypeByMetadataName("Astra.Mixin.CallbackInfo");
            var generic = start.Compilation.GetTypeByMetadataName("Astra.Mixin.CallbackInfo`1");
            var stack = start.Compilation.GetTypeByMetadataName("Astra.Mixin.CallbackRef");
            var stackGeneric = start.Compilation.GetTypeByMetadataName("Astra.Mixin.CallbackRef`1");
            if (inject == null || mixin == null || plain == null || generic == null) return;
            bool IsMixin(AttributeData a) => Equal(a.AttributeClass, mixin) ||
                optionalMixin != null && Equal(a.AttributeClass, optionalMixin);
            bool Declaration(AttributeData a) => a.AttributeClass is { } attr &&
                (Equal(attr, shadow) || Equal(attr, unique) || Equal(attr, overwrite) ||
                 Equal(attr, virtualOverride) || Equal(attr, intrinsic));
            bool Exposes(INamedTypeSymbol type) => type.GetAttributes().Any(a => a.AttributeClass != null && Equal(a.AttributeClass, expose));
            bool Automatic(INamedTypeSymbol type) => type.GetAttributes().Any(a => IsMixin(a) && HasFlag(a, "AutoMerge"));
            bool Merging(INamedTypeSymbol type) => Automatic(type) || Exposes(type) ||
                type.GetMembers().Any(m => m.GetAttributes().Any(Declaration));
            bool ValidOwner(INamedTypeSymbol type) => type.TypeKind == TypeKind.Class &&
                type.DeclaredAccessibility == Accessibility.Public && type.ContainingType == null &&
                type.Arity == 0 && type.GetAttributes().Any(IsMixin);
            start.RegisterSymbolAction(ctx =>
            {
                var type = (INamedTypeSymbol)ctx.Symbol;
                var marker = type.GetAttributes().FirstOrDefault(IsMixin);
                if (marker != null && Number(marker, "Side", 0) is not (0 or 1 or 2))
                    ctx.ReportDiagnostic(Diagnostic.Create(SideRule, type.Locations.FirstOrDefault(), type.Name));
                if (marker != null && (Targets(marker) == null || type.GetAttributes().Count(IsMixin) != 1))
                    ctx.ReportDiagnostic(Diagnostic.Create(MultiTargetRule, type.Locations.FirstOrDefault(), type.Name));
                if (ValidOwner(type) && Merging(type))
                {
                    foreach (var ctor in type.Constructors.Where(c => !c.IsImplicitlyDeclared))
                        if (ctor.IsStatic || !ctor.Parameters.IsEmpty || ctor.DeclaringSyntaxReferences.Any(r =>
                            r.GetSyntax(ctx.CancellationToken) is ConstructorDeclarationSyntax
                            { ExpressionBody: not null } or ConstructorDeclarationSyntax { Body.Statements.Count: > 0 }))
                            ctx.ReportDiagnostic(Diagnostic.Create(TemplateConstructor, ctor.Locations.FirstOrDefault(), type.Name));
                    // Inspect backing fields once per template, including implicit fields
                    // that do not get a separate symbol callback.
                    bool exposed = Exposes(type);
                    bool automatic = Automatic(type);
                    foreach (var member in type.GetMembers())
                    {
                        if (automatic && member is INamedTypeSymbol nested &&
                            (nested.DeclaredAccessibility != Accessibility.Private || nested.TypeKind != TypeKind.Class ||
                             nested.IsGenericType || !nested.Interfaces.IsEmpty || !nested.GetTypeMembers().IsEmpty ||
                             nested.BaseType?.SpecialType != SpecialType.System_Object))
                            ctx.ReportDiagnostic(Diagnostic.Create(NestedHelper, nested.Locations.FirstOrDefault(), nested.Name));
                        if (member is IFieldSymbol { AssociatedSymbol: { } property } &&
                            member.GetAttributes().Any(Declaration) && property.GetAttributes().Any(Declaration))
                            ctx.ReportDiagnostic(Diagnostic.Create(Associated, property.Locations.FirstOrDefault(), property.Name));
                        if (!exposed && !automatic && member is IPropertySymbol or IEventSymbol && !member.GetAttributes().Any(Declaration))
                            ctx.ReportDiagnostic(Diagnostic.Create(Associated, member.Locations.FirstOrDefault(), member.Name));
                    }
                }
                if (group != null && ValidOwner(type))
                {
                    var bounds = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
                    foreach (var m in type.GetMembers().OfType<IMethodSymbol>())
                        foreach (var g in m.GetAttributes().Where(a => Equal(a.AttributeClass, group)))
                        {
                            var name = g.ConstructorArguments.FirstOrDefault().Value as string;
                            var min = Number(g, "Min", 1);
                            var max = Number(g, "Max", int.MaxValue);
                            if (string.IsNullOrWhiteSpace(name) || min < 0 || max < min ||
                                m.GetAttributes().Count(IsPatch) != 1 ||
                                !bounds.TryAdd(name, (min, max)) && bounds[name] != (min, max))
                                ctx.ReportDiagnostic(Diagnostic.Create(Group, m.Locations.FirstOrDefault(), m.Name));
                        }
                }
                if (!Exposes(type)) return;
                if (marker != null && Targets(marker)?.FirstOrDefault(t => t.IsGenericType) is { } closed)
                    ctx.ReportDiagnostic(Diagnostic.Create(Closed, AtAttribute(marker, ctx.CancellationToken),
                        closed.ToDisplayString(), "MixinInterface"));
                var markers = type.GetAttributes().Where(a => Equal(a.AttributeClass, expose)).ToArray();
                bool direct = markers.Any(a => a.ConstructorArguments.Length == 0);
                if (!ValidOwner(type) || direct && type.Interfaces.IsEmpty || type.BaseType?.SpecialType != SpecialType.System_Object ||
                    type.AllInterfaces.Any(i => !ValidContract(i)))
                    ctx.ReportDiagnostic(Diagnostic.Create(Contract, type.Locations.FirstOrDefault(), type.Name));
                else if (!ValidImplementations(type, markers))
                    ctx.ReportDiagnostic(Diagnostic.Create(SoftContract, type.Locations.FirstOrDefault(), type.Name));
            }, SymbolKind.NamedType);
            bool IsPatch(AttributeData a)
            {
                for (var type = a.AttributeClass; type != null; type = type.BaseType)
                    if (Equal(type, patch)) return true;
                return false;
            }
            start.RegisterSymbolAction(ctx =>
            {
                var symbol = ctx.Symbol;
                var attrs = symbol.GetAttributes();
                var roles = attrs.Where(Declaration).ToArray();
                var owner = symbol.ContainingType;
                bool auto = roles.Length == 0;
                if (auto && (symbol.IsImplicitlyDeclared || owner == null || !Automatic(owner) ||
                    symbol is IMethodSymbol { MethodKind: not MethodKind.Ordinary } || attrs.Any(IsPatch) ||
                    attrs.Any(a => Equal(a.AttributeClass, surrogate)) ||
                    symbol.DeclaredAccessibility != Accessibility.Private && Exposes(owner))) return;
                bool isUnique = auto || Equal(roles[0].AttributeClass, unique);
                bool replace = roles.Any(a => Equal(a.AttributeClass, overwrite));
                bool valid = ValidOwner(owner) && (auto ? symbol.DeclaredAccessibility == Accessibility.Private :
                    roles.Length == 1 && !attrs.Any(IsPatch) &&
                    !(roles[0].ConstructorArguments is [{ Value: string name }] && string.IsNullOrWhiteSpace(name)));
                if (!auto && symbol is IMethodSymbol method &&
                    (Equal(roles[0].AttributeClass, intrinsic) || Equal(roles[0].AttributeClass, virtualOverride)))
                {
                    bool bridge = Equal(roles[0].AttributeClass, intrinsic);
                    valid = valid && !method.IsStatic && !method.IsGenericMethod && !method.IsVirtual && !method.IsOverride &&
                        UnsupportedReason(method) == null && (bridge
                            ? Exposes(owner) && ValidImplementations(owner,
                                owner.GetAttributes().Where(a => Equal(a.AttributeClass, expose)).ToArray(), method)
                            : method.MethodKind == MethodKind.Ordinary && HasInheritedSlot(ctx, lookup,
                                owner.GetAttributes().First(IsMixin), roles[0], method));
                    if (!valid) ctx.ReportDiagnostic(Diagnostic.Create(bridge ? IntrinsicRule : OverrideRule,
                        AtAttribute(roles[0], ctx.CancellationToken), method.Name));
                    return;
                }
                valid &= symbol switch
                {
                    IFieldSymbol f => !f.IsConst && !f.IsVolatile && (isUnique ||
                        !f.DeclaringSyntaxReferences.Any(r => r.GetSyntax(ctx.CancellationToken) is VariableDeclaratorSyntax { Initializer: not null })),
                    IPropertySymbol p => isUnique && !p.IsIndexer && !p.IsRequired && !p.ReturnsByRef && !p.ReturnsByRefReadonly &&
                        !p.IsVirtual && !p.IsAbstract && !p.IsOverride && !InvalidValue(p.Type) && p.SetMethod?.IsInitOnly != true,
                    IEventSymbol e => isUnique && !e.IsAbstract && !e.IsVirtual && !e.IsOverride && e.Type.TypeKind == TypeKind.Delegate,
                    IMethodSymbol m => m.MethodKind == MethodKind.Ordinary && (!m.IsGenericMethod || isUnique &&
                        !InvalidValue(m.ReturnType) && !m.Parameters.Any(p => InvalidValue(p.Type)) &&
                        !m.TypeParameters.Any(t => t.AllowsRefLikeType || t.HasUnmanagedTypeConstraint)) && !m.IsAsync &&
                        !m.IsExtern && !m.IsVararg && !((isUnique || replace) && (m.IsVirtual || m.IsAbstract || m.IsOverride)) &&
                        !m.ReturnsByRef && !m.ReturnsByRefReadonly && m.Parameters.All(p => p.RefKind == RefKind.None),
                    _ => false
                };
                if (!valid) ctx.ReportDiagnostic(Diagnostic.Create(symbol is IPropertySymbol or IEventSymbol ? Associated :
                    isUnique && symbol is IMethodSymbol { IsGenericMethod: true } ? GenericHelper : replace ? Replacement : Member,
                    symbol.Locations.FirstOrDefault(), symbol.Name));
                else if (auto)
                {
                    var marker = owner.GetAttributes().First(IsMixin);
                    CheckMember(ctx, lookup, marker, marker, false, true);
                }
                else if (Equal(roles[0].AttributeClass, shadow) && !ValidShadow(symbol, roles[0]))
                    ctx.ReportDiagnostic(Diagnostic.Create(ShadowRule, symbol.Locations.FirstOrDefault(), symbol.Name));
                else if (isUnique && Number(roles[0], "Conflict", 0) is < 0 or > 2)
                    ctx.ReportDiagnostic(Diagnostic.Create(UniqueRule, symbol.Locations.FirstOrDefault(), symbol.Name));
                else CheckMember(ctx, lookup, owner.GetAttributes().First(IsMixin), roles[0], replace, isUnique);
            }, SymbolKind.Field, SymbolKind.Method, SymbolKind.Property, SymbolKind.Event);
            start.RegisterSymbolAction(ctx =>
            {
                var handler = (IMethodSymbol)ctx.Symbol;
                var type = handler.ContainingType;
                if (type == null || handler.GetAttributes().IsEmpty && handler.Parameters.All(p => p.GetAttributes().IsEmpty))
                    return;
                var captures = handler.Parameters.SelectMany(p => p.GetAttributes()
                    .Where(a => capture != null && Equal(a.AttributeClass, capture)).Select(a => (Parameter: p, Attribute: a))).ToArray();
                var shares = handler.Parameters.SelectMany(p => p.GetAttributes()
                    .Where(a => share != null && Equal(a.AttributeClass, share)).Select(a => (Parameter: p, Attribute: a))).ToArray();
                if (handler.GetAttributes().IsEmpty && captures.Length == 0 && shares.Length == 0) return;
                void Flag(DiagnosticDescriptor rule, params object[] args) =>
                    ctx.ReportDiagnostic(Diagnostic.Create(rule, handler.Locations.FirstOrDefault(), args));
                var patches = handler.GetAttributes().Where(IsPatch).ToArray();
                var markers = handler.GetAttributes().Where(a => pattern != null && Equal(a.AttributeClass, pattern)).ToArray();
                bool byPattern = patches is [var transform] && (Equal(transform.AttributeClass, expression) || Equal(transform.AttributeClass, wrap)) &&
                    transform.ConstructorArguments.Length == 1;
                var definitions = handler.GetAttributes().Where(a => definition != null && Equal(a.AttributeClass, definition)).ToArray();
                if (byPattern || markers.Length != 0 || definitions.Length != 0)
                {
                    string error = "Pair one Expression with ModifyExpressionValue(method) or WrapOperation(method) and omit member filters.";
                    if (!byPattern || markers.Length != 1 || patches[0].NamedArguments.Any(p => ExpressionPattern.ConflictingOption(p.Key)) ||
                        !ExpressionPattern.TryParse(markers[0].ConstructorArguments.FirstOrDefault().Value as string, out var parsed, out error, definitions.Select(ExpressionSymbol)))
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(ExpressionRule,
                            AtAttribute(markers.FirstOrDefault() ?? definitions.FirstOrDefault() ?? patches[0], ctx.CancellationToken), handler.Name, error));
                        return;
                    }
                    if (parsed.Target.Comparison && handler.ReturnType.SpecialType != SpecialType.System_Boolean)
                    {
                        Flag(Transform, handler.Name);
                        return;
                    }
                }
                var slices = handler.GetAttributes().Where(a => sliceType != null && Equal(a.AttributeClass, sliceType)).ToArray();
                var alternatives = handler.GetAttributes().Where(a => alsoAt != null && Equal(a.AttributeClass, alsoAt)).ToArray();
                var extras = handler.GetAttributes().Where(a => also != null && Equal(a.AttributeClass, also)).ToArray();
                bool Alternate(IMethodSymbol m) => surrogate != null && m.GetAttributes().Any(a => Equal(a.AttributeClass, surrogate));
                bool fallback = Alternate(handler);
                if (fallback)
                {
                    var primary = type.GetMembers(handler.Name).OfType<IMethodSymbol>()
                        .Where(m => !Alternate(m) && m.GetAttributes().Any(IsPatch)).ToArray();
                    if (primary.Length != 1 || primary[0].IsStatic != handler.IsStatic || patches.Length != 0 ||
                        slices.Length != 0 || alternatives.Length != 0 || extras.Length != 0 ||
                        handler.GetAttributes().Any(a => Declaration(a) || Equal(a.AttributeClass, group)))
                    {
                        Flag(Surrogate, handler.Name);
                        return;
                    }
                    patches = primary[0].GetAttributes().Where(IsPatch).ToArray();
                }
                if (patches.Length != 1)
                {
                    if (captures.Length > 0) Flag(Capture, handler.Name);
                    else if (shares.Length > 0) Flag(Share, handler.Name);
                    else if (alternatives.Length != 0) Flag(Selector, handler.Name);
                    else if (extras.Length != 0) Flag(Target, handler.Name);
                    else if (slices.Length != 0) Flag(SliceRule, handler.Name, "a slice needs a single patch");
                    return;
                }
                var patchAttribute = patches[0];
                if (!alternatives.Concat(extras).Append(patchAttribute).All(ValidTypeLists))
                {
                    Flag(GenericRule, handler.Name);
                    return;
                }
                int anchor = Equal(patchAttribute.AttributeClass, inject) &&
                    patchAttribute.ConstructorArguments is [_, { Value: int code }] ? code : -1;
                if (fallback && (anchor is not (0 or 1 or 8) && !Equal(patchAttribute.AttributeClass, direct) ||
                    patchAttribute.ConstructorArguments.FirstOrDefault().Value is ".ctor" or ".cctor"))
                {
                    Flag(Surrogate, handler.Name);
                    return;
                }
                if (Number(patchAttribute, "AssignmentWindow", 1) < 1 ||
                    anchor != 11 && patchAttribute.NamedArguments.Any(p => p.Key is "AssignmentWindow" or "RequireStore"))
                {
                    Flag(Selector, handler.Name);
                    return;
                }
                if (!ValidStringFilter(patchAttribute, anchor) ||
                    alternatives.Any(a => !ValidStringFilter(a, a.ConstructorArguments.FirstOrDefault().Value as int? ?? -1)))
                {
                    Flag(Selector, handler.Name);
                    return;
                }
                var callbackId = patchAttribute.NamedArguments.FirstOrDefault(p => p.Key == "Id");
                var cancel = patchAttribute.NamedArguments.FirstOrDefault(p => p.Key == "CancelOnSet");
                bool cancelInvoke = anchor == 2 && HasFlag(patchAttribute, "Cancellable");
                if (callbackId.Key != null && (callbackId.Value.Value is not string label ||
                        string.IsNullOrWhiteSpace(label) || label.Any(char.IsControl)) ||
                    (callbackId.Key != null && !cancelInvoke || cancel.Key != null) && anchor is not (0 or 1 or 8) ||
                    cancel.Value.Value is true && (anchor is not (1 or 8) ||
                        !patchAttribute.NamedArguments.Any(p => p.Key == "Cancellable" && p.Value.Value is true) ||
                        handler.Parameters.LastOrDefault()?.Type is not INamedTypeSymbol { IsGenericType: true }))
                {
                    Flag(CallbackRule, handler.Name);
                    return;
                }
                if (patchAttribute.NamedArguments.Any(p => p.Key == "AtOrdinal" &&
                    (anchor is not (2 or 3 or 4 or 9 or 10 or 11) || p.Value.Value is not int or < -1)) ||
                    alternatives.Any(a => a.ConstructorArguments is not [{ Value: int kind }] ||
                    Number(a, "AtOrdinal", -1) < -1 ||
                    !(anchor == 11 ? kind == 11 : anchor is 2 or 3 or 4 or 9 or 10 && kind is 2 or 3 or 4 or 9 or 10) ||
                    !ValidSelector(a, kind) || kind == 9 && Number(patchAttribute, "Shift", 0) != 0))
                {
                    Flag(Selector, handler.Name);
                    return;
                }
                if (cancelInvoke && alternatives.Any(a => a.ConstructorArguments[0].Value is not 2))
                {
                    Flag(Observer, handler.Name);
                    return;
                }
                if (SliceProblem(slices, patchAttribute, alternatives) is { } problem)
                {
                    Flag(SliceRule, handler.Name, problem);
                    return;
                }
                if (slices.Length != 0 && (anchor == 0 || Equal(patchAttribute.AttributeClass, direct) ||
                    extras.Prepend(patchAttribute).Any(a => a.ConstructorArguments.FirstOrDefault().Value is ".ctor" or ".cctor")) ||
                    slices.Any(a => !ValidBound(a, "From") || !ValidBound(a, "To")))
                {
                    Flag(Selector, handler.Name);
                    return;
                }
                if (anchor == 7 || patchAttribute.NamedArguments.Any(p => p.Key is "Point" or "PointArgument"))
                {
                    var id = patchAttribute.NamedArguments.FirstOrDefault(p => p.Key == "Point").Value.Value as string;
                    if (anchor is 0 or 1 or 8 || string.IsNullOrEmpty(id) ||
                        id.Split('.').Any(part => part.Length == 0 || !char.IsAsciiLetterLower(part[0]) ||
                            part.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-')) ||
                        anchor == 7 && patchAttribute.NamedArguments.Any(p => p.Key is "Owner" or "Member" or "Access" or "CallParameterTypes"))
                    {
                        Flag(PointRule, handler.Name);
                        return;
                    }
                }
                int require = Number(patchAttribute, "Require", 1);
                int allow = Number(patchAttribute, "Allow", -1);
                int expect = Number(patchAttribute, "Expect", -1);
                if (require < 0 || allow != -1 && allow < require || expect < -1)
                {
                    Flag(Counts, handler.Name);
                    return;
                }
                int ordinal = Number(patchAttribute, "Ordinal", -1);
                if (ordinal < -1 || ordinal >= (allow == -1 ? (anchor == 1 ? int.MaxValue : Math.Max(require, 1)) : allow))
                {
                    Flag(Selector, handler.Name);
                    return;
                }
                var selectors = extras.Prepend(patchAttribute).ToArray();
                bool whole = wrapMethod != null && Equal(patchAttribute.AttributeClass, wrapMethod);
                bool vector = modifyArray != null && Equal(patchAttribute.AttributeClass, modifyArray);
                bool multiple = batch != null && Equal(patchAttribute.AttributeClass, batch);
                var parameters = handler.Parameters;
                if (shares.Length != 0)
                {
                    bool result = Equal(patchAttribute.AttributeClass, direct);
                    int first = parameters.Length - shares.Length - (anchor is 0 or 1 or 8 || cancelInvoke ? 1 : 0);
                    var keys = new HashSet<(string?, string)>();
                    static bool ValidId(string? text) => !string.IsNullOrWhiteSpace(text) &&
                        text == text.Trim() && !text.Any(char.IsControl);
                    bool ValidShare(AttributeData item)
                    {
                        var scope = item.NamedArguments.FirstOrDefault(a => a.Key == "Namespace");
                        string? ns = scope.Value.Value as string;
                        return (scope.Key == null || ValidId(ns)) && item.ConstructorArguments is [{ Value: string id }] &&
                            ValidId(id) && keys.Add((ns, id));
                    }
                    if (!result && !Equal(patchAttribute.AttributeClass, inject) ||
                        first < (result || HasFlag(patchAttribute, "CaptureInstance") ? 1 : 0) ||
                        selectors.Any(s => s.ConstructorArguments.FirstOrDefault().Value is ".ctor" or ".cctor") ||
                        shares.Where((s, i) => s.Parameter.Ordinal != first + i || s.Parameter.RefKind is not (RefKind.Ref or RefKind.None) ||
                            InvalidValue(s.Parameter.Type) || !ValidShare(s.Attribute) ||
                            captures.Any(c => c.Parameter.Ordinal == s.Parameter.Ordinal)).Any())
                    {
                        Flag(Share, handler.Name);
                        return;
                    }
                    if (shares.FirstOrDefault(s => s.Parameter.RefKind == RefKind.None).Parameter is { } missing)
                    {
                        MissingRef(ctx, Share, handler, missing);
                        return;
                    }
                    parameters = parameters.RemoveRange(first, shares.Length);
                }
                if (captures.Length != 0)
                {
                    bool callback = Equal(patchAttribute.AttributeClass, inject);
                    int at = callback && patchAttribute.ConstructorArguments is [_, { Value: int n }] ? n : -1;
                    int first = parameters.Length - captures.Length - (at is 1 or 8 || cancelInvoke ? 1 : 0);
                    int skip = patchAttribute.NamedArguments.Any(p =>
                        p.Key is "CaptureInstance" or "CaptureReceiver" && p.Value.Value is true) ? 1 : 0;
                    var slots = new HashSet<int>();
                    var localNames = new HashSet<string>(StringComparer.Ordinal);
                    var typed = new List<(ITypeSymbol Type, int Rank)>();
                    bool ValidCapture(AttributeData attribute, ITypeSymbol parameter)
                    {
                        if (attribute.ConstructorArguments is [{ Value: int slot }])
                            return slot >= 0 && slots.Add(slot) && !attribute.NamedArguments.Any(p => p.Key == "TypeOrdinal");
                        if (attribute.ConstructorArguments is [{ Value: string name }])
                            return ValidLocalName(name) && localNames.Add(name) && !attribute.NamedArguments.Any(p => p.Key == "TypeOrdinal");
                        int rank = Number(attribute, "TypeOrdinal", -1);
                        if (attribute.ConstructorArguments is not [{ Value: ITypeSymbol value }] ||
                            !Equal(value, parameter) || rank < -1 || typed.Any(s => s.Rank == rank && Equal(s.Type, value)))
                            return false;
                        typed.Add((value, rank));
                        return true;
                    }
                    if (!multiple && !vector && at is < 1 or > 11 || first < skip ||
                        selectors.Any(s => s.ConstructorArguments.FirstOrDefault().Value is ".ctor" or ".cctor") ||
                        captures.Where((c, i) => c.Parameter.Ordinal != first + i ||
                            (HasFlag(c.Attribute, "Writable") ? !callback || c.Parameter.RefKind is not (RefKind.Ref or RefKind.None) : c.Parameter.RefKind != RefKind.None) ||
                            InvalidValue(c.Parameter.Type) || !ValidCapture(c.Attribute, c.Parameter.Type)).Any())
                    {
                        Flag(Capture, handler.Name);
                        return;
                    }
                    if (captures.FirstOrDefault(c => HasFlag(c.Attribute, "Writable") && c.Parameter.RefKind == RefKind.None)
                        .Parameter is { } missing)
                    {
                        MissingRef(ctx, Capture, handler, missing);
                        return;
                    }
                    parameters = parameters.RemoveRange(first, captures.Length);
                }
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var selector in selectors)
                {
                    var methodName = selector.ConstructorArguments.FirstOrDefault().Value as string;
                    var parameterTypes = selector.NamedArguments.FirstOrDefault(p => p.Key == "ParameterTypes");
                    string signature = "";
                    if (parameterTypes.Key != null)
                    {
                        if (parameterTypes.Value is not { Kind: TypedConstantKind.Array, IsNull: false } ||
                            parameterTypes.Value.Values.Any(t => t.Value is not ITypeSymbol))
                        {
                            Flag(Target, handler.Name);
                            return;
                        }
                        signature = "(" + string.Join(",", parameterTypes.Value.Values.Select(t =>
                            ((ITypeSymbol)t.Value!).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))) + ")";
                    }
                    var typeArgs = MethodArguments(selector);
                    if (typeArgs.Length > 0)
                        signature = "<" + string.Join(",", typeArgs.Select(t =>
                            t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))) + ">" + signature;
                    if (string.IsNullOrWhiteSpace(methodName) || !seen.Add(methodName + signature))
                    {
                        Flag(Target, handler.Name);
                        return;
                    }
                    if (methodName is not (".ctor" or ".cctor")) continue;
                    if (!Equal(patchAttribute.AttributeClass, inject) ||
                        patchAttribute.ConstructorArguments is not [_, { Value: 1 }] ||
                        patchAttribute.NamedArguments.Any(p => p.Key == "Cancellable" && p.Value.Value is true) ||
                        methodName == ".cctor" && (!handler.IsStatic || handler.Parameters is not [{ RefKind: RefKind.None }] ||
                            (!Equal(handler.Parameters[0].Type, plain) && !Equal(handler.Parameters[0].Type, stack)) || signature is not ("" or "()") ||
                            patchAttribute.NamedArguments.Any(p => p.Key == "CaptureInstance" && p.Value.Value is true)))
                    {
                        Flag(Constructor, handler.Name);
                        return;
                    }
                }
                bool mergedInstance = !handler.IsStatic && Merging(type);
                var origin = patchAttribute;
                var attr = origin.AttributeClass;
                bool creates = origin.ConstructorArguments is [_, { Value: ITypeSymbol }, { Value: ".ctor" }, ..];
                if (creates && (!Creatable(origin.ConstructorArguments[1].Value) ||
                    origin.NamedArguments.Any(p => p.Key == "CaptureReceiver" && p.Value.Value is true)))
                {
                    Flag(Creation, handler.Name);
                    return;
                }
                bool constant = literal != null && Equal(attr, literal);
                bool redirectAccess = redirect != null && Equal(attr, redirect) &&
                    (origin.ConstructorArguments.Length == 4 || origin.ConstructorArguments is [_, _, { Kind: TypedConstantKind.Enum }]);
                var callRule = modifyArg != null && Equal(attr, modifyArg) ? ArgumentCall :
                    redirect != null && Equal(attr, redirect) && !redirectAccess ? RedirectCall :
                    condition != null && Equal(attr, condition) ? ConditionCall :
                    changeReceiver != null && Equal(attr, changeReceiver) ? ReceiverCall : null;
                if (attr == null || callRule == null && !constant && !redirectAccess && !whole && !vector && !multiple && !(Equal(attr, inject) || Equal(attr, wrap) ||
                    Equal(attr, expression) || Equal(attr, variable) || Equal(attr, direct))) return;
                var owner = type.GetAttributes().FirstOrDefault(IsMixin);
                bool badShape = owner == null || type.DeclaredAccessibility != Accessibility.Public || type.ContainingType != null ||
                    type.Arity != 0 || (!mergedInstance && (handler.DeclaredAccessibility != Accessibility.Public || !handler.IsStatic)) ||
                    handler.IsAsync || handler.IsGenericMethod ||
                    handler.IsVararg || handler.IsExtern || handler.IsAbstract ||
                    handler.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() ==
                        "System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute");
                if (mergedInstance && ((!Equal(origin.AttributeClass, inject) && !Equal(origin.AttributeClass, direct)) ||
                    origin.ConstructorArguments is [_, { Value: 2 or 3 or 4 or 5 or 6 or 7 or 9 or 10 or 11 }] ||
                    origin.NamedArguments.Any(kv => kv.Key == "CaptureInstance" && kv.Value.Value is true)))
                {
                    Flag(Receiver, handler.Name);
                    return;
                }
                bool resultTransform = Equal(origin.AttributeClass, direct);
                bool instruction = !whole && !Equal(origin.AttributeClass, inject) && !resultTransform;
                bool failed = false;
                void Reject(DiagnosticDescriptor rule)
                {
                    failed = true;
                    Flag(rule, handler.Name);
                }
                if (callRule != null)
                {
                    var issue = InvalidCall(lookup, origin, handler, callRule, badShape, require == 0);
                    if (issue != null)
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(callRule,
                            AtAttribute(origin, ctx.CancellationToken), handler.Name, issue));
                        return;
                    }
                }
                else if (constant)
                {
                    if (badShape || origin.ConstructorArguments is not [_, { IsNull: false, Type: { } value }] ||
                        parameters is not [{ RefKind: RefKind.None }] || !Equal(value, parameters[0].Type) ||
                        !Equal(value, handler.ReturnType) || handler.ReturnsByRef || handler.ReturnsByRefReadonly)
                        Reject(LiteralTransform);
                }
                else if (redirectAccess)
                {
                    if (badShape || !ValidAccessRedirect(origin, handler)) Reject(AccessRedirect);
                }
                else if (vector)
                {
                    if (badShape || !ValidVector(origin, handler, parameters)) Reject(Vector);
                }
                else if (whole)
                {
                    if (badShape || !ValidOperationSignature(ctx.Compilation, handler, true) || slices.Length > 0) Reject(Whole);
                }
                else if (multiple)
                {
                    if (!ValidOperationSelector(origin, false)) Reject(Selector);
                    else if (badShape || !handler.ReturnsVoid || !ValidBatch(origin, parameters)) Reject(Batch);
                }
                else if (instruction)
                {
                    bool wrapper = Equal(origin.AttributeClass, wrap);
                    if (!byPattern && !ValidOperationSelector(origin, Equal(origin.AttributeClass, variable)) ||
                        Equal(origin.AttributeClass, variable) && origin.ConstructorArguments is [_, { Value: ITypeSymbol selected }, _] &&
                        !Equal(selected, handler.ReturnType))
                        Reject(Selector);
                    else if (badShape || !ValidOperationSignature(ctx.Compilation, handler, wrapper, byPattern))
                        Reject(wrapper ? Wrapper : Transform);
                }
                else if (owner == null || badShape || (!resultTransform && !handler.ReturnsVoid)) Reject(Shape);
                if (failed || owner == null || Targets(owner, ctx.Compilation) is not { } owners) return;
                var overloads = !instruction && !whole && !fallback && (anchor is 0 or 1 or 8 || resultTransform)
                    ? type.GetMembers(handler.Name).OfType<IMethodSymbol>().Where(Alternate).ToArray() : [];
                if (fallback || overloads.Length > 0)
                {
                    if (resultTransform ? handler.ReturnsVoid || handler.ReturnsByRef || handler.ReturnsByRefReadonly ||
                            parameters is not [{ RefKind: RefKind.None } value, ..] || !Equal(handler.ReturnType, value.Type) ||
                            parameters.Any(p => p.RefKind != RefKind.None)
                        : parameters.IsEmpty || parameters[^1].RefKind != RefKind.None ||
                            parameters[^1].Type is not INamedTypeSymbol info ||
                            !(Equal(info, plain) || Equal(info, stack) || Equal(info.OriginalDefinition, generic) ||
                                Equal(info.OriginalDefinition, stackGeneric)))
                    {
                        Flag(Surrogate, handler.Name);
                        return;
                    }
                    if (fallback) return; // The primary examines the whole overload set once per target.
                }
                bool AcceptsReceiver(ITypeSymbol receiver, INamedTypeSymbol target) =>
                    Equal(receiver, target) || owners.Length > 1 && receiver is INamedTypeSymbol { IsGenericType: false } &&
                    ctx.Compilation.ClassifyCommonConversion(target, receiver) is { IsReference: true, IsImplicit: true };
                int point = instruction ? -1 : whole ? 0 : resultTransform ? 1 : origin.ConstructorArguments[1].Value as int? ?? -1;
                // Mirror the At values without loading the contracts assembly.
                bool site = point is 2 or 3 or 4 or 5 or 6 or 7 or 9 or 10 or 11;
                if (site && !ValidSelector(origin, point) ||
                    !instruction && !site && (point is not (0 or 1 or 8) || origin.NamedArguments.Any(p => p.Key is
                        "Owner" or "Member" or "Shift" or "Access" or "CallParameterTypes" or "Jump" or "Constant" || p.Key == "Ordinal" && point != 1)))
                {
                    Flag(Selector, handler.Name);
                    return;
                }
                var checkedMethods = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
                foreach (var target in owners)
                    foreach (var selector in selectors) CheckTarget(target, selector);

                void CheckTarget(INamedTypeSymbol target, AttributeData selector)
                {
                    string name = (string)selector.ConstructorArguments[0].Value!;
                    var view = lookup.Inspect(target);
                    var candidates = view.Methods(name).ToArray();
                    var typeArgs = MethodArguments(selector);
                    var location = AtAttribute(selector, ctx.CancellationToken);
                    if ((target.IsGenericType || typeArgs.Length > 0) &&
                        (name is ".ctor" or ".cctor" || whole || Equal(attr, wrap)))
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(Closed, location, target.ToDisplayString(),
                            whole ? "WrapMethod" : Equal(attr, wrap) ? "WrapOperation" : "a constructor"));
                        return;
                    }
                    if (name == ".cctor" && candidates.Length == 0) return; // May be synthesized by LifecyclePlan.
                    if (view.Complete && candidates.Length != 0 && candidates.All(m => m.Arity != typeArgs.Length))
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(GenericRule,
                            AtAttribute(selector, ctx.CancellationToken, "GenericArguments"), handler.Name));
                        return;
                    }
                    var methods = candidates.Where(m => m.Arity == typeArgs.Length)
                        .Select(m => typeArgs.Length == 0 ? m : m.Construct(typeArgs)).ToArray();
                    var signature = selector.NamedArguments.FirstOrDefault(p => p.Key == "ParameterTypes").Value;
                    if (signature is { Kind: TypedConstantKind.Array, IsNull: false })
                        methods = methods.Where(m => m.Parameters.Length == signature.Values.Length &&
                            m.Parameters.Zip(signature.Values).All(p => Equal(p.First.Type, p.Second.Value as ITypeSymbol))).ToArray();
                    bool instance = HasFlag(origin, "CaptureInstance");
                    if (methods.Length > 1)
                    {
                        var fix = owners.Length == 1 && selectors.Length == 1 && !instruction && !whole && overloads.Length == 0 &&
                            signature.Kind != TypedConstantKind.Array && !site && !instance && captures.Length == 0 && shares.Length == 0
                            ? OverloadFix(ctx, methods, handler, resultTransform, plain, generic, stack, stackGeneric) : null;
                        ctx.ReportDiagnostic(Diagnostic.Create(Ambiguous, location, fix, name, MemberLookup.Candidates(methods)));
                        return;
                    }
                    if (methods.Length == 0)
                    {
                        if (view.Complete && require > 0)
                            ctx.ReportDiagnostic(Diagnostic.Create(MissingTarget, location,
                                target.ToDisplayString(), name, MemberLookup.Candidates(candidates)));
                        return;
                    }
                    var method = methods[0];
                    if (method.IsGenericMethod && Violation(ctx.Compilation, method) is { } issue)
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(Constraint, AtAttribute(selector, ctx.CancellationToken, "GenericArguments"),
                            issue.Argument.ToDisplayString(), issue.Requirement, issue.Parameter.Name, method.ToDisplayString()));
                        return;
                    }
                    if (!checkedMethods.Add(method))
                    {
                        Flag(Target, handler.Name);
                        return;
                    }
                    if (!whole && UnsupportedReason(method) is { } unsupported)
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(Unsupported, location, method.ToDisplayString(), unsupported));
                        return;
                    }
                    if (instruction)
                    {
                        if (byPattern && !Equal(attr, wrap) && parameters.Length > 1 && (parameters.Length != method.Parameters.Length + 1 ||
                            !parameters.Skip(1).Zip(method.Parameters).All(p => Equal(p.First.Type, p.Second.Type))))
                            Flag(Arguments, handler.Name, name);
                        return;
                    }
                    if (overloads.Length != 0)
                    {
                        bool Fits(IMethodSymbol candidate)
                        {
                            var input = candidate.Parameters.Where(p => !p.GetAttributes().Any(a =>
                                Equal(a.AttributeClass, capture) || Equal(a.AttributeClass, share))).ToImmutableArray();
                            if (resultTransform) return ValidReturnTransform(candidate, method, input);
                            if (input.IsEmpty || !candidate.ReturnsVoid || input[^1].RefKind != RefKind.None ||
                                !(Equal(input[^1].Type, method.ReturnsVoid ? plain : generic.Construct(method.ReturnType)) ||
                                  Equal(input[^1].Type, method.ReturnsVoid ? stack : stackGeneric?.Construct(method.ReturnType))))
                                return false;
                            if (instance && (method.IsStatic || input.Length < 2 || input[0].RefKind != RefKind.None ||
                                !AcceptsReceiver(input[0].Type, target))) return false;
                            int skip = instance ? 1 : 0;
                            return input.Length == 1 + skip || input.Length == 1 + skip + method.Parameters.Length &&
                                input.Skip(skip).Zip(method.Parameters).All(p => Equal(p.First.Type, p.Second.Type) &&
                                    (p.First.RefKind == RefKind.None || point == 0 && p.First.RefKind == RefKind.Ref));
                        }
                        if (!Fits(handler))
                        {
                            var matches = overloads.Where(Fits).ToArray();
                            // Local layout is only known in the game image.
                            if (matches.Length == 0 || matches.Length > 1 &&
                                matches.All(m => m.Parameters.All(p => !p.GetAttributes().Any(a => Equal(a.AttributeClass, capture)))))
                                Flag(Surrogate, handler.Name);
                        }
                        return;
                    }
                    if (mergedInstance && method.IsStatic)
                    {
                        Flag(Receiver, handler.Name);
                        return;
                    }
                    if (whole)
                    {
                        int skip = method.IsStatic ? 0 : 1;
                        if (method.IsGenericMethod || method.IsAbstract || method.IsExtern ||
                            method.ReturnsByRef || method.ReturnsByRefReadonly ||
                            !Equal(method.ReturnType, handler.ReturnType) ||
                            parameters.Length != skip + method.Parameters.Length + 1 ||
                            skip == 1 && !Equal(parameters[0].Type, target) ||
                            parameters.Skip(skip).Zip(method.Parameters).Any(pair => pair.Second.RefKind != RefKind.None ||
                                !Equal(pair.First.Type, pair.Second.Type)))
                            Flag(Whole, handler.Name);
                        return;
                    }
                    if (resultTransform)
                    {
                        if (!ValidReturnTransform(handler, method, parameters))
                            Flag(Arguments, handler.Name, name);
                        return;
                    }
                    int offset = instance ? 1 : 0;
                    if (site)
                    {
                        var inputs = parameters;
                        if (cancelInvoke)
                        {
                            var info = method.ReturnsVoid ? plain : generic.Construct(method.ReturnType);
                            var byRef = method.ReturnsVoid ? stack : stackGeneric?.Construct(method.ReturnType);
                            if (inputs.IsEmpty || inputs[^1].RefKind != RefKind.None ||
                                !(Equal(inputs[^1].Type, info) || Equal(inputs[^1].Type, byRef)))
                            {
                                Flag(Observer, handler.Name);
                                return;
                            }
                            inputs = inputs.RemoveAt(inputs.Length - 1);
                        }
                        if (!cancelInvoke && HasFlag(origin, "Cancellable") ||
                            (instance && (method.IsStatic || inputs.IsEmpty || !AcceptsReceiver(inputs[0].Type, target))) ||
                            inputs.Any(p => p.RefKind != RefKind.None) ||
                            (inputs.Length != offset && (inputs.Length != offset + method.Parameters.Length ||
                                inputs.Skip(offset).Zip(method.Parameters).Any(p => !Equal(p.First.Type, p.Second.Type)))))
                            Flag(Observer, handler.Name);
                        return;
                    }
                    var expected = method.ReturnsVoid ? plain : generic.Construct(method.ReturnType);
                    var stackType = method.ReturnsVoid ? stack : stackGeneric?.Construct(method.ReturnType);
                    if (parameters.IsEmpty || parameters[^1].RefKind != RefKind.None ||
                        (!Equal(parameters[^1].Type, expected) && !Equal(parameters[^1].Type, stackType)))
                    {
                        CallbackIssue(ctx, handler, method, expected, stackType, owners.Length == 1 &&
                            selectors.Length == 1 && captures.Length == 0 && shares.Length == 0 && !instance);
                        return;
                    }
                    if (instance && (method.IsStatic || parameters.Length < 2 ||
                        !AcceptsReceiver(parameters[0].Type, target) || parameters[0].RefKind != RefKind.None))
                    {
                        Flag(Arguments, handler.Name, name);
                        return;
                    }
                    var args = parameters.Skip(offset).Take(parameters.Length - 1 - offset).ToArray();
                    if (args.Length != 0 && (args.Length != method.Parameters.Length ||
                        args.Zip(method.Parameters).Any(p => !Equal(p.First.Type, p.Second.Type) ||
                            (p.First.RefKind != RefKind.None && (point != 0 || p.First.RefKind != RefKind.Ref)))))
                        Flag(Arguments, handler.Name, name);
                }
            }, SymbolKind.Method);
        });
    }

    private static int Number(AttributeData attribute, string key, int fallback) =>
        attribute.NamedArguments.FirstOrDefault(p => p.Key == key).Value.Value as int? ?? fallback;

    private static bool ValidStringFilter(AttributeData attr, int point)
    {
        if (!attr.NamedArguments.Any(p => p.Key is "StringArg" or "StringArgIndex")) return true;
        if (attr.NamedArguments.FirstOrDefault(p => p.Key == "StringArg").Value.Value is not string) return false;
        if (point == -1)
        {
            var args = attr.ConstructorArguments;
            if (args.Length < 3 || args[2].Value is not string name || name is ".ctor" or ".cctor" ||
                Number(attr, "Kind", 2) != 2 || args.Length > 3 && args[3].Type?.TypeKind == TypeKind.Enum) return false;
        }
        else if (point is not (2 or 11)) return false;
        int index = Number(attr, "StringArgIndex", -1);
        if (index < -1) return false;
        var types = attr.NamedArguments.FirstOrDefault(p => p.Key == "CallParameterTypes");
        if (types.Key == null) return true;
        if (types.Value.Kind != TypedConstantKind.Array || types.Value.IsNull) return false;
        static bool IsString(TypedConstant p) => p.Value is ITypeSymbol { SpecialType: SpecialType.System_String };
        return index < 0 ? types.Value.Values.Count(IsString) == 1 :
            index < types.Value.Values.Length && IsString(types.Value.Values[index]);
    }

    private static bool ValidShadow(ISymbol member, AttributeData role)
    {
        var declared = role.ConstructorArguments.FirstOrDefault().Value as string;
        var name = declared ?? member.Name;
        var prefix = role.NamedArguments.FirstOrDefault(a => a.Key == "Prefix");
        if (prefix.Key != null)
        {
            if (member is not IMethodSymbol || declared != null || prefix.Value.Value is not string value ||
                string.IsNullOrWhiteSpace(value) || !name.StartsWith(value, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(name[value.Length..])) return false;
            name = name[value.Length..];
        }
        var owner = role.NamedArguments.FirstOrDefault(a => a.Key == "DeclaringType");
        if (owner.Key != null && (owner.Value.Value is not INamedTypeSymbol { TypeKind: TypeKind.Class, IsGenericType: false } ||
            role.NamedArguments.Any(a => a.Key == "SearchBaseTypes" && a.Value.Value is true))) return false;
        var aliases = role.NamedArguments.FirstOrDefault(a => a.Key == "Aliases");
        if (aliases.Key == null) return true;
        var seen = new HashSet<string>(StringComparer.Ordinal) { name };
        return aliases.Value is { IsNull: false, Kind: TypedConstantKind.Array } &&
            aliases.Value.Values.All(a => a.Value is string alias && !string.IsNullOrWhiteSpace(alias) && seen.Add(alias));
    }

    private static bool ValidImplementations(INamedTypeSymbol type, AttributeData[] markers, IMethodSymbol? required = null)
    {
        if (markers.Count(a => a.ConstructorArguments.IsEmpty) != (type.Interfaces.IsEmpty ? 0 : 1)) return false;
        var roots = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var mapped = new Dictionary<ISymbol, string?>(SymbolEqualityComparer.Default);
        bool implemented = required == null || type.AllInterfaces.Any(i => i.GetMembers().OfType<IMethodSymbol>()
            .Any(m => m.MethodKind == MethodKind.Ordinary && Equal(type.FindImplementationForInterfaceMember(m), required)));
        foreach (var contract in type.AllInterfaces) mapped.Add(contract, null);
        foreach (var marker in markers)
        {
            var option = marker.NamedArguments.FirstOrDefault(p => p.Key == "Prefix");
            if (marker.ConstructorArguments.IsEmpty)
            {
                if (option.Key != null) return false;
                continue;
            }
            if (marker.ConstructorArguments is not [{ Value: INamedTypeSymbol { TypeKind: TypeKind.Interface } root }] ||
                !roots.Add(root) || option.Value.Value is not string prefix || string.IsNullOrWhiteSpace(prefix)) return false;
            foreach (var contract in root.AllInterfaces.Prepend(root))
            {
                if (!ValidContract(contract) || mapped.TryGetValue(contract, out string? existing) && existing != prefix)
                    return false;
                mapped[contract] = prefix;
                foreach (var slot in contract.GetMembers().OfType<IMethodSymbol>())
                {
                    string? accessor = slot.AssociatedSymbol == null ? null : slot.Name.Insert(slot.Name.IndexOf('_') + 1, prefix);
                    bool Compatible(IMethodSymbol m) =>
                        (m.MethodKind == MethodKind.Ordinary && m.Name == prefix + slot.Name ||
                         m.MethodKind == slot.MethodKind && m.Name == accessor) && !m.IsStatic &&
                        !m.IsVirtual && !m.IsOverride && !m.IsAbstract && !m.IsExtern && !m.IsAsync && !m.IsGenericMethod &&
                        !m.ReturnsByRef && !m.ReturnsByRefReadonly && Equal(m.ReturnType, slot.ReturnType) &&
                        m.Parameters.Length == slot.Parameters.Length && m.Parameters.Zip(slot.Parameters)
                            .All(pair => pair.First.RefKind == RefKind.None && Equal(pair.First.Type, pair.Second.Type));
                    if (type.GetMembers().OfType<IMethodSymbol>().Count(Compatible) != 1) return false;
                    if (required != null && required.MethodKind == MethodKind.Ordinary && Compatible(required)) implemented = true;
                }
            }
        }
        return implemented;
    }

    private static bool ValidContract(INamedTypeSymbol contract)
    {
        if (contract.DeclaredAccessibility != Accessibility.Public || contract.ContainingType != null ||
            contract.IsUnboundGenericType || contract.TypeArguments.Any(t => t is ITypeParameterSymbol || InvalidValue(t))) return false;
        foreach (var symbol in contract.GetMembers())
        {
            if (symbol is INamedTypeSymbol) continue;
            if (symbol.IsStatic || !symbol.IsAbstract || symbol.DeclaredAccessibility != Accessibility.Public) return false;
            if (symbol is IPropertySymbol or IEventSymbol) continue;
            if (symbol is not IMethodSymbol method || method.IsGenericMethod || method.IsInitOnly ||
                method.MethodKind is not (MethodKind.Ordinary or MethodKind.PropertyGet or MethodKind.PropertySet or
                    MethodKind.EventAdd or MethodKind.EventRemove) ||
                method.ReturnsByRef || method.ReturnsByRefReadonly || method.ReturnType.IsRefLikeType ||
                method.Parameters.Any(p => p.RefKind != RefKind.None || p.Type.IsRefLikeType)) return false;
        }
        return true;
    }

    private static ExpressionPattern.Symbol ExpressionSymbol(AttributeData attribute)
    {
        TypedConstant Read(string key) => attribute.NamedArguments.FirstOrDefault(p => p.Key == key).Value;
        string? Name(string key) => Read(key) is { Type: not null } value ? value.Value as string ?? "" : null;
        var types = Read("ParameterTypes");
        var type = Read("Type");
        bool invalid = type.Type != null && (type.Value is not ITypeSymbol t || InvalidValue(t) || t.SpecialType == SpecialType.System_Void);
        int? arity = types.Type == null ? null :
            types.IsNull || types.Values.Any(t => t.Value == null) ? -1 : types.Values.Length;
        return new(invalid ? "" : attribute.ConstructorArguments.FirstOrDefault().Value as string ?? "",
            Read("Argument").Value as int?, Read("Local").Value as int?, type.Type != null, Name("Field"), Name("Method"), arity);
    }

    private static bool ValidLocalName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name == name.Trim() && !name.Any(char.IsControl);

    private static bool ValidOperationSelector(AttributeData attr, bool local)
    {
        int Option(string name, int fallback) =>
            attr.NamedArguments.FirstOrDefault(p => p.Key == name).Value.Value as int? ?? fallback;
        if (local)
            return (attr.ConstructorArguments is [_, { Value: int slot }, { Value: 0 or 1 }] && slot >= 0 ||
                    attr.ConstructorArguments is [_, { Value: string name }, { Value: 0 or 1 }] && ValidLocalName(name)) &&
                !attr.NamedArguments.Any(p => p.Key == "TypeOrdinal") ||
                attr.ConstructorArguments is [_, { Value: ITypeSymbol type }, { Value: 0 or 1 }] &&
                !InvalidValue(type) && Option("TypeOrdinal", -1) >= -1;
        if (attr.AttributeClass?.Name == "WrapOperationAttribute" &&
            attr.ConstructorArguments is [_, { Value: IArrayTypeSymbol { IsSZArray: true } }, { Value: 0 or 1 }]
                or [_, { Value: ITypeSymbol }, { Value: string }, { Value: 0 or 1 }])
            return !attr.NamedArguments.Any(a => a.Key is "CallParameterTypes" or "CallGenericArguments" or "StringArg" or "StringArgIndex");
        return attr.ConstructorArguments is [_, { Value: ITypeSymbol }, { Value: string member }] &&
            !string.IsNullOrWhiteSpace(member) && Option("Kind", 2) switch
            {
                2 => member != ".cctor" && (member != ".ctor" || !attr.NamedArguments.Any(p => p.Key == "Kind")),
                4 => member == ".ctor",
                3 => !attr.NamedArguments.Any(p => p.Key == "CallParameterTypes"),
                _ => false
            };
    }

    private static bool Creatable(object? owner) =>
        owner is INamedTypeSymbol { TypeKind: TypeKind.Class, IsGenericType: false, IsAbstract: false };

    private static bool ValidAccessRedirect(AttributeData attr, IMethodSymbol handler)
    {
        var args = handler.Parameters;
        if (handler.ReturnsByRef || handler.ReturnsByRefReadonly || InvalidValue(handler.ReturnType) ||
            attr.NamedArguments.Any(p => p.Key == "CallParameterTypes") ||
            args.Any(p => p.RefKind != RefKind.None || InvalidValue(p.Type))) return false;
        if (attr.ConstructorArguments is [_, { Value: IArrayTypeSymbol { IsSZArray: true } array }, { Value: 0 or 1 }])
        {
            bool read = attr.ConstructorArguments[2].Value is 0;
            return args.Length == (read ? 2 : 3) && Equal(args[0].Type, array) &&
                args[1].Type.SpecialType == SpecialType.System_Int32 &&
                (read ? Equal(handler.ReturnType, array.ElementType) : handler.ReturnsVoid && Equal(args[2].Type, array.ElementType));
        }
        if (attr.ConstructorArguments is not [_, { Value: INamedTypeSymbol owner }, { Value: string name }, { Value: 0 or 1 }] ||
            string.IsNullOrWhiteSpace(name) || name is ".ctor" or ".cctor" || owner.IsUnboundGenericType) return false;
        bool write = attr.ConstructorArguments[3].Value is 1;
        int receiver = args.Length - (write ? 1 : 0);
        if (write != handler.ReturnsVoid || receiver is not (0 or 1) || receiver == 1 && !Equal(args[0].Type, owner))
            return false;
        // Missing private metadata and optional targets are checked against the actual binary by the weaver.
        var field = owner.GetMembers(name).OfType<IFieldSymbol>().FirstOrDefault();
        return field == null || !field.IsConst && !field.IsVolatile && !(write && field.IsReadOnly) &&
            field.IsStatic == (receiver == 0) && (field.IsStatic || !owner.IsValueType) &&
            Equal(field.Type, write ? args[^1].Type : handler.ReturnType);
    }

    private static bool ValidVector(AttributeData attr, IMethodSymbol handler, ImmutableArray<IParameterSymbol> args)
    {
        if (attr.ConstructorArguments is not [_, { Value: IArrayTypeSymbol { IsSZArray: true } array }, { Value: 0 or 1 }] ||
            handler.ReturnsByRef || handler.ReturnsByRefReadonly || args.Length is not (1 or 3) ||
            args.Any(a => a.RefKind != RefKind.None) || InvalidValue(array.ElementType) ||
            !Equal(handler.ReturnType, array.ElementType) || !Equal(args[^1].Type, array.ElementType)) return false;
        return args.Length == 1 || Equal(args[0].Type, array) && args[1].Type.SpecialType == SpecialType.System_Int32;
    }

    private static bool InvalidValue(ITypeSymbol type) =>
        type.IsRefLikeType || type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer;

    private static bool ValidBatch(AttributeData patch, ImmutableArray<IParameterSymbol> parameters)
    {
        int skip = patch.NamedArguments.Any(p => p.Key == "CaptureReceiver" && p.Value.Value is true) ? 1 : 0;
        if (parameters.Length <= skip || skip > 0 && (parameters[0].RefKind != RefKind.None ||
            !Equal(parameters[0].Type, patch.ConstructorArguments[1].Value as ITypeSymbol))) return false;
        var inputs = parameters.Skip(skip);
        if (inputs.Any(p => p.RefKind != RefKind.Ref || InvalidValue(p.Type))) return false;
        var signature = patch.NamedArguments.FirstOrDefault(p => p.Key == "CallParameterTypes");
        return signature.Key == null || signature.Value is { Kind: TypedConstantKind.Array, IsNull: false } &&
            signature.Value.Values.Length == parameters.Length - skip && inputs.Zip(signature.Value.Values)
                .All(p => Equal(p.First.Type, p.Second.Value as ITypeSymbol));
    }

    // Validate the declaration alone. Resolving an instruction requires the full host IL.
    private static bool ValidOperationSignature(Compilation compilation, IMethodSymbol handler, bool wrapper, bool byPattern = false)
    {
        var args = handler.Parameters;
        if (args.IsEmpty || handler.ReturnsByRef || handler.ReturnsByRefReadonly ||
            args.Any(p => p.RefKind != RefKind.None || p.Type.IsRefLikeType)) return false;
        if (!wrapper) return (byPattern || args.Length == 1) && !handler.ReturnsVoid && Equal(args[0].Type, handler.ReturnType);
        int inputs = args.Length - 1;
        if (inputs > 16 || args[^1].Type is not INamedTypeSymbol next) return false;
        int arity = inputs + (handler.ReturnsVoid ? 0 : 1);
        string family = handler.ReturnsVoid ? "System.Action" : "System.Func";
        string metadata = arity == 0 ? family : $"{family}`{arity}";
        if (!Equal(next.OriginalDefinition, compilation.GetTypeByMetadataName(metadata))) return false;
        for (int i = 0; i < inputs; i++)
            if (!Equal(next.TypeArguments[i], args[i].Type)) return false;
        return handler.ReturnsVoid || Equal(next.TypeArguments[^1], handler.ReturnType);
    }

    private static bool ValidLiteral(AttributeData attr, string key)
    {
        var literal = attr.NamedArguments.FirstOrDefault(p => p.Key == key);
        return literal.Key == null || literal.Value.IsNull ||
            literal.Value.Kind == TypedConstantKind.Primitive && literal.Value.Value is int or long or float or double or string;
    }

    private static string? SliceProblem(AttributeData[] slices, AttributeData patch, AttributeData[] alternatives)
    {
        static string? Id(AttributeData a, string key)
        {
            foreach (var (name, value) in a.NamedArguments)
                if (name == key)
                    return value.Value is string id && id == id.Trim() && !id.Any(char.IsControl) ? id : null;
            return "";
        }
        static string Label(string id) => id.Length == 0 ? "(default)" : $"'{id}'";
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var slice in slices)
        {
            string? id = Id(slice, "Id");
            if (id == null) return "invalid Id";
            if (!names.Add(id)) return $"duplicate slice {Label(id)}";
            if (!slice.NamedArguments.Any(p => p.Key.StartsWith("From", StringComparison.Ordinal) ||
                p.Key.StartsWith("To", StringComparison.Ordinal))) return $"{Label(id)} needs a boundary";
        }
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var selector in alternatives.Prepend(patch))
        {
            string? id = Id(selector, "Slice");
            if (id == null) return "invalid Slice reference";
            if (id.Length != 0 && !names.Contains(id)) return $"unknown slice {Label(id)}";
            used.Add(id);
        }
        foreach (string name in names)
            if (!used.Contains(name)) return $"unused slice {Label(name)}";
        return null;
    }

    private static bool ValidBound(AttributeData attr, string side)
    {
        int kind = Number(attr, side + "Kind", 2);
        bool Has(string name) => attr.NamedArguments.Any(p => p.Key == side + name);
        if (!attr.NamedArguments.Any(p => p.Key.StartsWith(side, StringComparison.Ordinal))) return true;
        if (Number(attr, side + "Ordinal", -1) < -1 || Number(attr, side + "Shift", 0) is not (0 or 1) ||
            kind != 9 && Has("Jump") || kind != 10 && Has("Constant")) return false;
        if (kind is not (9 or 10))
        {
            object? Value(string name) => attr.NamedArguments.FirstOrDefault(p => p.Key == side + name).Value.Value;
            if (Value("Owner") is not ITypeSymbol owner) return false;
            if (kind is 5 or 6)
                return owner is IArrayTypeSymbol { IsSZArray: true } && !Has("") && !Has("Access") && !Has("ParameterTypes");
            if (kind == 4) return !Has("Access") && Value("") is null or ".ctor";
            return Value("") is string member && !string.IsNullOrWhiteSpace(member) &&
                (kind == 2 && !Has("Access") || kind == 3 && !Has("ParameterTypes") && Number(attr, side + "Access", 0) is 0 or 1);
        }
        return !Has("") && !Has("Owner") && !Has("Access") && !Has("ParameterTypes") &&
            Number(attr, side + "Jump", 0) is >= 0 and <= 10 && ValidLiteral(attr, side + "Constant");
    }

    private static bool ValidSelector(AttributeData attr, int point)
    {
        object? Value(string key) => attr.NamedArguments.FirstOrDefault(p => p.Key == key).Value.Value;
        if (Value("Shift") is not (null or 0 or 1)) return false;
        if (attr.NamedArguments.Any(p => p.Key == "Jump" && point != 9 || p.Key == "Constant" && point != 10))
            return false;
        if (point is 9 or 10)
        {
            if (attr.NamedArguments.Any(p => p.Key is "Owner" or "Member" or "Access" or "CallParameterTypes"))
                return false;
            if (point == 9) return Number(attr, "Shift", 0) == 0 && Number(attr, "Jump", 0) is >= 0 and <= 10;
            return ValidLiteral(attr, "Constant");
        }
        if (point == 11 && Number(attr, "Shift", 1) != 1) return false;
        if (point == 7) return true;
        if (point is 5 or 6)
            return Value("Owner") is IArrayTypeSymbol { IsSZArray: true } array && !InvalidValue(array.ElementType) &&
                !attr.NamedArguments.Any(p => p.Key is "Member" or "CallParameterTypes" or "Access");
        if (point == 4)
            return Creatable(Value("Owner")) && Value("Member") is null or ".ctor" && Value("Access") == null;
        return Value("Owner") is ITypeSymbol && Value("Member") is string member && !string.IsNullOrWhiteSpace(member)
            && (point is 2 or 11 ? Value("Access") == null :
                (Value("Access") is null or 0 or 1) && !attr.NamedArguments.Any(p => p.Key == "CallParameterTypes"));
    }

    private static bool Equal(ISymbol? a, ISymbol? b) =>
        a is ITypeSymbol x && b is ITypeSymbol y ? MemberLookup.Same(x, y) : SymbolEqualityComparer.Default.Equals(a, b);
}
