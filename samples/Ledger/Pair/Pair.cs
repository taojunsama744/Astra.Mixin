using Astra.Mixin;
using Ledger;

[Mixin(typeof(Account), Id = "ledger.pair")]
public sealed class PairRule
{
    [Unique] private int visits;
    [Unique] private int Next() => ++visits % 2 == 0 ? 5 : 0;

    [Inject(nameof(Account.Earn), At.Head)]
    private void OnVisit(ref int points, CallbackInfo<int> info) => points += Next();
}
