using Roastery;

var order = new Order();
Console.WriteLine($"{Order.Label()} total={order.Prepare(2)}");

namespace Roastery
{
    public sealed class Order
    {
        public int UnitPrice = 4;
        private readonly int[] totals = new int[1];

        public static string Label() => "retail";

        public int Prepare(int bags)
        {
            int beans = bags * UnitPrice;
            int packing = Packing(bags);
            Validate(ref beans, ref packing);
            totals[0] = beans + packing;
            return totals[0];
        }

        private static int Packing(int bags) => (bags + 1) / 2;
        private static void Validate(ref int beans, ref int packing)
        {
            beans = Math.Max(0, beans);
            packing = Math.Max(0, packing);
        }
    }
}
