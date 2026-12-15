using Astra.Mixin;
using Receipt;

[Mixin(typeof(Till), Id = "receipt.ink")]
public static class Ink
{
    [Inject(nameof(Till.Total), At.Custom, Point = "receipt.named", PointArgument = "ink", Shift = Shift.After)]
    public static void Count() => Till.Observed++;

    [ModifyArg(nameof(Till.Total), typeof(Till), nameof(Till.Line), 0,
        Point = "receipt.named", PointArgument = "ink")]
    public static int Double(int units) => checked(units * 2);
}
