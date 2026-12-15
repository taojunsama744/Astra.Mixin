using Astra.Mixin;
using Roastery;

[Mixin(typeof(Order), Id = "roastery.exact")]
public static class Exact
{
    [Redirect(nameof(Order.Prepare), typeof(int[]), ArrayAccess.Write)]
    public static void KeepExact(int[] totals, int index, int amount) => totals[index] = amount;
}
