using System.Text.Json;
using Astra.Mixin;
using Oligopoly;

// Only for the reproducible console test. The trade loop and calculations run in Oligopoly.
[Mixin(typeof(Program), Id = "market.test")]
public static class Trade
{
    private static readonly Queue<ConsoleKey> Menu = new([
        ConsoleKey.Enter, ConsoleKey.DownArrow, ConsoleKey.Enter,
        ConsoleKey.DownArrow, ConsoleKey.DownArrow, ConsoleKey.Enter]);
    private static readonly Queue<ConsoleKey> Keys = new([
        ConsoleKey.Enter, // introduction
        ConsoleKey.RightArrow, ConsoleKey.RightArrow, ConsoleKey.DownArrow, ConsoleKey.RightArrow,
        ConsoleKey.Enter, ConsoleKey.Enter, // buy 2 + 1
        ConsoleKey.RightArrow, ConsoleKey.Enter, ConsoleKey.Escape, // sell one and leave
        ConsoleKey.Enter]); // closing screen

    [Redirect("HandleMenuWithOptions", typeof(Console), nameof(Console.ReadKey), CallParameterTypes = new Type[0])]
    public static ConsoleKeyInfo MenuInput() => new('\0', Menu.Dequeue(), false, false, false);

    [Redirect("IntroductionScreen", typeof(Console), nameof(Console.ReadKey), CallParameterTypes = new[] { typeof(bool) }, Allow = 2)]
    [AlsoTarget("BuyOrSellStockScreen")]
    [AlsoTarget("MainMenuScreen")]
    public static ConsoleKeyInfo Input(bool intercept) => new('\0', Keys.Dequeue(), false, false, false);

    [WrapWithCondition("MainMenuScreen", typeof(Console), nameof(Console.Clear), Allow = 2)]
    [AlsoTarget("HandleMenuWithOptions")]
    [AlsoTarget("IntroductionScreen")]
    [AlsoTarget("BuyOrSellStockScreen")]
    public static bool KeepOutput() => false;

    [WrapWithCondition("Main", typeof(Console), "set_CursorVisible", Allow = 2)]
    [AlsoTarget("MainMenuScreen")]
    [AlsoTarget("HandleMenuWithOptions")]
    [AlsoTarget("IntroductionScreen")]
    [AlsoTarget("BuyOrSellStockScreen")]
    public static bool KeepCursor(bool visible) => false;

    // The game normally opens an event screen once more after Escape.
    [WrapWithCondition("GameLoop", typeof(Program), "EventScreen")]
    public static bool ContinueTrading() => !Market.Closing();

    [Inject("BuyOrSellStockScreen", At.Head)]
    public static void Begin([Share("cash")] ref decimal cash, CallbackRef callback) => cash = Market.Cash();

    [Inject("BuyOrSellStockScreen", At.Return)]
    public static void End(bool buying, [Share("cash")] ref decimal cash, CallbackRef callback)
    {
        var list = Market.Companies();
        Console.WriteLine();
        Console.WriteLine("ASTRA_TRADE " + JsonSerializer.Serialize(new
        {
            buying, before = cash, after = Market.Cash(), worth = Market.NetWorth(),
            first = list[0].NumberOfShares, second = list[1].NumberOfShares,
            firstPrice = list[0].SharePrice, secondPrice = list[1].SharePrice
        }));
    }

    [Inject("Main", At.Return)]
    public static void Done(CallbackRef callback)
    {
        if (Keys.Count != 0 || Menu.Count != 0) throw new InvalidOperationException("Input sequence did not complete.");
        Console.WriteLine("ASTRA_TRADE_OK");
    }
}

public static partial class Market
{
    [Invoker(typeof(Program), "get_CloseRequested")]
    public static partial bool Closing();
    [Invoker(typeof(Program), "get_Money")]
    public static partial decimal Cash();
    [Invoker(typeof(Program), "get_Companies")]
    public static partial List<Company> Companies();
    [Invoker(typeof(Program), "CalculateNetWorth")]
    public static partial decimal NetWorth();
}
