using System.Globalization;
using Bakery;

int units = args.Length == 0 ? 4 : int.Parse(args[0], CultureInfo.InvariantCulture);
ArgumentOutOfRangeException.ThrowIfLessThan(units, 1);
var receipt = new Receipt();
int total = receipt.Checkout(new PriceBook(5), units);
Console.WriteLine(FormattableString.Invariant($"regular={receipt.Regular} offer={receipt.Offer} total={total}"));

namespace Bakery
{
    public sealed class PriceBook(int unitPrice)
    {
        public int UnitPrice { get; } = unitPrice;
        public int Charge(int units) => checked(units * UnitPrice);
    }

    public sealed class Receipt
    {
        public int Regular;
        public int Offer;

        public int Checkout(PriceBook book, int units)
        {
            Regular = book.Charge(1);
            Offer = book.Charge(units);
            return checked(Regular + Offer);
        }
    }
}
