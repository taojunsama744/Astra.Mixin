using Astra.Mixin;
using Delivery;

[Mixin(typeof(Rates), Id = "delivery.rebate")]
public static class Rebate
{
    [Inject(nameof(Rates.Quote), At.Head, Cancellable = true)]
    public static void Validate(int boxes, CallbackInfo<int> callback)
    {
        if (boxes <= 0) callback.CancelWith(0);
    }

    [ModifyReturnValue(nameof(Rates.Quote))]
    public static int Discount(int total) => Math.Max(0, total - 2);
}
