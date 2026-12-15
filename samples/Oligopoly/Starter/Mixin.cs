using Astra.Mixin;
using Oligopoly;

[Mixin(typeof(Program), Id = "market.starter")]
public static class Starter
{
    // Change only the initial deposit. The game still accounts for later trades.  仅修改初始化时传给属性 setter 的金额。后续交易仍由游戏记账。
    [ModifyArg("InitializeGame", typeof(Program), "set_Money", 0)]
    public static decimal AddBudget(decimal amount) => amount + 2000m;
}
