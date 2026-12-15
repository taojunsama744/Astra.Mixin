using Astra.Mixin;
using Pulse;

[Mixin(typeof(Meter), Id = "pulse.stats", Priority = 20)]
public static class Stats
{
    // Aggregate all attempts in this single-threaded demo, including cancellations.
    private static int _attempts, _skipped;

    [WrapMethod(nameof(Meter.Record))]
    public static int Count(Meter meter, int channel, int ticks, Func<Meter, int, int, int> next)
    {
        _attempts++;
        int before = meter.Accepted;
        int result = next(meter, channel, ticks);
        if (before == meter.Accepted) _skipped++;
        return result;
    }

    [Inject(nameof(Meter.Summary), At.Return)]
    public static void Append(CallbackInfo<string> callback)
        => callback.ReturnValue += $" attempts={_attempts} skipped={_skipped}";
}
