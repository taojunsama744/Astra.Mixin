using Astra.Mixin;
using OpenRA;
using OpenRA.Mods.Common.Traits;

// Conflict demonstration only. A full replacement loses other price adjustments. Do not load this mod alone.  仅供冲突预检。替换完整方法会丢失游戏的其他价格修正，勿单独启用。
[Mixin(typeof(ProductionQueue), Id = "lab.fixed-price", Priority = 999)]
public sealed class FixedPrice
{
    [Overwrite(nameof(ProductionQueue.GetProductionCost))]
    private int ReplaceCost(ActorInfo unit) =>
        unit.Name == "powr" ? 120 : unit.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
}
