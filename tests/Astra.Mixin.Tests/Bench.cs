using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class Bench
{
    private const int Calls = 1_000_000;
    private const int Rounds = 9;

    // A single mod isolates the cost of forwarding through N wrappers from loading N DLLs.
    private static string Forwarders(Fixture fixture, int depth) =>
        fixture.Plugin(string.Join('\n', Enumerable.Range(0, depth).Select(i => $$"""
            [WrapMethod("Compute", Order = {{i}})]
            public static int Pass{{i}}(int n, Func<int, int> next) => next(n);
            """)));

    public static int Run(Fixture fixture, bool json = false)
    {
        const string empty = """[Inject("Compute", At.Return)] public static void Empty(CallbackInfo<int> ci) { }""";
        // Contrast an optimizable empty callback with a real boundary the JIT cannot inline.
        const string boundary = "[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)] " + empty;
        string direct = fixture.Plugin("""
            [ModifyReturnValue("Compute")]
            public static int Double(int n) => n * 2;
            """);
        string callback = fixture.Plugin(Sources.Double);
        string stack = fixture.Plugin(Sources.Double.Replace("CallbackInfo", "CallbackRef"));
        var cases = new (string Name, string? Path, int Hooks, int Factor)[]
        {
            ("Original", null, 0, 1),
            ("CallbackInfo<int> empty", fixture.Plugin(empty), 1, 1),
            ("CallbackRef<int> empty", fixture.Plugin(empty.Replace("CallbackInfo", "CallbackRef")), 1, 1),
            ("CallbackInfo no-inline", fixture.Plugin(boundary), 1, 1),
            ("CallbackRef no-inline", fixture.Plugin(boundary.Replace("CallbackInfo", "CallbackRef")), 1, 1),
            ("CallbackInfo<int>", callback, 1, 2),
            ("CallbackRef<int>", stack, 1, 2),
            ("ModifyReturnValue", direct, 1, 2),
            ("WrapMethod x1", Forwarders(fixture, 1), 1, 1),
            ("WrapMethod x10", Forwarders(fixture, 10), 10, 1),
            ("WrapMethod x100", Forwarders(fixture, 100), 100, 1)
        };
        var load = MeasureLoad(fixture, Rounds);
        if (!json)
        {
            Console.WriteLine($"Runtime {Environment.Version}, {Rounds} rounds x {Calls:N0}, medians");
            Console.WriteLine($"Load {load.hostBytes} B host: {load.allocatedBytes} B allocated on current thread");
        }
        var scenarios = new List<object>();
        foreach (var (name, path, hooks, factor) in cases)
        {
            string[] mods = path == null ? [] : [path];
            long expected = (long)Calls * (Calls + 1) / 2 * factor;
            var startup = new double[Rounds];
            for (int round = -2; round < Rounds; round++)
            {
                long tick = Stopwatch.GetTimestamp();
                var plan = MixinWeaver.Weave(fixture.Host, mods);
                using var session = new MixinRuntime(plan);
                int value = Bind(session)(3);
                double ms = Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
                if (plan.Hooks.Count != hooks || value != 4 * factor)
                    throw new Exception($"Wrong {name} binding or first call");
                if (round >= 0) startup[round] = ms;
            }
            Array.Sort(startup);
            // Warm one session separately so no startup allocations enter the per-call samples.
            var woven = MixinWeaver.Weave(fixture.Host, mods);
            using var context = new MixinRuntime(woven);
            var compute = Bind(context);
            for (int i = 0; i < 4; i++) Loop(compute, Calls);
            var times = new double[Rounds];
            var allocations = new long[Rounds];
            for (int i = 0; i < Rounds; i++)
            {
                long start = GC.GetAllocatedBytesForCurrentThread();
                long tick = Stopwatch.GetTimestamp();
                long checksum = Loop(compute, Calls);
                times[i] = Stopwatch.GetElapsedTime(tick).TotalNanoseconds / Calls;
                allocations[i] = GC.GetAllocatedBytesForCurrentThread() - start;
                if (checksum != expected) throw new InvalidOperationException($"Wrong {name} result");
            }
            Array.Sort(times);
            Array.Sort(allocations);
            double ns = times[Rounds / 2], bytes = (double)allocations[Rounds / 2] / Calls;
            double startupMs = startup[Rounds / 2];
            scenarios.Add(new { name, hooks, startupMs, ns, bytes, checksum = expected });
            if (!json)
                Console.WriteLine($"{name,-24} {ns,8:F2} ns {bytes,7:F2} B/call | weave to first result {startupMs:F3} ms");
        }
        if (json)
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                version = typeof(MixinWeaver).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion,
                runtime = Environment.Version.ToString(), rid = RuntimeInformation.RuntimeIdentifier,
                processors = Environment.ProcessorCount, rounds = Rounds, calls = Calls,
                load.hostBytes, load.allocatedBytes, scenarios
            }, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    private static Func<int, int> Bind(MixinRuntime context) =>
        context.Host.GetType("Model")!.GetMethod("Compute")!.CreateDelegate<Func<int, int>>();

    private static (int hostBytes, long allocatedBytes) MeasureLoad(Fixture fixture, int rounds)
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
        return (plan.Host.Bytes.Length, bytes[rounds / 2]);
    }

    private static long Loop(Func<int, int> compute, int count)
    {
        long result = 0;
        for (int i = 0; i < count; i++) result += compute(i);
        return result;
    }
}
