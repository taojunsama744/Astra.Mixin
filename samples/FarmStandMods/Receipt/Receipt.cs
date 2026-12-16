using Astra.Mixin;
using FarmStand;
using FarmStand.Contracts;

[Mixin(typeof(Stand), Id = "farm.receipt")]
public static class Receipt
{
    [WrapMethod(nameof(Stand.Quote))]
    public static int Print(Stand shop, string item, int price, int units, int fee,
        Func<Stand, string, int, int, int, int> next)
    {
        // The original sealed type gains this interface at load time. 游戏首次加载时才会有这个接口。
        if ((object)shop is not IQuoteHistory history) return next(shop, item, price, units, fee);
        history.Quoted += OnQuote;
        try
        {
            int total = next(shop, item, price, units, fee);
            Console.WriteLine($"units={history.Units} highest={history.Highest}");
            return total;
        }
        finally { history.Quoted -= OnQuote; }
    }

    private static void OnQuote(string item, int amount) => Console.WriteLine($"{item}={amount}");
}
