using Astra.Mixin;

namespace Market.Promotions;

[Mixin(typeof(Pricing), Id = "market.discount")]
public static class Discount
{
    [ModifyReturnValue(nameof(Pricing.Subtotal))]
    public static int Apply(int subtotal) => Rules.Discount(subtotal);
}

[Mixin(typeof(Checkout), Id = "market.shipping")]
public static class Shipping
{
    [Inject(nameof(Checkout.Total), At.Return)]
    public static void Add(CallbackInfo<int> info) => info.ReturnValue += 2;
}
