using System.Text.Json.Serialization;
using Mono.Cecil;

namespace Astra.Mixin.Weaver;

/// <summary>One selector's scope. Offsets describe filtered matches before the shared Ordinal.
/// InvokeAssign lists source calls. A missing target has no resolved range.</summary>
public sealed record SliceBindingReport(string Id, string Selector, string? From, string? To,
    SliceRange? Range, int[] CandidateOffsets)
{
    public override string ToString()
    {
        string range = Range == null ? "(missing)" : $"IL_{Range.StartOffset:X4}..IL_{Range.EndOffset:X4}";
        string hits = string.Join(", ", CandidateOffsets.Select(o => $"IL_{o:X4}"));
        return $"Slice {(Id.Length == 0 ? "(default)" : Id)} {range} · {Selector} · " +
            $"from={From ?? "(start)"} to={To ?? "(end)"} · candidates=[{hits}]";
    }
}

/// <summary>One requested binding, including optional misses. Candidates are counted before Ordinal.</summary>
public sealed record SelectionReport(string Mod, string Id, string Handler, string TargetAssembly, string TargetType,
    string Method, string? Signature, string? Target, int Require, int Expect, int Allow, int Ordinal,
    int Candidates, int Selected, string? Group)
{
    [JsonRequired] public InjectionPointReport? CustomPoint { get; init; }
    [JsonRequired] public string? PointSpec { get; init; }
    /// <summary>Original declaration when Handler is a selected Surrogate overload.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PrimaryHandler { get; init; }
    [JsonRequired] public SliceBindingReport[] Slices { get; init; } = [];
    [JsonRequired] public string? SliceSha256 { get; init; }
    internal static string? Digest(SliceBindingReport[] slices) => slices.Length == 0 ? null :
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(slices)));
    [JsonIgnore] public bool ExpectationMissed => Expect >= 0 && Candidates != Expect;
    [JsonIgnore] public string Selector => $"{TargetType}::{Method}{Signature}";
    internal AuditFinding ExpectationFinding() => new(FindingSeverity.Info, "AM197",
        $"Expected {Expect} candidate(s) for {Selector}, found {Candidates}. The hard bounds are satisfied.",
        TargetAssembly, Target ?? Selector, Mod: Mod, Id: Id, Handler: Handler);
}

public sealed record GroupReport(string Mod, string Id, string Name, int Min, int Max, int Matched, int Total)
{
    public required string TargetAssembly { get; init; }
    public required string TargetType { get; init; }
}

internal static partial class Planner
{
    internal sealed class SelectionPlan(PlanningSession session, AssemblyGraph graph)
    {
        public AssemblyGraph Graph { get; } = graph;
        public Dictionary<(MethodDefinition, string, string), GenericProjection> Projections { get; } = [];
        public List<MixinTargetReport> MixinTargets { get; } = [];
        public PlanningSession Session { get; } = session;
        public PointRegistry Points { get; } = new(session.Points, session.Environment);
        private readonly Dictionary<(string Mod, string Id, string Name, string Assembly, string Type), (int Min, int Max)> _groups = [];
        public List<SelectionReport> Reports { get; } = [];
        public List<GroupReport> Groups { get; } = [];

        // Only original definitions belong here. A closed method, a signature filter and
        // an optional miss are selector-specific, so none of those results are cached.
        private const int WideType = 128;
        private const int IndexAfterScans = 7;
        private Dictionary<TypeDefinition, MethodSearch>? _searches;
        private sealed class MethodSearch
        {
            public int Count;
            public ILookup<string, MethodDefinition>? ByName;
        }

        public MethodDefinition[] Candidates(TypeDefinition type, string name)
        {
            // Avoid building a full index for one-off hooks or for many small classes.
            if (type.Methods.Count >= WideType)
            {
                _searches ??= new();
                if (!_searches.TryGetValue(type, out var search))
                    _searches.Add(type, search = new());
                if (++search.Count > IndexAfterScans)
                {
                    // ToLookup preserves declaration order, including diagnostic candidates.
                    search.ByName ??= type.Methods.ToLookup(m => m.Name, StringComparer.Ordinal);
                    return search.ByName[name].ToArray();
                }
            }
            return type.Methods.Where(m => m.Name == name).ToArray();
        }

