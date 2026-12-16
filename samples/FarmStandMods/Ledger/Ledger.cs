using Astra.Mixin;
using FarmStand;
using FarmStand.Contracts;

[Mixin(typeof(Stand), Id = "farm.ledger"), MixinInterface]
public sealed class Ledger : IQuoteHistory
{
    // Each stand keeps its own history. 每个摊位单独保存报价记录。
    public int Units { get; private set; }
    public int Highest { get; private set; } = -1;
    public event Action<string, int>? Quoted;

    [Unique]
    private static T Max<T>(T a, T b) where T : IComparable<T> => a.CompareTo(b) >= 0 ? a : b;

    [Inject(nameof(Stand.Quote), At.Return)]
    private void Record(string item, int price, int units, int fee, CallbackRef<int> result)
    {
        Units += units;
        Highest = Max(Highest, result.ReturnValue);
        Quoted?.Invoke(item, result.ReturnValue);
    }
}
