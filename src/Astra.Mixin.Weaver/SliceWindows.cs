using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    internal static bool ValidSliceId(string? id) => id != null && id == id.Trim() && !id.Any(char.IsControl);

    private static string SliceName(string id) => id.Length == 0 ? "(default)" : $"'{id}'";

    private sealed record ScopedSelector(SliceSpec Spec, string Description, Observer? Filter)
    {
        public SliceBindingReport Report(SliceRange? range, int[] offsets)
        {
            static string? Describe(Boundary? b) => b == null ? null :
                FormattableString.Invariant($"{b.Description} ordinal={b.Ordinal} shift={b.Shift}");
            return new(Spec.Id, Description, Describe(Spec.From), Describe(Spec.To), range, offsets);
        }
    }

    // Validate the declaration even for an optional method that does not exist on this host.
    private static ScopedSelector[] ReadScopes(MethodDefinition handler, CustomAttribute patch, At? point,
        Observer? observer, Func<string, string, MixinException> fail)
    {
        // An explicit reference (even an invalid one) must still go through validation.
        if (!Has(patch, "Slice") && !handler.CustomAttributes.Any(a => Is<SliceAttribute>(a) || Is<AlsoAtAttribute>(a)))
            return [];

        string Id(CustomAttribute attr, string key)
        {
            if (!Has(attr, key)) return "";
            var id = Option<string>(attr, key);
            if (!ValidSliceId(id))
                throw fail("AM300", $"Invalid {attr.AttributeType.Name}.{key}. Omit it for the default, or use a non-blank ID without padding or control characters.");
            return id!;
        }

        var declared = new Dictionary<string, SliceSpec>(StringComparer.Ordinal);
        foreach (var attr in handler.CustomAttributes.Where(Is<SliceAttribute>))
        {
            var id = Id(attr, "Id");
            if (declared.ContainsKey(id)) throw fail("AM300", $"Duplicate slice {SliceName(id)}.");
            declared.Add(id, ReadSlice(attr, id, (code, why) => fail(code, $"Slice {SliceName(id)}: {why}")));
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        var selectors = new List<ScopedSelector>();
        int index = 0;
        foreach (var attr in handler.CustomAttributes.Where(Is<AlsoAtAttribute>).Prepend(patch))
        {
            var id = Id(attr, "Slice");
            if (!declared.TryGetValue(id, out var spec))
            {
                if (id.Length != 0) throw fail("AM301", $"Unknown slice {SliceName(id)}. Declare it on the same handler.");
                if (declared.Count == 0) continue;
                // A named slice is never inherited implicitly by the other selectors.
                spec = new("", null, null);
            }
            used.Add(id);
            var filter = observer?.Parts?[index++] ?? observer;
            string description = filter?.Description ?? point?.ToString() ?? patch.AttributeType.Name;
            selectors.Add(new(spec, description, filter));
        }
        foreach (var id in declared.Keys)
            if (!used.Contains(id))
                throw fail("AM302", $"Unused slice {SliceName(id)}. Reference it with Slice or remove it.");

        return selectors.OrderBy(s => s.Spec.Id, StringComparer.Ordinal)
            .ThenBy(s => s.Description, StringComparer.Ordinal).ToArray();
    }

    // One instance per target. Boundaries refer to the entire original method. A selector must
    // match inside its own range, even when another selector makes an instruction visible.
    private sealed class SliceWindows
    {
        private sealed record Part(ScopedSelector Selector, SliceRange Range)
        {
            public HashSet<int> Hits { get; } = [];
        }

        private readonly Part[] _parts;
        public InstructionWindow Window { get; }
        public bool Multiple => _parts.Length > 1;

        public SliceWindows(TargetInfo info, ScopedSelector[] selectors, Func<string, string, MixinException> fail)
        {
            var body = info.Method.Body.Instructions;
            if (selectors.Length == 0)
            {
                _parts = [];
                Window = new(info, body, null, []);
                return;
            }
            var ranges = new Dictionary<string, SliceRange>(StringComparer.Ordinal);
            _parts = new Part[selectors.Length];
            for (int i = 0; i < selectors.Length; i++)
            {
                var spec = selectors[i].Spec;
                if (!ranges.TryGetValue(spec.Id, out var range))
                {
                    range = ResolveRange(info, spec, (code, why) => fail(code, $"Slice {SliceName(spec.Id)}: {why}"));
                    ranges.Add(spec.Id, range);
                }
                _parts[i] = new(selectors[i], range);
            }
            var views = ranges.Select(p => new InjectionPointSlice(p.Key, p.Value.StartOffset, p.Value.EndOffset)).ToArray();
            var union = body.Where(i => views.Any(v => i.Offset >= v.StartOffset && i.Offset <= v.EndOffset)).ToArray();
            Window = new(info, union, ranges.Count == 1 ? _parts[0].Range : null, Array.AsReadOnly(views));
        }

        // Called once per instruction by Find, only for a multi-selector observer with slices.
        public bool Match(Instruction instruction)
        {
            bool hit = false;
            foreach (var part in _parts)
            {
                if (instruction.Offset < part.Range.StartOffset || instruction.Offset > part.Range.EndOffset ||
                    !part.Selector.Filter!.Match(instruction, Window.Info)) continue;
                part.Hits.Add(instruction.Offset);
                hit = true;
            }
            return hit;
        }

        public bool AllowsStore(Instruction call, Instruction store) => _parts.All(p =>
            Multiple && !p.Hits.Contains(call.Offset) || store.Offset <= p.Range.EndOffset);

        public SliceBindingReport[] Report(Instruction[] candidates) => _parts.Select(p =>
            p.Selector.Report(p.Range, candidates.Where(i => !Multiple || p.Hits.Contains(i.Offset))
                .Select(i => i.Offset).ToArray())).ToArray();
    }
}
