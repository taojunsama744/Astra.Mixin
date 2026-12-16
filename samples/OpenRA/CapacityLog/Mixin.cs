using Astra.Mixin;
using OpenRA.Mods.Common.Traits;

public interface ICapacityHistory
{
    int Peak { get; }
    event Action<int> Changed;
}

// Each player's statistics live on their own PlayerResources instance.
// 每个玩家各自记录峰值，既不改游戏字段，也不用全局字典。
[Mixin(typeof(PlayerResources), Id = "lab.capacity.history"), MixinInterface]
public sealed class CapacityHistory : ICapacityHistory
{
    [Shadow] public int ResourceCapacity;
    public int Peak { get; private set; } = -1;
    public event Action<int> Changed;

    [Unique]
    private static T Max<T>(T a, T b) where T : IComparable<T> => a.CompareTo(b) >= 0 ? a : b;

    [Inject(nameof(PlayerResources.AddStorageCapacity), At.Return)]
    [AlsoTarget(nameof(PlayerResources.RemoveStorageCapacity))]
    private void Record(CallbackRef callback)
    {
        Peak = Max(Peak, ResourceCapacity);
        Changed?.Invoke(ResourceCapacity);
    }
}

// Subscribe for one operation, including exceptional exits.
// 只观察本次操作，异常退出时也取消订阅。
[Mixin(typeof(PlayerResources), Id = "lab.capacity.log")]
public static class CapacityLog
{
    [WrapMethod(nameof(PlayerResources.AddStorageCapacity))]
    [AlsoTarget(nameof(PlayerResources.RemoveStorageCapacity))]
    public static void Print(PlayerResources player, int capacity, Action<PlayerResources, int> next)
    {
        var history = (ICapacityHistory)(object)player;
        void Show(int current) => Console.Error.WriteLine($"capacity={current} peak={history.Peak}");
        history.Changed += Show;
        try { next(player, capacity); }
        finally { history.Changed -= Show; }
    }
}
