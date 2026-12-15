using Astra.Mixin;

namespace Transit.Pass;

[Mixin(typeof(TicketDesk), Id = "transit.pass")]
public static class Pass
{
    // Apply one discount to each order, under exactly one of the two pricing APIs.
    [Group("price", Min = 1, Max = 1)]
    [ModifyReturnValue("Quote", ParameterTypes = new[] { typeof(int) }, Require = 0)]
    [AlsoTarget("Fare", ParameterTypes = new[] { typeof(int) })]
    public static int Discount(int subtotal) => subtotal - 1;

    // Only change the second order. A third order is allowed, and visible to audit.
    [ModifyArg(nameof(TicketDesk.Batch), typeof(TicketDesk), "Order", 0,
        Require = 2, Expect = 2, Allow = 3, Ordinal = 1)]
    public static int OneFreeRide(int riders) => riders - 1;
}
