using Astra.Mixin;
using Ledger;

[Mixin(typeof(Account), Id = "ledger.bonus")]
public sealed class BonusRule
{
    [Shadow("_points")] private int balance;
    [Shadow] private int Bonus(int visit) => throw new NotSupportedException();

    [Unique] private int visits;
    [Unique] private int Next() => Bonus(++visits);

    [Inject(nameof(Account.Earn), At.Return)]
    private void Award(CallbackInfo<int> info)
    {
        balance += Next();
        info.ReturnValue = balance;
    }
}
