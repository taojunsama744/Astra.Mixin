using Astra.Mixin;
using Station;

[Mixin(typeof(TicketDesk), Id = "station.promo")]
public static class Promo
{
    [ModifyExpressionValue(nameof(TicketDesk.Quote), typeof(TicketDesk), nameof(TicketDesk.Rate),
        Kind = At.Field, ParameterTypes = new[] { typeof(int) })]
    public static int AddService(int rate) => rate + 2;

    [Inject(nameof(TicketDesk.Quote), At.Return, ParameterTypes = new[] { typeof(int) }, CaptureInstance = true)]
    public static void Apply(TicketDesk desk, CallbackInfo<int> result) =>
        result.ReturnValue -= TicketDesk.Discount(desk);
}
