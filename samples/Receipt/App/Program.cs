using Receipt;

Console.WriteLine($"total={Till.Total()} observed={Till.Observed}");

namespace Receipt
{
    public static class Till
    {
        public static int Observed;
        public static int Total() => Line(2, "paper") + Line(3, "ink") + Line(4, "paper");
        public static int Line(int units, string product) => units * 5;
    }
}
