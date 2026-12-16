using Mono.Cecil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    private static bool IsHandler(CustomAttribute a) => IsPatch(a) || Is<SurrogateAttribute>(a);

    private static Dictionary<MethodDefinition, MethodDefinition[]>? CollectSurrogates(ref MethodDefinition[] handlers)
    {
        static bool Alternate(MethodDefinition m) => m.CustomAttributes.Any(Is<SurrogateAttribute>);
        if (!handlers.Any(Alternate)) return null;
        var groups = handlers.Where(Alternate).GroupBy(m => m.Name);
        handlers = handlers.Where(m => !Alternate(m)).ToArray();
        var result = new Dictionary<MethodDefinition, MethodDefinition[]>();
        foreach (var group in groups)
        {
            var main = handlers.Where(m => m.Name == group.Key && m.CustomAttributes.Any(IsPatch)).ToArray();
            if (main.Length != 1 || group.Any(m => m.IsStatic != main[0].IsStatic ||
                m.CustomAttributes.Count(Is<SurrogateAttribute>) != 1 ||
                m.CustomAttributes.Any(a => IsPatch(a) || Is<ExpressionAttribute>(a) || Is<AlsoTargetAttribute>(a) || Is<AlsoAtAttribute>(a) ||
                    Is<GroupAttribute>(a) || Is<SliceAttribute>(a) || Is<UniqueAttribute>(a) || Is<ShadowAttribute>(a) ||
                    Is<OverwriteAttribute>(a) || a.AttributeType.FullName == "System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute")))
                throw new MixinException("AM219", $"{group.First().FullName}: put Surrogate alone on an overload of one same-named handler with matching staticness.");
            result.Add(main[0], group.OrderBy(m => m.FullName, StringComparer.Ordinal).ToArray());
        }
        return result;
    }

    private readonly record struct HandlerInputs(MethodDefinition Method, LocalSelector[] Captures, SharedSlot[] Shares)
    {
        public int Extras => Captures.Length + Shares.Length;

        public static HandlerInputs Read(MethodDefinition method, CustomAttribute patch, At? point, bool constructor,
            Func<string, string, MixinException> fail)
        {
            // Ordinary handlers need neither parameter binding pass.
            if (!method.HasParameters || !method.Parameters.Any(p => p.HasCustomAttributes))
                return new(method, [], []);
            var shares = ReadShares(method, patch, point, constructor, fail);
            return new(method, ReadCaptures(method, patch, point, constructor, shares.Length, fail), shares);
        }
    }

    private static HandlerInputs[] PrepareSurrogates(MethodDefinition primary, MethodDefinition[] alternatives,
        CustomAttribute patch, At? point, TypeReference receiver, bool merge, bool constructor, int extras,
        Func<string, string, MixinException> fail)
    {
        if (constructor || !Is<ModifyReturnValueAttribute>(patch) &&
            !(Is<InjectAttribute>(patch) && point is At.Head or At.Return or At.Tail))
            throw fail("AM219", "Surrogate requires an ordinary Head, Return, Tail or ModifyReturnValue.");
        // Even an unused overload must have a valid declaration. Target-dependent checks follow selection.
        CheckMissing(primary, patch, point, merge, receiver, null, false, extras, fail);
        return alternatives.Select(m =>
        {
            MixinException Error(string code, string why) => fail(code, $"Surrogate {m.FullName}: {why}");
            var input = HandlerInputs.Read(m, patch, point, false, Error);
            if (m.CallingConvention != MethodCallingConvention.Default || Option<bool>(patch, "CancelOnSet") &&
                (!CallbackType(m.Parameters.LastOrDefault()?.ParameterType, out _, out var value) || value == null))
                throw Error("AM219", "Use an ordinary managed overload with a compatible callback.");
            CheckMissing(m, patch, point, merge, receiver, null, false, input.Extras, Error);
            return input;
        }).ToArray();
    }

    private static Hook BindPreferred(HandlerInputs primary, HandlerInputs[] alternatives,
        Func<HandlerInputs, Hook> bind, Func<string, string, MixinException> fail)
    {
        // Only signature and explicit slot layout changes are recoverable. Never suppress an unsafe
        // read, a missing PDB, an ambiguous selector, a bad slice or a site-count failure.
        var failures = new List<string>();
        Hook? Try(HandlerInputs candidate)
        {
            try { return bind(candidate); }
            catch (MixinException e) when (e.Code is "AM125" or "AM126" or "AM128" or "AM211" or "AM212")
            {
                failures.Add($"{candidate.Method.FullName} ({e.Code})");
                return null;
            }
        }
        if (Try(primary) is { } selected) return selected;
        var matched = alternatives.Select(Try).OfType<Hook>().ToArray();
        if (matched.Length == 1) return matched[0];
        throw fail("AM219", $"Expected one compatible Surrogate, found {matched.Length}. " +
            (matched.Length == 0 ? string.Join(", ", failures) : string.Join(", ", matched.Select(h => h.HandlerName))));
    }
}
