using System.Globalization;
using Market;

int units = args.Length == 0 ? 4 : int.Parse(args[0], CultureInfo.InvariantCulture);
Console.WriteLine(FormattableString.Invariant($"units={units} total={Checkout.Total(units)}"));

namespace Market
{
    public static class Checkout
    {
        public static int Total(int units) => Pricing.Subtotal(units);
    }
}
