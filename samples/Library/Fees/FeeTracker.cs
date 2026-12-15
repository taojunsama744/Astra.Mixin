using Astra.Mixin;
using Library;

[Mixin(typeof(Shelf), Id = "library.fees")]
[MixinInterface(typeof(IFees), Prefix = "Fees_")]
public sealed class FeeTracker
{
    [Shadow("Available", Aliases = new[] { "Copies" }, SearchBaseTypes = true)]
#pragma warning disable CS0649 // Bound to the original host field by Shadow.
    private int stock;
#pragma warning restore CS0649

    [Shadow(DeclaringType = typeof(Inventory), Prefix = "Base_", Aliases = new[] { "Charge" })]
    private int Base_Fee(int days) => throw new NotSupportedException();

    [Unique(Conflict = UniqueConflict.Rename)] private int visits;
    [Unique(Conflict = UniqueConflict.Rename)] private void Count(int amount) => visits += amount;

    [Inject(nameof(Shelf.Loan), At.Return)]
    private void OnLoan(int days, CallbackRef<bool> result)
    {
        if (result.ReturnValue && stock >= 0) Count(Base_Fee(days));
    }

    private int Fees_Read() => visits;
}
