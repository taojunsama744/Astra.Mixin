using Astra.Mixin;
using Signal;

[Mixin(typeof(Sensor), Id = "signal.read")]
public static class SignalRules
{
    [Inject(nameof(Sensor.Read), At.Invoke, Owner = typeof(Sensor), Member = nameof(Sensor.Scale), Require = 2)]
    [AlsoAt(At.Constant, Constant = 7)]
    public static void Trace() => Console.Write("·");

    [Inject(nameof(Sensor.Read), At.InvokeAssign, Owner = typeof(Sensor), Member = nameof(Sensor.Scale))]
    public static void Record([LocalCapture(0)] int level) => Console.Write($"scaled={level}");

    [Inject(nameof(Sensor.Read), At.Jump, Jump = JumpKind.Conditional)]
    public static void Check() => Console.WriteLine("check");

    // Debug can share a single ret. Keep the below-threshold result unchanged on either build.
    [Inject(nameof(Sensor.Read), At.Tail)]
    public static void Calibrate(CallbackRef<int> result)
    {
        if (result.ReturnValue > 0) result.ReturnValue++;
    }
}
