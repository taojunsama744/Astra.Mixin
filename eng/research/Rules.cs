using Astra.Mixin;

[OptionalMixin("Shop", "Shop")]
public static class Rules
{
    [ModifyConstant("Quote", 5, Point = "lab.unit", Require = 1, Allow = 1)]
    public static int Price(int current) =>
#if NEXT
        current + 2;
#else
        current * 2;
#endif

    [Inject("Tick", At.Return)]
    public static void Visit(CallbackRef<int> result) => result.ReturnValue += 10;
}
