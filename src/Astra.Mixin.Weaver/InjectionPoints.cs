using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

/// <summary>Path-independent identity of the planning rule, including its module and author revision.</summary>
public sealed record InjectionPointReport(string Id, string Provider, Guid ModuleVersionId, string Revision, string? Argument);

internal static partial class Planner
{
    internal sealed record PointBinding(InjectionPoint Extension, InjectionPointReport Report, MixinEnvironment Environment);

    // Never discover executable selectors from mod metadata. The caller supplies the entire registry.
    internal sealed class PointRegistry
    {
        private readonly Dictionary<string, InjectionPoint> _points = new(StringComparer.Ordinal);

        private readonly MixinEnvironment _environment;

        public PointRegistry(IReadOnlyList<InjectionPoint> points, MixinEnvironment environment)
        {
            _environment = environment;
            if (points == null) throw new MixinException("AM250", "InjectionPoints must be a list.");
            foreach (var p in points)
            {
                if (p == null || !PluginProfiles.ValidId(p.Id) || string.IsNullOrWhiteSpace(p.Revision))
                    throw new MixinException("AM250", "Expected a registered point with a lowercase dotted ID and a revision.");
                if (!_points.TryAdd(p.Id, p))
                    throw new MixinException("AM250", $"Duplicate injection point ID '{p.Id}' in this request.");
            }
        }

        public PointBinding? Bind(CustomAttribute patch, At? at, Func<string, string, MixinException> fail)
        {
            if (!Has(patch, "Point") && !Has(patch, "PointArgument") && at != At.Custom) return null;
            var id = Option<string>(patch, "Point");
            if (id == null || !PluginProfiles.ValidId(id) || at is At.Head or At.Return or At.Tail ||
                at == At.Custom && patch.Properties.Any(p => p.Name is "Owner" or "Member" or "Access" or "CallParameterTypes" or "CallGenericArguments"))
                throw fail("AM250", "Specify Point on an instruction patch. At.Custom infers the operation and takes no member selector.");
            if (!_points.TryGetValue(id, out var point))
                throw fail("AM251", $"Unknown injection point '{id}'. Register it on WeaveRequest.InjectionPoints or pass --point.");
            var type = point.GetType();
            var report = new InjectionPointReport(id, $"{type.Assembly.GetName().Name}/{type.FullName}",
                type.Module.ModuleVersionId, point.Revision, Option<string>(patch, "PointArgument"));
            return new(point, report, _environment);
        }
    }

    // Built-ins and extensions share the same ordered union of original IL ranges.
    // No Cecil references or mutable backing arrays cross the public boundary.
    private readonly record struct InstructionWindow(TargetInfo Info, IEnumerable<Instruction> Instructions, SliceRange? Range, IReadOnlyList<InjectionPointSlice> Slices)
    {
        public Instruction[] Find(Func<Instruction, bool> matches, PointBinding? point, MatchPolicy policy,
            string description, Func<string, string, MixinException> fail, out Instruction[] candidates)
        {
            candidates = Instructions.Where(matches).ToArray();
            if (point != null)
            {
                candidates = Select(point, candidates, fail);
                description += $" with point '{point.Report.Id}'";
            }
            int count = candidates.Length;
            if (!policy.Accepts(count))
            {
                string offsets = string.Join(", ", candidates.Take(8).Select(i => $"IL_{i.Offset:X4}"));
                string where = Range == null ? "" : $" in slice IL_{Range.StartOffset:X4}..IL_{Range.EndOffset:X4}";
                string hint = description.StartsWith(Patterns.ExpressionPattern.Prefix, StringComparison.Ordinal)
                    ? count > 1 ? " Select the operation with @(...) inside a larger expression, or narrow the Slice. To choose by position, confirm the count with Require and set Ordinal."
                        : " Check the deployed names, operand types, slice and original IL. Use $0 for the first argument."
                    : "";
                throw fail("AM131", $"{description}{where}: required {policy.Require}..{policy.Allow} instruction(s), " +
                    $"found {count}, ordinal {policy.Ordinal}." + (offsets == "" ? "" : $" First matches: {offsets}.") + hint);
            }
            return policy.Ordinal == -1 || count == 0 ? candidates : [candidates[policy.Ordinal]];
        }

        private Instruction[] Select(PointBinding binding, Instruction[] candidates, Func<string, string, MixinException> fail)
        {
            var eligible = candidates.Select(i => i.Offset).ToHashSet();
            var views = Instructions.Select(Describe).ToArray();
            var context = new InjectionPointContext(Info.Method.Module.Assembly.Name.Name, Info.Name, binding.Report.Argument,
                Array.AsReadOnly(views), Array.AsReadOnly(views.Where(v => eligible.Contains(v.Offset)).ToArray()))
            { Slices = Slices, Environment = binding.Environment };
            int[] found;
            try
            {
                var result = binding.Extension.Find(context) ?? throw new InvalidOperationException("Find returned null.");
                // Limit enumeration to one beyond the largest possible valid answer.
                found = result.Take(candidates.Length + 1).ToArray();
            }
            catch (Exception e)
            {
                throw fail("AM252", $"Injection point '{binding.Report.Id}' failed: {e.GetType().Name}: {e.Message}");
            }
            var selected = new HashSet<int>();
            foreach (int offset in found)
            {
                if (!eligible.Contains(offset) || !selected.Add(offset))
                    throw fail("AM253", $"Injection point '{binding.Report.Id}' returned an ineligible or duplicate " +
                        $"offset IL_{offset:X4}. Return unique offsets from Candidates.");
            }
            return candidates.Where(i => selected.Contains(i.Offset)).ToArray();
        }

        private static InjectionInstruction Describe(Instruction i)
        {
            var member = i.Operand as MemberReference;
            var owner = member?.DeclaringType;
            int slot = LocalSlot(i, LocalAccess.Load);
            if (slot < 0) slot = LocalSlot(i, LocalAccess.Store);
            return new(i.Offset, i.OpCode.Name, owner == null ? null : Scope(owner), owner?.FullName,
                member?.Name, member?.FullName, Integer(i), i.Operand as string, slot < 0 ? null : slot);
        }
    }

    // The observer emitter handles only these operations. Every selected operation
    // must also pass the same concrete signature and prefix checks as built-in sites.
    private static bool CustomAnchor(Instruction i) => i.OpCode.Code is
        Code.Call or Code.Callvirt or Code.Newobj or Code.Ldfld or Code.Stfld or Code.Ldsfld or Code.Stsfld;
}
