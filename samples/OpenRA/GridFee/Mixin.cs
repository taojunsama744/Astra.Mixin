using Astra.Mixin;
using OpenRA;
using OpenRA.Mods.Common.Traits;

// Both builds use this source. Pick one to choose when the fee runs.  两次编译共享同一份源码，只有顺序不同。每次只选择其中一个版本。
[Mixin(typeof(ProductionQueue), Id = "lab.grid-fee")]
public static class GridFee
{
#if FEE_BEFORE
    private const int Position = -100;
#else
    private const int Position = 100;
#endif
    [Inject(nameof(ProductionQueue.GetProductionCost), At.Return, Order = Position)]
    public static void AddConnectionFee(ActorInfo unit, CallbackInfo<int> callback)
    {
        if (unit.Name == "powr") callback.ReturnValue = checked(callback.ReturnValue + 60);
    }
}
