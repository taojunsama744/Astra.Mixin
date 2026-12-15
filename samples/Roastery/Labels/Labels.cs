using Astra.Mixin;
using Roastery;

[Mixin(typeof(Order), Id = "roastery.labels")]
public static class Labels
{
    [Inject(nameof(Order.Prepare), At.InvokeAssign, Owner = typeof(Order), Member = "Packing")]
    public static void Breakdown([LocalCapture(typeof(int), TypeOrdinal = 0)] int beans,
        [LocalCapture(typeof(int), TypeOrdinal = 1)] int packing) =>
        Console.WriteLine($"beans={beans} packing={packing}");

    [Redirect(nameof(Order.Prepare), typeof(int[]), ArrayAccess.Write)]
    public static void RoundUp(int[] totals, int index, int amount) =>
        totals[index] = (amount + 4) / 5 * 5;

    [ModifyConstant(nameof(Order.Label), "retail")]
    public static string Format(string original) => original + "-gift";
}
