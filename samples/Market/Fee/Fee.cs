using Astra.Mixin;
using Market;

[Mixin(typeof(Checkout), Id = "fee.service")]
public static class Fee
{
    [WrapOperation(nameof(Checkout.Total), typeof(Pricing), nameof(Pricing.Subtotal))]
    public static int Add(int units, Func<int, int> next) => checked(next(units) + 1);
}
