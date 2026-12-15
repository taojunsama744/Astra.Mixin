using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal sealed record BoundCapture(VariableDefinition Local, int? TypeOrdinal, bool Writable, LocalName? Symbol);

internal static partial class Planner
{

    // Validate declarations even for optional selectors that never bind.
    private static LocalSelector[] ReadCaptures(MethodDefinition handler, CustomAttribute patch, At? point,
        bool constructor, int shareCount, Func<string, string, MixinException> fail)
    {
        LocalSelector Selector(ParameterDefinition parameter, CustomAttribute attr)
        {
            bool write = Option<bool>(attr, "Writable");
            var type = parameter.ParameterType;
            if (write)
            {
                if (type is not ByReferenceType reference || parameter.IsIn || parameter.IsOut ||
                    !Is<InjectAttribute>(patch))
                    throw fail("AM210", "Writable captures require an ordinary ref parameter on Inject.");
                type = reference.ElementType;
            }
            if (!SafeType(type)) throw fail("AM210", "Capture an ordinary value. For ref use Writable = true.");
            return ReadLocal(attr, 0, type, "AM210", fail) with { Writable = write };
        }
        var captures = handler.Parameters.SelectMany(p => p.CustomAttributes.Where(Is<LocalCaptureAttribute>)
            .Select(a => (Parameter: p, Selector: Selector(p, a)))).ToArray();
        if (captures.Length == 0) return [];
        if (constructor || !(Is<ModifyArgsAttribute>(patch) || Is<ModifyArrayAttribute>(patch) ||
                Is<InjectAttribute>(patch) && point is At.Return or At.Invoke or At.Field or At.NewObject or At.ArrayRead or At.ArrayWrite or At.Custom or
                    At.Tail or At.Constant or At.Jump or At.InvokeAssign))
            throw fail("AM210", "LocalCapture requires Return, Tail, a site observer, ModifyArray or ModifyArgs.");

        bool callback = point is At.Return or At.Tail || point == At.Invoke && Option<bool>(patch, "Cancellable");
        int first = handler.Parameters.Count - captures.Length - shareCount - (callback ? 1 : 0);
        bool receiver = Option<bool>(patch, "CaptureInstance") || Option<bool>(patch, "CaptureReceiver");
        var seen = new HashSet<int>();
        var result = new LocalSelector[captures.Length];
        for (int i = 0; i < captures.Length; i++)
        {
            var (parameter, selector) = captures[i];
            if (selector.Slot is int index && !seen.Add(index) || result.Take(i).Any(previous =>
                selector.Name != null ? previous.Name == selector.Name :
                selector.TypeOrdinal != null && previous.TypeOrdinal == selector.TypeOrdinal && Matches(previous.Type, selector.Type)) || receiver && first == 0 ||
                parameter.Index != first + i)
                throw fail("AM210", "Use distinct, non-negative LocalCapture slots before any Share or callback. " +
                    $"Check parameter '{parameter.Name}'.");
            result[i] = selector;
        }
        return result;
    }

