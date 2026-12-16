using Mono.Cecil;

namespace Astra.Mixin.Weaver;

/// <summary>Source name and the reason an opt-in name was unavailable. Isolate never claims the source name.</summary>
public sealed record UniqueBinding(string OriginalName, UniqueConflict Conflict, bool HostConflict, bool MixinConflict, int Suffix);

internal static partial class Planner
{
    internal sealed partial class MemberPlan
    {
        private readonly Dictionary<string, string> _keptNames = new(StringComparer.Ordinal);

        private UniqueBinding ReadUnique(MemberReference member, CustomAttribute role)
        {
            var policy = (UniqueConflict)Option<int>(role, "Conflict");
            if (!Enum.IsDefined(policy)) throw Error("AM272", member, "Unknown Unique conflict policy.");
            return new(member.Name, policy, false, false, 0);
        }

        public void AssignUnique(int index, UniqueBinding binding)
        {
            var report = Reports[index];
            bool preserve = !binding.HostConflict && !binding.MixinConflict;
            if (preserve)
            {
                _keptNames.Add(report.Name, binding.OriginalName);
                binding = binding with { Suffix = 0 };
            }
            Reports[index] = report with { Name = preserve ? binding.OriginalName : report.Name, Unique = binding };
        }

        private string FinalName(string reserved) => _keptNames.GetValueOrDefault(reserved, reserved);
    }

    // Wait until optional handlers have been removed. No priority, file order or failed
    // declaration can confer ownership of an unqualified name on the first plugin.
    private static void ResolveUniqueNames(List<MemberPlan> merges, AuditCollector? audit)
    {
        foreach (var plans in merges.GroupBy(m => m.Target))
        {
            var requests = plans.SelectMany(plan => plan.Reports.Select((member, index) => (plan, member, index)))
                .Where(x => x.member.Unique is { Conflict: not UniqueConflict.Isolate })
                .GroupBy(x => x.member.Unique!.OriginalName, StringComparer.Ordinal).ToArray();
            if (requests.Length == 0) continue;
            var target = plans.Key;
            var host = target.Fields.Cast<MemberReference>().Concat(target.Methods).Concat(target.Properties).Concat(target.NestedTypes)
                .Concat(target.Events).ToLookup(m => m.Name, StringComparer.Ordinal);
            var reserved = plans.SelectMany(p => p.Reports).Where(m => m.Kind is MemberKind.UniqueField or
                MemberKind.UniqueMethod or MemberKind.Handler or MemberKind.InterfaceMethod or MemberKind.NestedType or
                MemberKind.VirtualOverride or MemberKind.Intrinsic or MemberKind.IntrinsicDisplace or
                MemberKind.UniqueProperty or MemberKind.UniqueEvent)
                .ToLookup(m => m.Name, StringComparer.Ordinal);

            foreach (var request in requests)
            {
                string name = request.Key;
                bool occupied = host.Contains(name);
                bool competing = request.Count() > 1 || reserved.Contains(name);
                foreach (var (plan, member, index) in request)
                    plan.AssignUnique(index, member.Unique! with { HostConflict = occupied, MixinConflict = competing });
                if (!(occupied || competing) || !request.Any(x => x.member.Unique!.Conflict == UniqueConflict.Error))
                    continue;

                // A field-like event has two CLR rows. Report it once, as the event
                // the author can see, without hiding unrelated declarations.
                var owners = host[name];
                var claims = owners.Where(m => m is not FieldDefinition f || !GeneratedStorage(f) ||
                        !owners.OfType<EventDefinition>().Any(e => Matches(e.EventType, f.FieldType)))
                    .Select(m => new ConflictParticipant(Scope(target), null, "Host", MemberPlan.SourceName(m)))
                    .Concat(reserved[name].Select(m => new ConflictParticipant(m.Mod, m.Id, "Reserved", m.Source)))
                    .Concat(request.Select(x => new ConflictParticipant(x.member.Mod, x.member.Id,
                        $"Unique.{x.member.Unique!.Conflict}", x.member.Source, x.plan.Priority))).ToArray();
                var details = claims.Select(c => $"{c.Id ?? c.Assembly} ({c.Role}) {c.Member}");
                var error = new MixinException("AM273", $"[{Scope(target)}]{target.FullName}::{name} is reserved. " +
                    $"Unique.Error requires an exclusive name. Conflicting declarations: {string.Join(", ", details)}.");
                if (audit == null) throw error;
                audit.Conflict(error, claims, "Use UniqueConflict.Isolate or Rename, or choose a different member name.",
                    Scope(target), target.FullName);
            }
        }
    }
}
