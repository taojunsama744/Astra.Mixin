using Astra.Mixin;
using Roastery;

[Mixin(typeof(Order), Id = "roastery.rates")]
public static class Rates
{
    [Redirect(nameof(Order.Prepare), typeof(Order), nameof(Order.UnitPrice), FieldAccess.Read)]
    public static int SpecialPrice(Order order) => order.UnitPrice + 1;

    [ModifyVariable(nameof(Order.Prepare), typeof(int), LocalAccess.Store, TypeOrdinal = 1)]
    public static int GiftWrap(int packing) => packing + 2;
}
