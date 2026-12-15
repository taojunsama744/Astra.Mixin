using Twin;

#if BROKEN
int south = new South().RevisedQuote(3);
#else
int south = new South().Quote(3);
#endif
Console.WriteLine($"north={new North().Quote(3)} south={south}");

namespace Twin
{
    public interface IShop
    {
        bool HasVoucher { get; }
    }

    public sealed class North : IShop
    {
        public bool HasVoucher => true;
        public int Quote(int quantity) => quantity * 4;
    }

    public sealed class South : IShop
    {
        public bool HasVoucher => false;
#if BROKEN
        // A new version renamed only the second method.
        public int RevisedQuote(int quantity) => quantity * 6;
#else
        public int Quote(int quantity) => quantity * 6;
#endif
    }

    public sealed class Pricing
    {
        private static int _discount = 1;
        private static int Apply(int amount) => amount - _discount;
    }
}
