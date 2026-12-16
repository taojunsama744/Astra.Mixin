using Mono.Cecil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    // Resolve exclusive operations on the complete plan, including host libraries.
    // Sorting by priority must never silently decide which entire body or interface wins.
    private static void CheckOwnership(List<MemberPlan> merges, List<Hook> hooks, AuditCollector? audit, ConflictSources sources)
    {
        if (merges.Count == 0) return;
        void Conflict(string code, string reason, MemberPlan plan, string target,
            ConflictParticipant[] participants, string resolution)
        {
            var error = new MixinException(code, $"{Scope(plan.Target)} / {target}: {reason}");
            if (audit == null) throw error;
            audit.Conflict(error, participants, resolution, Scope(plan.Target), target,
                mod: Scope(plan.Source), id: plan.Id);
        }

        var hooked = hooks.ToLookup(h => h.Target);
        foreach (var slots in merges.SelectMany(plan => plan.Overrides.Select(pair =>
                     (Plan: plan, Method: pair.Key, Slot: pair.Value))).GroupBy(x => (x.Plan.Target, x.Slot)))
        {
            if (slots.Count() < 2) continue;
            var providers = slots.Select(x => new ConflictParticipant(Scope(x.Plan.Source), x.Plan.Id,
                "VirtualOverride", x.Method.FullName, x.Plan.Priority)).ToArray();
            Conflict("AM344", $"Competing providers of {slots.Key.Slot.FullName}: {string.Join(", ", providers.Select(p => p.Id))}.",
                slots.First().Plan, slots.Key.Slot.FullName, providers, "Keep one override for this inherited slot.");
        }
        foreach (var group in merges.SelectMany(m => m.Replacements.Select(p =>
                     (Plan: m, Method: p.Value, Source: p.Key))).GroupBy(p => p.Method))
        {
            if (group.Count() == 1 && !hooked.Contains(group.Key)) continue;
            var participants = group.Select(p => new ConflictParticipant(Scope(p.Plan.Source), p.Plan.Id,
                    p.Plan.Displaces(p.Source) ? "Intrinsic.Displace" : "Overwrite", p.Source.FullName, p.Plan.Priority))
                .Concat(hooked[group.Key].Select(ConflictParticipant.FromHook)).ToArray();
            var owners = participants.Select(p => $"{p.Id} [{p.Role}] {p.Assembly}.dll / {p.Member}");
            string kind = group.Any(p => p.Plan.Displaces(p.Source)) ? "Intrinsic.Displace" : "Overwrite";
            Conflict("AM184", $"{kind} is exclusive. Participants: {string.Join(", ", owners)}. " +
                "Overwrite 独占整个方法，调整优先级无法解决。请只保留该替换，或改用 Return / WrapMethod 并保留原调用。" +
                sources.Describe(group.Select(p => (p.Plan.Id, p.Source))
                    .Concat(hooked[group.Key].Select(h => (h.Id, h.Handler)))),
                group.First().Plan, group.Key.FullName, participants,
                "Keep one exclusive replacement or use WrapMethod and delegate to next so other hooks run.");
        }

        var claims = merges.SelectMany(m => m.Contracts.Select(c => (Plan: m, Contract: ContractKey(c))))
            .ToLookup(p => (p.Plan.Target, p.Contract));
        foreach (var group in claims)
        {
            var (target, contract) = group.Key;
            ConflictParticipant Provider(MemberPlan plan) => new(Scope(plan.Source), plan.Id,
                "MixinInterface", plan.Source.FullName, plan.Priority);
            var owners = group.Select(p => Provider(p.Plan)).ToList();
            var seen = new HashSet<TypeDefinition>();
            var originals = new List<ConflictParticipant>();
            for (TypeReference? owner = target; owner != null;)
            {
                var current = owner.Resolve() ?? throw new MixinException("AM180", $"Cannot resolve '{owner.FullName}'.");
                if (!seen.Add(current))
                    throw new MixinException("AM180", $"Cyclic base class chain on '{target.FullName}'.");
                if (current != target)
                    owners.AddRange(claims[(current, contract)].Select(p => Provider(p.Plan)));
                if (AlreadyImplements(owner, contract))
                    originals.Add(new(Scope(current), null, "Host", current.FullName));
                owner = current.BaseType == null ? null : GenericTypes.Substitute(current.BaseType, ContractArguments(owner), []);
            }
            if (originals.Count > 0 || owners.Count > 1)
                Conflict("AM182", $"Interface {contract} has multiple owners: " +
                    (originals.Count > 0 ? "original host, " : "") + string.Join(", ", owners.Select(p => p.Id)) + ".",
                    group.First().Plan, target.FullName, [.. originals, .. owners],
                    originals.Count > 0 ? $"Use the existing host implementation of {contract}." :
                        $"Choose a single provider of {contract} across the target and its base classes.");
        }
    }

    private static bool AlreadyImplements(TypeReference type, string contract)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<TypeDefinition>();
        return Visit(type);

        bool Visit(TypeReference current)
        {
            if (!seen.Add(ContractKey(current))) return false;
            var definition = current.Resolve();
            if (!active.Add(definition))
                throw new MixinException("AM180", $"Cyclic interface hierarchy on '{type.FullName}'.");
            var arguments = ContractArguments(current);
            foreach (var implementation in definition.Interfaces)
            {
                var reference = GenericTypes.Substitute(implementation.InterfaceType, arguments, []);
                if (ContractKey(reference) == contract || Visit(reference)) return true;
            }
            active.Remove(definition);
            return false;
        }
    }
}
