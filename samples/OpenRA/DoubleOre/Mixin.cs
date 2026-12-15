using Astra.Mixin;
using OpenRA.Mods.Common.Traits;

[Mixin(typeof(PlayerResources), Id = "lab.double-ore")]
public static class DoubleOre
{
    // Change the multiplier for positive deposits. The game still applies storage limits and records earnings.  改这里的 2 即可调整正向入库倍率。容量上限和累计收入继续由游戏处理。
    [Inject(nameof(PlayerResources.GiveResources), At.Head)]
    public static void Multiply(ref int num, CallbackRef callback)
    {
        if (num > 0) num = checked(num * 2);
    }
}
