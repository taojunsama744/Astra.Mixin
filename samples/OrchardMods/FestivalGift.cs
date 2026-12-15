using Astra.Mixin;

// Build without a game reference. Versions without Festival skip this mixin.  这个 Mod 独立编译，不需要引用游戏程序集。没有 Festival 类的版本自动跳过。
[OptionalMixin("Orchard", "Orchard.Festival", Id = "farm.gift")]
public static class FestivalGift
{
    [ModifyReturnValue("Reward")]
    public static int DoubleReward(int value) => value * 2;
}
