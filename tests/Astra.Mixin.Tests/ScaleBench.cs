using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.ScaleWorld;

namespace Astra.Mixin.Tests;

// One profile per fresh process. Host/plugin compilation is outside all measured intervals.
internal static class ScaleBench
{
    private const int Samples = 7;
    private const int Calls = 4096;

    private sealed class Series
    {
        private readonly List<long> _bytes = [];
        private readonly List<double> _nanoseconds = [];

        public T Take<T>(Func<T> action)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            T value = action();
            double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            _nanoseconds.Add(ns);
            _bytes.Add(bytes);
            return value;
        }

        public object Median(int units = 1) => new
        {
            ns = Math.Round(_nanoseconds.Order().ElementAt(_nanoseconds.Count / 2) / units, 2),
            bytes = (double)_bytes.Order().ElementAt(_bytes.Count / 2) / units
        };
    }

    private static long Loop(Func<int, int> quote)
    {
        long sum = 0;
        for (int i = 0; i < Calls; i++) sum += quote(i);
        return sum;
    }

    private static string Digest(object value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    public static int Run(Fixture fixture, string profile)
    {
        var world = profile switch
        {
            "small" => new ScaleWorld(fixture, 1, small: true),
            "sparse" => new ScaleWorld(fixture, 1),
            "batch" or "steady" => new ScaleWorld(fixture, MaxMods),
            _ => throw new ArgumentException("Expected small, sparse, batch or steady.")
        };
        int count = world.Mods.Length;
        var cold = new Series();
        var weave = new Series();
        var bind = new Series();
        var first = new Series();
        var hot = new Series();
        Collect();
        var initial = cold.Take(world.Plan);
        world.CheckPlan(initial);
        world.CheckExecution(initial);
        var snapshot = initial.Snapshot();
        string hash = Digest(snapshot);
        string report = Digest(new { snapshot.MixinTargets, snapshot.Hooks, snapshot.Targets, snapshot.Selections });
        long expected = Enumerable.Range(0, Calls).Sum(i => (long)Expected(count, i));
        long checksum = 0;
        for (int i = -2; i < Samples; i++)
        {
            Collect();
            WeaveResult plan = i < 0 ? world.Plan() : weave.Take(world.Plan);
            Check(hash == Digest(plan.Snapshot()), "Input, output or plan changed between samples");
            using var runtime = i < 0 ? new MixinRuntime(plan) : bind.Take(() => new MixinRuntime(plan));
            var quote = Quote(runtime);
            int result = i < 0 ? quote(7) : first.Take(() => quote(7));
            Check(result == Expected(count, 7), "First call mismatch");
            Check(Loop(quote) == expected, "Warmup checksum mismatch");
            checksum = i < 0 ? Loop(quote) : hot.Take(() => Loop(quote));
            Check(checksum == expected, "Steady call checksum mismatch");
        }
        // A single long-lived context gives tiered JIT time to promote the very large
        // callback chain. Separate it from the repeated setup/first-call experiment.
        object? sustained = null;
        if (profile == "steady")
        {
            const int warmups = 32;
            Collect();
            using var runtime = new MixinRuntime(initial);
            var quote = Quote(runtime);
            var series = new Series();
            for (int i = -warmups; i < Samples; i++)
            {
                long total = i < 0 ? Loop(quote) : series.Take(() => Loop(quote));
                Check(total == expected, "Long-lived context checksum mismatch");
            }
            sustained = new { warmupCalls = warmups * Calls, hot = series.Median(Calls) };
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            version = typeof(MixinWeaver).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion,
            runtime = Environment.Version.ToString(),
            rid = RuntimeInformation.RuntimeIdentifier,
            processors = Environment.ProcessorCount,
            profile,
            generatedMethods = world.GeneratedMethods,
            mods = count,
            hooks = initial.Hooks.Count,
            closedBindings = initial.Hooks.Select(h => h.GenericBinding?.Helper).OfType<string>().Distinct().Count(),
            checksum, original = initial.OriginalSha256, report, plan = hash, output = initial.Host.Sha256,
            samples = Samples, calls = Calls,
            cold = cold.Median(), weave = weave.Median(), bind = bind.Median(),
            first = first.Median(), hot = hot.Median(Calls), sustained
        }, new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        }));
        return 0;
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
