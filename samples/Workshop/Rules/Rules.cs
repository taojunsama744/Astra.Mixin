using Astra.Mixin;
using Workshop;

namespace WorkshopRules;

[Mixin(typeof(Counter), Id = "workshop.offers")]
public static class Offers
{
    [Inject(nameof(Counter.Quote), At.Return, ParameterTypes = new[] { typeof(int) })]
    public static void Save(CallbackInfo<int> result) => result.ReturnValue = Pricing.Discount(result.ReturnValue);

    [Inject(nameof(Counter.Fee), At.Return)]
    public static void Reduce(CallbackRef<int> result) => result.ReturnValue--;

    [Inject(nameof(Counter.Fee), At.Head)]
    public static void Before(CallbackInfo<int> callback) { }
}

public static partial class Pricing
{
    [Invoker(typeof(Counter), "Discount")]
    public static partial int Discount(int price);
}
