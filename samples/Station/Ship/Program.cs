using Shipping;

var desk = new K();
#if UPGRADE
Console.WriteLine($"fare={desk.q(3)} code={desk.c("XZ")}");
#else
Console.WriteLine($"fare={desk.b(3)} code={desk.c("XZ")}");
#endif

namespace Shipping
{
    public sealed class K
    {
        public int a = 4;
#if UPGRADE
        public long b(long trips) => a * trips;
        public int q(int trips) => a * trips;
#else
        public int b(int trips) => a * trips;
#endif
        public int c(string code) => 100 + code.Length;
        public static int d(K desk) => desk.a / 2;
    }
}
