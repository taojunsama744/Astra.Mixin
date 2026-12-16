using FarmStand;

var shop = new Stand();
int apple = shop.Quote("apple", 100, 3, 60);
int pear = shop.Quote("pear", 100, 3, 60);
Console.WriteLine($"apple={apple} pear={pear} affordable={shop.CanBuy(250, apple)}");

namespace FarmStand
{
    public sealed class Stand
    {
        // Only the subtotal is eligible for a discount. The delivery fee stays fixed.
        // 折扣只影响小计，配送费保持不变。
        public int Quote(string item, int price, int units, int fee) => checked(price * units + fee);

        public bool CanBuy(int coins, int total) => coins >= total;
    }
}
