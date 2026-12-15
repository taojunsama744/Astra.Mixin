using Astra.Mixin;
using Market;

namespace Market.Flash;

[Mixin(typeof(Checkout), Id = "flash.checkout")]
public static class CheckoutRate
{
    [Redirect(nameof(Checkout.Total), typeof(Pricing), nameof(Pricing.Subtotal))]
    public static int Reprice(int units) => checked(Pricing.Subtotal(units) + 1);
}

[Mixin(typeof(Pricing), Id = "flash.unit")]
public static class UnitRate
{
    [Redirect(nameof(Pricing.Subtotal), typeof(Catalog), "get_UnitPrice")]
    public static int UnitPrice() => 4;
}

[Mixin(typeof(Checkout), Id = "flash.bulk")]
public static class BulkRebate
{
    [Inject(nameof(Checkout.Total), At.Return)]
    public static void Rebate(int units, CallbackInfo<int> info)
    {
        if (units >= 10) info.ReturnValue--;
    }
}
