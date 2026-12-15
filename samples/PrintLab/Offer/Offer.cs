using Astra.Mixin;
using PrintLab;

[Mixin(typeof(PrintDesk), Id = "printlab.offer")]
public static class Offer
{
    [ModifyArgs(nameof(PrintDesk.Quote), typeof(PrintDesk), "Charge")]
    public static void Apply(ref int copies, ref int rate, [LocalCapture(0)] int credits)
    {
        copies = Math.Max(0, copies - credits);
        rate = Math.Max(1, rate - 1);
    }

    [Inject(nameof(PrintDesk.Quote), At.Return)]
    public static void Receipt(int requested, [LocalCapture(0)] int credits, CallbackInfo<int> info)
        => Console.WriteLine($"requested={requested} credits={credits} due={info.ReturnValue}");
}
