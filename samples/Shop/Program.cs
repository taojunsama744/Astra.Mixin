using System.Globalization;
using Shop;

int quantity = args.Length == 0 ? 4 : int.Parse(args[0], CultureInfo.InvariantCulture);
var checkout = new Checkout();
var total = checkout.Quote(quantity);
Console.WriteLine(FormattableString.Invariant($"quantity={quantity} total={total:F2} calls={checkout.Calls}"));

namespace Shop
{
    public sealed class Checkout
    {
        public int Calls { get; private set; }

        public decimal Quote(int quantity)
        {
            Calls++;
            if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity));
            return quantity * 5m;
        }
    }
}
