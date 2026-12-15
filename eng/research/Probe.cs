using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Astra.Mixin;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

// A deliberately narrow recognizer, not a parser. Only complete straight-line int expressions
// are admissible. Reject the whole method on a gap, branch or unfamiliar stack effect.
public sealed class UnitPricePoint() : InjectionPoint("lab.unit")
{
    public override IEnumerable<int> Find(InjectionPointContext context)
    {
        var body = context.Instructions;
        if (context.Target != "System.Int32 Shop::Quote(System.Int32)" || context.Slices.Count != 0 ||
            body.Count == 0 || body[^1].OpCode != "ret") return [];
        var matches = new List<int>();
        var candidates = context.Candidates.Select(c => c.Offset).ToHashSet();
        int depth = 0;
        for (int i = 0; i < body.Count - 1; i++)
        {
            var item = body[i];
            if (item.Offset != i) return []; // The entire accepted vocabulary is one byte wide.
            switch (item.OpCode)
            {
                case "ldarg.0":
                case "ldc.i4.5":
                    depth++;
                    break;
                case "add" or "mul" when depth >= 2:
                    depth--;
                    if (item.OpCode == "mul" && body[i - 2].OpCode == "ldarg.0" &&
                        body[i - 1].Int32Value == 5 && candidates.Contains(body[i - 1].Offset))
                        matches.Add(body[i - 1].Offset);
                    break;
                default:
                    return [];
            }
        }
        return depth == 1 && body[^1].Offset == body.Count - 1 ? matches : [];
    }
}

internal static class Probe
{
    private static Func<int>? retained;

    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Unexpected price, state or session lifetime.");
    }

    private static WeaveResult Plan(string game, string plugin) =>
        MixinWeaver.Weave(new WeaveRequest(game, [plugin], []) { InjectionPoints = [new UnitPricePoint()] });

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Run(WeaveResult image, int expected, bool hold)
    {
        using var runtime = new MixinRuntime(image);
        var host = runtime.Host.GetType("Shop", true)!;
        var tick = host.GetMethod("Tick")!.CreateDelegate<Func<int>>();
        Check(tick() == 11 && tick() == 12);
        Check(host.GetMethod("Quote")!.CreateDelegate<Func<int, int>>()(2) == expected);
        if (hold) retained = tick;
        return new WeakReference(AssemblyLoadContext.GetLoadContext(runtime.Host)!, trackResurrection: true);
    }

    private static bool Released(WeakReference context)
    {
        for (int i = 0; i < 10 && context.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        return !context.IsAlive;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Drop()
    {
        Check(retained!() == 13);
        retained = null;
    }

    public static void Main(string[] args)
    {
        var first = Plan(args[0], args[1]);
        var update = Plan(args[0], args[2]);
        var original = PlanSnapshot.Parse(first.Snapshot().ToJson());
        Check(update.Snapshot().CompareTo(original).Status == AuditStatus.Review);
        Check(first.Snapshot().CompareTo(original).Status == AuditStatus.Ready);
        var pending = Run(first, 25, true);
        Check(!Released(pending));
        Check(Released(Run(update, 19, false)));
        Drop();
        Check(Released(pending));
        for (int i = 0; i < 12; i++)
            Check(Released(i % 2 == 0 ? Run(update, 19, false) : Run(first, 25, false)));
        Console.WriteLine("PASS 14 released contexts, prices 25/19/25, fresh state and retained delegate control");
    }
}
