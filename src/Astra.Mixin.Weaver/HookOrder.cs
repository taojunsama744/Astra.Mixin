namespace Astra.Mixin.Weaver;

// The execution plan and imported snapshots must agree, including the absence
// of a plugin-rank tie breaker when the caller supplies DLLs directly.
internal readonly record struct HookOrder(
    string Assembly, string Target, int Stage, int Priority, int Order, int Rank, string Id, string Handler)
    : IComparable<HookOrder>
{
    public static HookOrder From(Hook hook, ResolvedProfile? profile) =>
        new(hook.Target.Module.Assembly.Name.Name, hook.Info.Name,
            Planner.Stage(hook.Point, hook.Shift, hook.Operation), hook.Priority, hook.Order,
            profile?.Rank(hook.Handler.Module.Assembly.Name.Name) ?? 0, hook.Id, hook.HandlerName);

    public static HookOrder From(HookReport hook, Dictionary<string, int>? ranks) =>
        new(hook.TargetAssembly, hook.Target, Planner.Stage(hook.Point, hook.Shift, hook.Operation),
            hook.Priority, hook.Order, ranks?[hook.Mod] ?? 0, hook.Id, hook.Handler);

    public int CompareTo(HookOrder other)
    {
        int result = string.CompareOrdinal(Assembly, other.Assembly);
        if (result == 0) result = string.CompareOrdinal(Target, other.Target);
        if (result == 0) result = Stage.CompareTo(other.Stage);
        if (result == 0) result = other.Priority.CompareTo(Priority);
        if (result == 0) result = Order.CompareTo(other.Order);
        if (result == 0) result = Rank.CompareTo(other.Rank);
        if (result == 0) result = string.CompareOrdinal(Id, other.Id);
        if (result == 0) result = string.CompareOrdinal(Handler, other.Handler);
        return result;
    }
}
