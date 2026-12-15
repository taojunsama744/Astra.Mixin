using Pulse;

var meter = new Meter();
int[] quotes = [meter.Record(0, 3), meter.Record(1, 12), meter.Record(0, -2), meter.Record(1, 5)];
Console.WriteLine($"readings={string.Join(',', quotes)} {meter.Summary()}");

namespace Pulse
{
    public sealed class Meter
    {
        private readonly int[] _units = new int[2];
        public int Accepted { get; private set; }

        public int Record(int channel, int ticks)
        {
            _units[channel] += ToUnits(ticks);
            Accepted++;
            return _units[channel];
        }

        public static int ToUnits(int ticks) => ticks;
        public string Summary() => $"units={_units[0]},{_units[1]} accepted={Accepted}";
    }
}
