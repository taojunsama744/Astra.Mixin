using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    // One rank selects a slot. SiteAttribute.Ordinal subsequently selects an instruction.
    private readonly record struct LocalSelector(int? Slot, TypeReference Type, int? TypeOrdinal, bool Writable = false, string? Name = null);
    internal static bool ValidLocalName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name == name.Trim() && !name.Any(char.IsControl);

    private static LocalSelector ReadLocal(CustomAttribute attribute, int position, TypeReference value,
        string code, Func<string, string, MixinException> fail)
    {
        object input = attribute.ConstructorArguments[position].Value;
        if (input is string name)
        {
            if (!ValidLocalName(name) || Has(attribute, "TypeOrdinal"))
                throw fail("AM283", "Use a non-empty source local name without TypeOrdinal.");
            return new(null, value, null, Name: name);
        }
        if (input is int index && index >= 0 && !Has(attribute, "TypeOrdinal"))
            return new(index, value, null);
        int rank = Option<int?>(attribute, "TypeOrdinal") ?? -1;
        if (input is not TypeReference type || !SafeType(type) || type.MetadataType == MetadataType.Void ||
            !Matches(type, value) || rank < -1)
            throw fail(code, "Use an explicit non-negative slot, or the exact value type with optional TypeOrdinal >= 0.");
        return new(null, type, rank);
    }

    private static int? SelectLocal(LocalSelector selector, IEnumerable<int> candidates, string where,
        bool optional, Func<string, string, MixinException> fail)
    {
        var slots = candidates.Distinct().Order().ToArray();
        int rank = selector.TypeOrdinal!.Value;
        if (rank == -1 && slots.Length == 1) return slots[0];
        if (rank >= 0 && rank < slots.Length) return slots[rank];
        // Require=0 tolerates an absent candidate, never an ambiguous selector.
        if (optional && (slots.Length == 0 || rank >= slots.Length)) return null;
        string list = string.Join(", ", slots.Select(i => $"V_{i}"));
        throw fail("AM280", $"Cannot select {TargetFingerprint.TypeName(selector.Type)} {where}. " +
            $"Candidates [{list}], TypeOrdinal={rank}. Use locals, a slice, an explicit index or TypeOrdinal.");
    }

    private static (LocalSelector Selector, LocalAccess Access) ReadVariable(CustomAttribute patch,
        MethodDefinition handler, Func<string, string, MixinException> fail)
    {
        CheckTransform(handler, handler.ReturnType, fail);
        if (patch.ConstructorArguments[2].Value is not (0 or 1)) throw fail("AM139", "Invalid local access.");
        return (ReadLocal(patch, 1, handler.ReturnType, "AM139", fail), (LocalAccess)patch.ConstructorArguments[2].Value);
    }

    private static NamedSlot? SelectName(TargetInfo info, string name, Func<NamedSlot, bool> matches,
        bool optional, Func<string, string, MixinException> fail)
    {
        var names = info.Names ?? throw fail("AM283", $"No matching Portable PDB for {info.Name}. " +
            "Use the host DLL's matching PDB or select the local by slot or type.");
        var candidates = names.Where(n => n.Scope.Name == name && matches(n)).ToArray();
        if (candidates.Length == 1) return candidates[0];
        if (candidates.Length == 0 && optional) return null;
        string list = string.Join(", ", names.Where(n => n.Scope.Name == name)
            .Select(n => $"V_{n.Index} [IL_{n.Scope.StartOffset:X4},IL_{n.Scope.EndOffset:X4})"));
        throw fail("AM283", $"Expected one local named '{name}' in scope, matched {candidates.Length}. " +
            $"Named slots [{list}]. Check locals, narrow the slice, or use an explicit slot.");
    }

    private static int? ResolveVariable(InstructionWindow window, LocalSelector selector, LocalAccess mode,
        bool optional, Func<string, string, MixinException> fail, out LocalName? symbol)
    {
        symbol = null;
        var variables = window.Info.Method.Body.Variables;
        if (selector.Name is { } name)
        {
            var local = SelectName(window.Info, name, n => window.Instructions.Any(i => n.Scope.Contains(i.Offset) &&
                LocalSlot(i, mode) == n.Index && window.Info.Flow.IsReachable(i)), optional, fail);
            if (local == null) return null;
            symbol = local.Value.Scope;
            selector = selector with { Slot = local.Value.Index };
        }
        if (selector.Slot is int index)
        {
            if (index >= variables.Count || variables[index].IsPinned ||
                !SafeType(variables[index].VariableType) || !Matches(variables[index].VariableType, selector.Type))
                throw fail("AM139", $"Invalid or incompatible local V_{index}. Original local count: {variables.Count}.");
            return index;
        }
        var flow = window.Info.Flow;
        var slots = window.Instructions.Where(flow.IsReachable).Select(i => LocalSlot(i, mode))
            .Where(s => s >= 0 && !variables[s].IsPinned && Matches(variables[s].VariableType, selector.Type));
        return SelectLocal(selector, slots, $"for {mode} in the selected range", optional, fail);
    }

    internal sealed partial class LocalFlow
    {
        private readonly Dictionary<int, HashSet<Instruction>> _live = [];
        private ILookup<Instruction, Instruction> Predecessors => field ??= body.Instructions
            .SelectMany(i => Successors(i).Select(next => (next, i))).ToLookup(pair => pair.next, pair => pair.i);

        private static IEnumerable<Instruction> Successors(Instruction instruction)
        {
            if (instruction.Operand is Instruction target) yield return target;
            if (instruction.Operand is Instruction[] targets)
                foreach (var branch in targets) yield return branch;
            if (instruction.OpCode.FlowControl is not (FlowControl.Branch or FlowControl.Return or FlowControl.Throw)
                && instruction.Next != null) yield return instruction.Next;
        }

        public bool IsReachable(Instruction site) => Reachable.Contains(site);

        // Backward may-liveness for ordinary successors, killed by a new store. Address-taking
        // is a use of the slot. This does not infer source names, debug scopes or alias lifetimes.
        public bool Live(Instruction site, int slot, bool after)
        {
            if (!_live.TryGetValue(slot, out var live))
            {
                _live[slot] = live = [];
                var work = new Stack<Instruction>(body.Instructions.Where(i =>
                    LocalSlot(i, LocalAccess.Load) == slot || i.OpCode.Code is Code.Ldloca or Code.Ldloca_S &&
                    i.Operand is VariableDefinition v && v.Index == slot));
                while (work.TryPop(out var current))
                {
                    if (LocalSlot(current, LocalAccess.Store) == slot || !live.Add(current)) continue;
                    foreach (var previous in Predecessors[current]) work.Push(previous);
                }
            }
            return after ? Successors(site).Any(live.Contains) : live.Contains(site);
        }
    }
}
