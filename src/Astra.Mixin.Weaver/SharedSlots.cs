using Mono.Cecil;

namespace Astra.Mixin.Weaver;

internal readonly record struct SharedSlot(string Id, string? Namespace, TypeReference Type)
{
    // Distinguish an explicit namespace from a mixin with the same name.
    public (bool Explicit, string Scope, string Id) Key(string owner) => (Namespace != null, Namespace ?? owner, Id);
}

internal static partial class Planner
{
    internal static bool ValidShareId(string? id) => ValidCallbackId(id) && id == id!.Trim();

    private static SharedSlot[] ReadShares(MethodDefinition handler, CustomAttribute patch, At? point,
        bool constructor, Func<string, string, MixinException> fail)
    {
        var items = handler.Parameters.SelectMany(p => p.CustomAttributes.Where(Is<ShareAttribute>)
            .Select(a => (Parameter: p, Attribute: a))).ToArray();
        if (items.Length == 0) return [];
        bool direct = Is<ModifyReturnValueAttribute>(patch);
        bool callback = !direct && (point is At.Head or At.Return or At.Tail ||
            point == At.Invoke && Option<bool>(patch, "Cancellable"));
        int first = handler.Parameters.Count - items.Length - (callback ? 1 : 0);
        if (constructor || !direct && !Is<InjectAttribute>(patch) || first < (direct || Option<bool>(patch, "CaptureInstance") ? 1 : 0))
            throw fail("AM217", "Use Share on ordinary Inject or ModifyReturnValue handlers after inputs and before the callback.");
        var slots = new SharedSlot[items.Length];
        var keys = new HashSet<(string?, string)>();
        for (int i = 0; i < items.Length; i++)
        {
            var (p, attribute) = items[i];
            string? id = attribute.ConstructorArguments[0].Value as string;
            var scope = Option<string>(attribute, "Namespace");
            if (p.Index != first + i || p.IsIn || p.IsOut || p.ParameterType is not ByReferenceType reference ||
                !SafeType(reference.ElementType) || reference.ElementType.MetadataType == MetadataType.Void ||
                p.CustomAttributes.Any(Is<LocalCaptureAttribute>) || !ValidShareId(id) ||
                Has(attribute, "Namespace") && !ValidShareId(scope) || !keys.Add((scope, id!)))
                throw fail("AM217", $"Invalid Share '{p.Name}'. Use distinct non-empty IDs and contiguous ref values before the callback.");
            slots[i] = new(id!, scope, reference.ElementType);
        }
        return slots;
    }

    private static void CheckShares(List<Hook> hooks, AuditCollector? audit, ConflictSources sources)
    {
        if (!hooks.Any(h => h.Shares.Length != 0)) return;
        foreach (var group in hooks.SelectMany(h => h.Shares.Select(s => (Hook: h, Slot: s)))
                     .GroupBy(p => (p.Hook.Target, Key: p.Slot.Key(p.Hook.Id))))
        {
            var first = group.First();
            if (group.All(p => Matches(first.Slot.Type, p.Slot.Type))) continue;
            var owners = group.Select(p => ConflictParticipant.FromHook(p.Hook) with
            {
                Role = $"Share {TargetFingerprint.TypeName(p.Slot.Type)}"
            }).ToArray();
            var why = $"Share '{group.Key.Key.Id}' in {first.Hook.Info.Name} has incompatible types. " +
                string.Join(", ", owners.Select(p => $"{p.Id} / {p.Role}")) +
                sources.Describe(group.Select(p => (p.Hook.Id, p.Hook.Handler)));
            var error = new MixinException("AM218", why);
            if (audit == null) throw error;
            audit.Conflict(error, owners, "Use the exact same value type or a different Share ID or namespace.",
                first.Hook.Target.Module.Assembly.Name.Name, first.Hook.Info.Name);
        }
    }
}
