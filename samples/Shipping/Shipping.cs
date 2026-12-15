using Astra.Mixin;
using Shop;

namespace Demo;

[Mixin(typeof(Checkout), Id = "shop.shipping", Priority = 50)]
public static class Shipping
{
    [Inject(nameof(Checkout.Quote), At.Return, CaptureInstance = true)]
    public static void FirstOrder(Checkout checkout, int quantity, CallbackInfo<decimal> info)
    {
        if (checkout.Calls == 1 && quantity > 0) info.ReturnValue += 2m;
    }
}
