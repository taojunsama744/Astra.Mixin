using System.Globalization;
using Parcel;

int kg = args.Length == 0 ? 4 : int.Parse(args[0], CultureInfo.InvariantCulture);
ArgumentOutOfRangeException.ThrowIfNegative(kg);
var carrier = new Carrier();
var desk = new Desk();
var amount = desk.Quote(carrier, kg);
Console.WriteLine(FormattableString.Invariant($"kg={kg} amount={amount} charges={carrier.Calls} quotes={desk.Quotes}"));

namespace Parcel
{
    public sealed class Carrier
    {
        public int Calls { get; private set; }

        public int Charge(int kg)
        {
            Calls++;
            return checked(kg * 5);
        }
    }

    public sealed class Desk
    {
        public int Quotes { get; private set; }

        public int Quote(Carrier carrier, int kg)
        {
            int amount;
            try { amount = carrier.Charge(kg); }
            finally { Quotes++; }
            return amount;
        }
    }
}
