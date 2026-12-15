using Astra.Mixin;
using Pulse;

[Mixin(typeof(Meter), Id = "pulse.tariff")]
public static class Tariff
{
    [Inject(nameof(Meter.Record), At.Return)]
    public static void Quote(int channel, int ticks, CallbackRef<int> callback)
        => callback.ReturnValue = checked(callback.ReturnValue * (channel == 0 ? 2 : 3));
}
