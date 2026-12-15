using Astra.Mixin;
using Parcel;

[Mixin(typeof(Desk), Id = "parcel.allowance", Priority = 50)]
public static class Allowance
{
    [WrapOperation(nameof(Desk.Quote), typeof(Carrier), nameof(Carrier.Charge))]
    public static int FirstKiloFree(Carrier carrier, int kg, Func<Carrier, int, int> next)
    {
        Console.WriteLine("allowance.in");
        int amount = next(carrier, Math.Max(0, kg - 1));
        Console.WriteLine("allowance.out");
        return amount;
    }

    [ModifyExpressionValue(nameof(Desk.Quote), typeof(Carrier), nameof(Carrier.Charge))]
    public static int ServiceFee(int amount) => amount == 0 ? 0 : checked(amount + 2);

    // Slot 0 is 'amount' in this host build. Check the plan after compiler or host changes.
    [ModifyVariable(nameof(Desk.Quote), 0, LocalAccess.Store)]
    public static int Limit(int amount) => Math.Min(amount, 30);
}
