using Astra.Mixin;
using OpenRA;
using OpenRA.Mods.Common.Traits;

[Mixin(typeof(ProductionQueue), Id = "lab.power")]
public static class PowerDiscount
{
    [ModifyReturnValue(nameof(ProductionQueue.GetProductionCost))]
    public static int Discount(int price, ActorInfo unit)
    {
        // Only the regular power plant qualifies. Try dividing by 3 and check your balance after running Client.cmd.  只改普通发电厂。把 2 改成 3，再运行 Client.cmd，观察余额变化。
        return unit.Name == "powr" ? price / 2 : price;
    }
}
