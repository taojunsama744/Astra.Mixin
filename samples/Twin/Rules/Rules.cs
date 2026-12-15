using Astra.Mixin;

namespace Twin;

[Mixin(typeof(North), typeof(South), Id = "twin.offer")]
public static class Rules
{
    // Require one active binding in each shop, including when the selector is optional.
    [Group("quote", Min = 1, Max = 1)]
    [Inject("Quote", At.Return, Id = "voucher", CaptureInstance = true,
        Cancellable = true, CancelOnSet = true, Require = 0)]
    public static void Apply(IShop shop, CallbackRef<int> result)
    {
        if (result.Id != "voucher" || result.Point != At.Return || !shop.HasVoucher) return;
        PricingAccess.SetDiscount(2);
        result.ReturnValue = PricingAccess.Apply(result.ReturnValue);
    }

    [ModifyReturnValue("Quote", Order = 10, Require = 0)]
    public static int AddFee(int amount) => amount + 1;
}

public static partial class PricingAccess
{
    [Accessor(typeof(Pricing), "_discount")]
    public static partial void SetDiscount(int amount);

    [Invoker(typeof(Pricing), "Apply")]
    public static partial int Apply(int amount);
}
