using Astra.Mixin;
using Pulse;

[Mixin(typeof(Meter), Id = "pulse.guard", Priority = 100)]
public static class Guard
{
    [Inject(nameof(Meter.Record), At.Head, Cancellable = true)]
    public static void Validate(int channel, ref int ticks, CallbackRef<int> callback)
    {
        if (ticks < 0) callback.CancelWith(-1);
        else ticks = Math.Min(10, ticks);
    }
}