        public string? Register(string id, MethodDefinition handler, TargetClass target)
        {
            var attrs = handler.CustomAttributes.Where(Is<GroupAttribute>).ToArray();
            if (attrs.Length == 0) return null;
            string? name = attrs[0].ConstructorArguments[0].Value as string;
            int min = Option<int?>(attrs[0], "Min") ?? 1;
            int max = Option<int?>(attrs[0], "Max") ?? int.MaxValue;
            if (attrs.Length != 1 || string.IsNullOrWhiteSpace(name) || min < 0 || max < min)
                throw new MixinException("AM195", $"{id} / {handler.FullName}: use one named Group with 0 <= Min <= Max.");
            var key = (handler.Module.Assembly.Name.Name, id, name, Scope(target.Definition), target.Name);
            if (!_groups.TryAdd(key, (min, max)) && _groups[key] != (min, max))
                throw new MixinException("AM195", $"{id} / {handler.FullName}: inconsistent Min or Max for Group '{name}'.");
            return name;
        }

        public void Finish(AuditCollector? audit)
        {
            var byGroup = Reports.Where(s => s.Group != null).ToLookup(s => (s.Mod, s.Id, s.Group!, s.TargetAssembly, s.TargetType));
            foreach (var (key, limits) in _groups.OrderBy(p => p.Key.Mod, StringComparer.Ordinal)
                         .ThenBy(p => p.Key.Id, StringComparer.Ordinal).ThenBy(p => p.Key.Name, StringComparer.Ordinal)
                         .ThenBy(p => p.Key.Assembly, StringComparer.Ordinal).ThenBy(p => p.Key.Type, StringComparer.Ordinal))
            {
                var entries = byGroup[key].ToArray();
                int matched = entries.Count(s => s.Selected > 0);
                Groups.Add(new(key.Mod, key.Id, key.Name, limits.Min, limits.Max, matched, entries.Length)
                { TargetAssembly = key.Assembly, TargetType = key.Type });
                if (matched >= limits.Min && matched <= limits.Max) continue;
                var error = new MixinException("AM196", $"{key.Id} / [{key.Assembly}]{key.Type} / Group '{key.Name}' requires {limits.Min}.." +
                    $"{(limits.Max == int.MaxValue ? "*" : limits.Max)} active binding(s), found {matched}. " +
                    string.Join(", ", entries.Select(s => $"{s.Selector} ({(s.Selected > 0 ? "active" : "skipped")})")));
                if (audit == null) throw error;
                audit.Error(error, key.Mod, key.Id, assembly: key.Assembly, target: key.Type);
            }
        }
    }

    private readonly record struct MatchPolicy(int Require, int Expect, int Allow, int Ordinal)
    {
        public static MatchPolicy Read(CustomAttribute patch, At? point, Func<string, string, MixinException> fail)
        {
            int min = Option<int?>(patch, "Require") ?? 1;
            int expect = Option<int?>(patch, "Expect") ?? -1;
            int max = Option<int?>(patch, "Allow") ?? -1;
            int ordinal = Option<int?>(patch, "Ordinal") ?? -1;
            if (max == -1) max = point is At.Head or At.Return or At.Tail ? int.MaxValue : Math.Max(1, min);
            if (min < 0 || max < min || expect < -1 || ordinal < -1)
                throw fail("AM194", "Use 0 <= Require <= Allow, Expect >= -1 and Ordinal >= -1.");
            if (ordinal >= max)
                throw fail("AM131", $"Ordinal {ordinal} cannot select a candidate with Allow {max}.");
            return new(min, expect, max, ordinal);
        }

        public bool Accepts(int count) => count >= Require && count <= Allow &&
            (Ordinal < count || count == 0 && Require == 0);
    }

