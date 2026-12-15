using Astra.Mixin;
using OpenRA;
using OpenRA.Mods.Common.Traits;
using System.Text.Json;

// Only trace the order that actually queues a power plant, not sidebar estimates.
// These probes observe the same callback value at four points, without assigning it.
[Mixin(typeof(ProductionQueue), Id = "lab.price-trace")]
public static class PriceTrace
{
    [ThreadStatic] private static bool recording;
    [ThreadStatic] private static int original, afterEarly, afterDiscount;
    [ThreadStatic] private static string previous;

    [Inject(nameof(ProductionQueue.ResolveOrder), At.Head)]
    public static void Begin(Actor actor, Order order, CallbackRef callback) =>
        recording = order.OrderString == "StartProduction" && order.TargetString == "powr";

    [Inject(nameof(ProductionQueue.ResolveOrder), At.Return)]
    public static void End(CallbackRef callback) => recording = false;

    [Inject(nameof(ProductionQueue.GetProductionCost), At.Return, Order = -200)]
    public static void Before(CallbackRef<int> callback)
    {
        if (recording) original = callback.ReturnValue;
    }

    [Inject(nameof(ProductionQueue.GetProductionCost), At.Return, Order = -50)]
    public static void Early(CallbackRef<int> callback)
    {
        if (recording) afterEarly = callback.ReturnValue;
    }

    [Inject(nameof(ProductionQueue.GetProductionCost), At.Return, Order = 50)]
    public static void Discount(CallbackRef<int> callback)
    {
        if (recording) afterDiscount = callback.ReturnValue;
    }

    [Inject(nameof(ProductionQueue.GetProductionCost), At.Return, Order = 200)]
    public static void Final(ActorInfo unit, CallbackRef<int> callback)
    {
        if (!recording || unit.Name != "powr") return;
        int final = callback.ReturnValue;
        Console.WriteLine("ASTRA_PRICE " + JsonSerializer.Serialize(new { original, afterEarly, afterDiscount, final }));
        var values = new List<int> { original };
        foreach (var value in new[] { afterEarly, afterDiscount, final })
            if (value != values[^1]) values.Add(value);
        string trace = string.Join(" -> ", values);
        if (trace != previous) Console.WriteLine("Price trace  " + trace);
        previous = trace;
    }
}
