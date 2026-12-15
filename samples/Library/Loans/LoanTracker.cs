using Astra.Mixin;
using Library;

[Mixin(typeof(Shelf), Id = "library.loans")]
[MixinInterface(typeof(ILoans), Prefix = "Loans_")]
public sealed class LoanTracker
{
    [Unique(Conflict = UniqueConflict.Rename)] private int visits;
    [Unique(Conflict = UniqueConflict.Rename)] private void Count(int amount) => visits += amount;

    [Inject(nameof(Shelf.Loan), At.Return)]
    private void OnLoan(CallbackRef<bool> result)
    {
        if (result.ReturnValue) Count(1);
    }

    private int Loans_Read() => visits;
    private int Loans_get_Item(int multiplier) => visits * multiplier;
}
