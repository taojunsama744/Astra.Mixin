using Astra.Mixin;
using Pulse;

// Deliberately exclusive. Kept outside the default mods directory for conflict checks.
[Mixin(typeof(Meter), Id = "pulse.fixed", Priority = 999)]
public class Fixed
{
    [Overwrite(nameof(Meter.Record))]
    private int Replace(int channel, int ticks) => 1;
}
