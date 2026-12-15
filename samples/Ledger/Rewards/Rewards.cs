using Astra.Mixin;
using Ledger;
using Ledger.Api;

[Mixin(typeof(Account), Id = "ledger.rewards"), MixinInterface]
public sealed class Rewards : IRewards
{
    [Shadow("_points")] private int balance;
    [Shadow] private int Bonus(int visit) => throw new NotSupportedException();
    [Unique] private int visits;

    public int Visits => visits;
    public int Claim() => balance += Bonus(++visits);
}
