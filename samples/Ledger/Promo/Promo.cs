using Astra.Mixin;
using Ledger;
using Ledger.Api;

[Mixin(typeof(Account), Id = "ledger.promo")]
public static class Promo
{
    [Inject(nameof(Account.Earn), At.Return, CaptureInstance = true)]
    public static void Apply(Account account, CallbackInfo<int> info)
    {
        // Account is sealed and does not yet implement IRewards at compile time.
        if ((object)account is IRewards { Visits: < 2 } rewards)
            info.ReturnValue = rewards.Claim();
    }
}
