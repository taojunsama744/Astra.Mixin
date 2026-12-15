using Signal;

Console.WriteLine($"low={Sensor.Read(2)} high={Sensor.Read(5)}");

namespace Signal
{
    public static class Sensor
    {
        public static int Scale(int input) => input * 2;
        private static void Clamp(ref int value) => value = Math.Clamp(value, 0, 100);

        public static int Read(int input)
        {
            int level = Scale(input);
            Clamp(ref level);
            if (level < 7) return 0;
            return level;
        }
    }
}
