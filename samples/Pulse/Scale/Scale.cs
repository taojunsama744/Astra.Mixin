using Astra.Mixin;
using Pulse;

[Mixin(typeof(Meter), Id = "pulse.scale")]
public static class Scale
{
    [WrapOperation(nameof(Meter.Record), typeof(Meter), nameof(Meter.ToUnits))]
    public static int Calibrate(int ticks, Func<int, int> next) => checked(next(ticks) * 2);
}
