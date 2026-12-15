using Astra.Mixin;

namespace Beacon;

[Mixin(typeof(Board), typeof(Kiosk), Id = "beacon.display", Side = MixinSide.Client)]
public static class Display
{
    [Group("display", Max = 1)]
    [ModifyArg("Total", typeof(Tickets), "Line", 0, Point = "beacon.line")]
    public static int Half(int amount) => amount / 2;
}

[Mixin(typeof(Board), typeof(Kiosk), Id = "beacon.ledger", Side = MixinSide.Server)]
public static class Ledger
{
    [ModifyReturnValue("Total")]
    public static int Fee(int amount) => amount + 1;
}
