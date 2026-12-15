using Astra.Mixin;
using Shop;

namespace Demo;

[Mixin(typeof(Checkout), Id = "shop.discount", Priority = 100)]
public static class Discount
{
    [Inject(nameof(Checkout.Quote), At.Head, Cancellable = true)]
    public static void Validate(ref int quantity, CallbackInfo<decimal> info)
    {
        if (quantity <= 0) info.CancelWith(0m);
        else quantity = Math.Min(quantity, 10);
    }

    [Inject(nameof(Checkout.Quote), At.Return)]
    public static void Apply(CallbackInfo<decimal> info) => info.ReturnValue *= 0.80m;
}