    private static BoundCapture[] BindCaptures(Hook hook, LocalSelector[] captures,
        Func<string, string, MixinException> fail)
    {
        if (captures.Length == 0) return [];
        var locals = hook.Target.Body.Variables;
        var result = new BoundCapture[captures.Length];
        for (int i = 0; i < captures.Length; i++)
        {
            var selector = captures[i];
            var type = selector.Type;
            int? chosen = selector.Slot;
            LocalName? scope = null;
            if (selector.Name is { } name)
            {
                var named = SelectName(hook.Info, name, n => hook.Sites.All(i => n.Scope.Contains(i.Offset)), false, fail)!.Value;
                chosen = named.Index;
                scope = named.Scope;
            }
            if (chosen == null)
            {
                bool after = hook.Shift == Shift.After;
                foreach (var site in hook.Sites)
                {
                    var candidates = locals.Where(v => !v.IsPinned && Matches(type, v.VariableType) &&
                        hook.Info.Flow.DefinitelyStored(site, v.Index, hook.Point == HookKind.InvokeAssign) &&
                        hook.Info.Flow.Live(site, v.Index, after)).Select(v => v.Index);
                    int? current = SelectLocal(selector, candidates, $"for live capture at IL_{site.Offset:X4}", false, fail);
                    if (chosen != null && chosen != current)
                        throw fail("AM281", $"Capture changes from V_{chosen} to V_{current} at IL_{site.Offset:X4}. Use a slice or split the handler.");
                    chosen = current;
                }
            }
            int slot = chosen!.Value;
            if (result.Take(i).Any(v => v.Local.Index == slot))
                throw fail("AM210", $"Two capture declarations select V_{slot}.");
            if (slot >= locals.Count)
                throw fail("AM211", $"V_{slot} is outside the original layout ({locals.Count} locals). Check the exact build.");
            var local = locals[slot];
            if (local.IsPinned || !SafeType(local.VariableType) || !Matches(type, local.VariableType))
                throw fail("AM212", $"Cannot capture V_{slot} as {TargetFingerprint.TypeName(type)}. " +
                    $"The original slot is {TargetFingerprint.TypeName(local.VariableType)}. Use a matching ordinary value.");
            foreach (var site in hook.Sites)
                if (!hook.Info.Flow.DefinitelyStored(site, slot, hook.Point == HookKind.InvokeAssign))
                    throw fail("AM213", $"Cannot prove V_{slot} was stored on every path to IL_{site.Offset:X4}. " +
                        "Select a reachable site after an explicit store on every path.");
            result[i] = new(local, selector.TypeOrdinal, selector.Writable, scope);
        }
        return result;
    }

    // The graph is the original method, never the synthetic locals or epilogue.
    // A path reaching the site without first passing stloc disproves definite assignment.
    internal sealed partial class LocalFlow(MethodBody body)
    {
        private readonly Dictionary<int, HashSet<Instruction>> _beforeStore = [];
        private HashSet<Instruction> Reachable => field ??= Visit(null);

        public bool DefinitelyStored(Instruction site, int slot, bool afterAssignment = false)
        {
            if (afterAssignment && LocalSlot(site, LocalAccess.Store) == slot) return Reachable.Contains(site);
            if (!_beforeStore.TryGetValue(slot, out var paths))
                _beforeStore.Add(slot, paths = Visit(slot));
            return Reachable.Contains(site) && !paths.Contains(site);
        }

        private HashSet<Instruction> Visit(int? stopAtStore)
        {
            var seen = new HashSet<Instruction>();
            var work = new Stack<Instruction>();
            work.Push(body.Instructions[0]);
            // Exceptions can transfer control before an assignment. Each handler/filter
            // starts with no proven stores. Do not infer initialization from InitLocals.
            foreach (var handler in body.ExceptionHandlers)
            {
                work.Push(handler.HandlerStart);
                if (handler.FilterStart != null) work.Push(handler.FilterStart);
            }
            while (work.TryPop(out var instruction))
            {
                if (!seen.Add(instruction) || stopAtStore == LocalSlot(instruction, LocalAccess.Store)) continue;
                foreach (var next in Successors(instruction)) work.Push(next);
            }
            return seen;
        }
    }

    private static void CheckBatchSignature(MethodDefinition handler, CustomAttribute patch, int captureCount,
        Func<string, string, MixinException> fail)
    {
        int skip = Option<bool>(patch, "CaptureReceiver") ? 1 : 0;
        int count = handler.Parameters.Count - skip - captureCount;
        var types = ReadTypes(patch, "CallParameterTypes", fail);
        if (handler.ReturnType.MetadataType != MetadataType.Void || count < 1 ||
            types != null && types.Length != count ||
            skip == 1 && (patch.ConstructorArguments[1].Value is not TypeReference owner ||
                !Matches(handler.Parameters[0].ParameterType, owner)))
            throw fail("AM214", "ModifyArgs returns void and takes the optional receiver by value, " +
                "then one ref parameter per argument of a non-empty call.");
        for (int i = 0; i < count; i++)
        {
            var arg = handler.Parameters[skip + i];
            if (arg.ParameterType is not ByReferenceType reference || arg.IsIn || arg.IsOut ||
                !SafeType(reference.ElementType) ||
                types != null && !Matches(reference.ElementType, (TypeReference)types[i].Value))
                throw fail("AM214", $"Argument {i} of ModifyArgs must use ref with the exact call parameter type.");
        }
    }
}
