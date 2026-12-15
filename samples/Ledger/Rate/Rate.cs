using Astra.Mixin;
using Ledger;

[Mixin(typeof(Account), Id = "ledger.rate")]
public sealed class Rate
{
    [Overwrite("Bonus")]
    private int Triple(int visit) => 3 * visit;
}