    // An optional miss cannot prove target-dependent types. Still validate the shape
    // and the selector instead of treating every planning failure as a missing method.
    private static void CheckMissing(MethodDefinition handler, CustomAttribute patch, At? point, bool merge,
        TypeReference type, CustomAttributeArgument[]? signature, bool constructor, int captureCount,
        Func<string, string, MixinException> fail)
    {
        bool implicitReceiver = merge && !handler.IsStatic;
        if (!handler.HasBody || handler.HasGenericParameters || IsStateMachine(handler) ||
            !implicitReceiver && (!handler.IsPublic || !handler.IsStatic))
            throw fail("AM116", "Invalid optional handler signature.");
        if (implicitReceiver && (Option<bool>(patch, "CaptureInstance") || point is not (At.Head or At.Return or At.Tail)))
            throw fail("AM175", "Only method callbacks can use an implicit instance.");
        if (Is<WrapMethodAttribute>(patch))
        {
            CheckWholeMethod(null, handler, fail);
            if (signature != null)
            {
                int skip = handler.Parameters.Count - 1 - signature.Length;
                if (skip is not (0 or 1) || skip == 1 && !Matches(handler.Parameters[0].ParameterType, type) ||
                    !signature.Zip(handler.Parameters.Skip(skip))
                        .All(p => Matches((TypeReference)p.First.Value, p.Second.ParameterType)))
                    throw fail("AM220", "The optional WrapMethod inputs must match ParameterTypes with an optional receiver.");
            }
            return;
        }
        if (Is<ModifyArrayAttribute>(patch))
        {
            _ = ArraySelector(patch, handler, captureCount, fail);
            return;
        }
        if (Is<WrapOperationAttribute>(patch))
        {
            CheckContinuation(handler, () => fail("AM138", "WrapOperation requires a matching final Func or Action."));
            if (patch.ConstructorArguments.Count == 1) return;
        }
        if (Is<ModifyArgAttribute>(patch) && (handler.ReturnType.MetadataType == MetadataType.Void ||
            !handler.HasParameters || patch.ConstructorArguments.Count == 4 && (int)patch.ConstructorArguments[3].Value < 0))
            throw fail("AM133", "ModifyArg requires a non-void handler, an input and a valid index.");
        if (Is<ModifyReturnValueAttribute>(patch))
        {
            if (handler.ReturnType.MetadataType == MetadataType.Void || !SafeType(handler.ReturnType) ||
                handler.Parameters.Count <= captureCount || !Matches(handler.Parameters[0].ParameterType, handler.ReturnType) ||
                handler.Parameters.Skip(1).SkipLast(captureCount).Any(p => !SafeType(p.ParameterType)) ||
                handler.Parameters.Count > 1 + captureCount && signature != null &&
                (signature.Length != handler.Parameters.Count - 1 - captureCount || !signature.Zip(handler.Parameters.Skip(1))
                    .All(pair => Matches((TypeReference)pair.First.Value, pair.Second.ParameterType))))
                throw fail("AM128", "Expected the current result followed by all or none of the selected target arguments.");
            return;
        }
        if (Is<ModifyExpressionValueAttribute>(patch) && patch.ConstructorArguments.Count == 1)
        {
            if (handler.Parameters.Count > 1 && signature != null &&
                (signature.Length != handler.Parameters.Count - 1 || !signature.Zip(handler.Parameters.Skip(1))
                    .All(pair => Matches((TypeReference)pair.First.Value, pair.Second.ParameterType))))
                throw fail("AM139", "Supply the expression value followed by all or none of the selected method arguments.");
            return;
        }
        if (Is<ModifyExpressionValueAttribute>(patch) || Is<ModifyVariableAttribute>(patch))
            CheckTransform(handler, handler.ReturnType, fail);
        if (Is<ModifyConstantAttribute>(patch))
            _ = TransformLiteral(patch, handler, fail);
        if (Is<InjectAttribute>(patch))
        {
            if (handler.ReturnType.MetadataType != MetadataType.Void)
                throw fail("AM124", "Inject requires a void handler.");
            bool callback = point is At.Head or At.Return or At.Tail || point == At.Invoke && Option<bool>(patch, "Cancellable");
            if (callback)
            {
                var last = handler.Parameters.LastOrDefault()?.ParameterType;
                if (!CallbackType(last, out _, out var result) || constructor && result != null)
                    throw fail("AM125", "Expected a by-value CallbackInfo or CallbackRef matching the target result.");
            }
            else
            {
                if (Option<bool>(patch, "Cancellable") || Option<int>(patch, "Shift") is not (0 or 1))
                    throw fail("AM135", "Use a non-cancellable observer with Shift.Before or Shift.After.");
            }
            int offset = Option<bool>(patch, "CaptureInstance") ? 1 : 0;
            int count = handler.Parameters.Count - offset - captureCount - (callback ? 1 : 0);
            if (count < 0 || offset == 1 && !MatchesReceiver(handler, handler.Parameters[0].ParameterType, type) ||
                signature != null && count != 0 && count != signature.Length)
                throw fail("AM126", "The optional receiver and arguments must match the target selector.");
            for (int i = 0; i < count; i++)
            {
                var arg = handler.Parameters[offset + i];
                var parameter = arg.ParameterType;
                if (parameter is ByReferenceType byRef)
                {
                    if (point != At.Head || arg.IsOut || arg.IsIn)
                        throw fail("AM127", "Only Head callbacks may use ref parameters.");
                    parameter = byRef.ElementType;
                }
                if (signature != null && !Matches(parameter, (TypeReference)signature[i].Value))
                    throw fail("AM126", $"Argument {i} does not match the target selector.");
            }
        }
        else if (Is<ModifyVariableAttribute>(patch))
        {
            _ = ReadVariable(patch, handler, fail);
        }
        else if (!Is<ModifyConstantAttribute>(patch))
        {
            var selector = OperationSelector(patch, fail);
            if (Is<RedirectAttribute>(patch)) ValidateRedirectDeclaration(selector, handler, fail);
            if (Is<WrapWithConditionAttribute>(patch) || Is<ModifyReceiverAttribute>(patch))
            {
                bool condition = Is<WrapWithConditionAttribute>(patch);
                var args = handler.Parameters;
                bool receiver = args.Count > 0 && Matches(args[0].ParameterType, selector.Owner);
                bool valid = condition ? handler.ReturnType.MetadataType == MetadataType.Boolean :
                    receiver && !selector.Owner.IsValueType && Matches(handler.ReturnType, selector.Owner);
                if (selector.Kind == At.Field)
                    valid &= condition ? args.Count == 1 || args.Count == 2 && receiver :
                        args.Count == 1 || args.Count == 2 && selector.Access == FieldAccess.Write;
                if (selector.Signature is { } inputs && (condition || args.Count > 1))
                {
                    int skip = args.Count - inputs.Length;
                    valid &= (skip == 0 && condition || skip == 1 && receiver) &&
                        inputs.Zip(args.Skip(skip)).All(p => Matches((TypeReference)p.First.Value, p.Second.ParameterType));
                }
                if (!valid || args.Any(p => !SafeType(p.ParameterType)))
                    throw fail(condition ? "AM215" : "AM216", "Invalid optional operation inputs or result.");
            }
            if (selector.Kind == At.NewObject && !Is<ModifyArgsAttribute>(patch) && !Is<ModifyArgAttribute>(patch))
            {
                if (!Matches(handler.ReturnType, selector.Owner))
                    throw fail("AM221", "NewObject result handlers must return the created type.");
                if (!Is<ModifyExpressionValueAttribute>(patch) && selector.Signature is { } inputs &&
                    (handler.Parameters.Count != inputs.Length + (Is<WrapOperationAttribute>(patch) ? 1 : 0) ||
                    !inputs.Zip(handler.Parameters).All(p => Matches((TypeReference)p.First.Value, p.Second.ParameterType))))
                    throw fail("AM221", "The optional factory inputs must match CallParameterTypes.");
            }
        }
    }

    private static string? DescribeSignature(CustomAttributeArgument[]? signature)
    {
        if (signature == null) return null;
        return "(" + string.Join(", ", signature.Select(a =>
        {
            var type = (TypeReference)a.Value;
            return $"[{Scope(type)}]{type.FullName}";
        })) + ")";
    }
}
