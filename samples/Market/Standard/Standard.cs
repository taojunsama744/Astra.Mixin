using Astra.Mixin;
using Market;

namespace Market.Standard;

[Mixin(typeof(Checkout), Id = "standard.checkout")]
public static class CheckoutRate
{
    [Redirect(nameof(Checkout.Total), typeof(Pricing), nameof(Pricing.Subtotal))]
    public static int Reprice(int units) => checked(Pricing.Subtotal(units) + 3);
}

[Mixin(typeof(Pricing), Id = "standard.unit")]
public static class UnitRate
{
    [Redirect(nameof(Pricing.Subtotal), typeof(Catalog), "get_UnitPrice")]
    public static int UnitPrice() => 6;
}
