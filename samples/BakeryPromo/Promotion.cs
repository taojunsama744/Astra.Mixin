using Astra.Mixin;
using Bakery;

namespace BakeryPromo;

[Mixin(typeof(Receipt), Id = "bakery.promotion")]
public static class Promotion
{
    private const string Checkout = nameof(Receipt.Checkout);
    private const string Charge = nameof(PriceBook.Charge);

    [Inject(Checkout, At.Invoke, Owner = typeof(PriceBook), Member = Charge,
        Require = 2, Ordinal = 1, Shift = Shift.Before)]
    public static void Before() => Console.WriteLine("before-offer");

    // Only the second purchase, after the regular line was recorded, qualifies.
    [Slice(FromOwner = typeof(Receipt), From = nameof(Receipt.Regular),
        FromKind = At.Field, FromAccess = FieldAccess.Write)]
    [ModifyArg(Checkout, typeof(PriceBook), Charge)]
    public static int FreeUnit(int units) => units >= 4 ? units - 1 : units;

    [Slice(FromOwner = typeof(Receipt), From = nameof(Receipt.Regular),
        FromKind = At.Field, FromAccess = FieldAccess.Write)]
    [Redirect(Checkout, typeof(PriceBook), Charge)]
    public static int MemberPrice(PriceBook book, int units) => checked((book.UnitPrice - 1) * units);

    [Inject(Checkout, At.Invoke, Owner = typeof(PriceBook), Member = Charge,
        Require = 2, Ordinal = 1, Shift = Shift.After)]
    public static void After() => Console.WriteLine("after-offer");

    [Inject(Checkout, At.Field, Owner = typeof(Receipt), Member = nameof(Receipt.Offer),
        Access = FieldAccess.Write, Shift = Shift.After, CaptureInstance = true)]
    public static void Posted(Receipt receipt) =>
        Console.WriteLine(FormattableString.Invariant($"posted={receipt.Offer}"));
}
