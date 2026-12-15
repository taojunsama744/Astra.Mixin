using System.Diagnostics;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class Bench
{
    public static int Run(Fixture fixture)
    {
        string direct = fixture.Plugin("""
            [ModifyReturnValue("Compute")]
            public static int Double(int n) => n * 2;
            """);
        string callback = fixture.Plugin(Sources.Double);
        string stack = fixture.Plugin(Sources.Double.Replace("CallbackInfo", "CallbackRef"));
        const int count = 1_000_000;
        const int rounds = 9;

        Console.WriteLine($"Runtime {Environment.Version}, {rounds} rounds x {count:N0}, median per call");
        MeasureLoad(fixture, rounds);
        foreach (var (name, mods) in new[] {
            ("Original", Array.Empty<string>()),
            ("CallbackInfo<int>", new[] { callback }),
            ("CallbackRef<int>", new[] { stack }),
            ("ModifyReturnValue", new[] { direct })
        })
        {
            var watch = Stopwatch.StartNew();
            var woven = MixinWeaver.Weave(fixture.Host, mods);
            double weaveMs = watch.Elapsed.TotalMilliseconds;
            using var context = new MixinRuntime(woven);
            var compute = context.Host.GetType("Model")!.GetMethod("Compute")!.CreateDelegate<Func<int, int>>();
            long expected = (long)count * (count + 1) / 2 * (mods.Length == 0 ? 1 : 2);
            for (int i = 0; i < 4; i++) Loop(compute, count);
            var times = new double[rounds];
            var allocations = new long[rounds];
            for (int i = 0; i < rounds; i++)
            {
                long start = GC.GetAllocatedBytesForCurrentThread();
                long tick = Stopwatch.GetTimestamp();
                long checksum = Loop(compute, count);
                times[i] = Stopwatch.GetElapsedTime(tick).TotalNanoseconds / count;
                allocations[i] = GC.GetAllocatedBytesForCurrentThread() - start;
                if (checksum != expected) throw new InvalidOperationException($"Wrong {name} result");
            }
            Array.Sort(times);
            Array.Sort(allocations);
            Console.WriteLine($"{name,-22} {times[rounds / 2],8:F2} ns " +
                $"{(double)allocations[rounds / 2] / count,7:F2} B/call | first weave {weaveMs:F2} ms");
        }
        return 0;
    }

    private static void MeasureLoad(Fixture fixture, int rounds)
    {
        // Increase metadata size without adding startup code. Exclude compilation and planning.
        var host = fixture.Revision("public class Model { public const string Text = \"" +
                                    new string('x', 262_144) + "\"; }");
        var plan = MixinWeaver.Weave(host);
        var bytes = new long[rounds];
        for (int i = -2; i < rounds; i++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            using var context = new MixinRuntime(plan);
            if (i >= 0) bytes[i] = GC.GetAllocatedBytesForCurrentThread() - start;
        }
        Array.Sort(bytes);
        Console.WriteLine($"Load {plan.Host.Bytes.Length} B host: {bytes[rounds / 2]} B allocated on current thread");
    }

    private static long Loop(Func<int, int> compute, int count)
    {
        long result = 0;
        for (int i = 0; i < count; i++) result += compute(i);
        return result;
    }
}
