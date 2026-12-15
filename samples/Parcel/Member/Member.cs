using Astra.Mixin;
using Parcel;

[Mixin(typeof(Desk), Id = "parcel.member", Priority = 100)]
public static class Member
{
    [WrapOperation(nameof(Desk.Quote), typeof(Carrier), nameof(Carrier.Charge))]
    public static int Discount(Carrier carrier, int kg, Func<Carrier, int, int> next)
    {
        if (kg == 0)
        {
            Console.WriteLine("member.free");
            return 0;
        }
        Console.WriteLine("member.in");
        int amount = next(carrier, kg);
        Console.WriteLine("member.out");
        return Math.Max(0, amount - 3);
    }
}
