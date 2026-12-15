using Workshop;

Console.WriteLine($"total={Counter.Quote(3)} label={Counter.Quote("A")} fee={Counter.Fee()}");

namespace Workshop
{
    public sealed class Counter
    {
        public static int Quote(int units) => units * 5;
        public static string Quote(string label) => label;
        public static int Fee() => 4;
        private static int Discount(int price) => price - 2;
    }
}
