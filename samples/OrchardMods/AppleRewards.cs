using Astra.Mixin;
using Orchard;

[Mixin(typeof(Rewards), Id = "farm.apples")]
public static class AppleRewards
{
    // Give takes the item ID first and the quantity second. Index 1 selects the quantity.  Give 的参数依次为物品 ID、数量。下标 1 选中数量。
    [ModifyArg(nameof(Rewards.OpenCrate), typeof(Rewards), nameof(Rewards.Give), 1,
        StringArg = "apple")]
    public static int MoreApples(int count) => count * 2;
}
