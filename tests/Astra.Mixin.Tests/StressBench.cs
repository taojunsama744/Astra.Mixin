using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

/// <summary>Warm, synchronous stage measurements. Timings are observations, never CI thresholds.</summary>
internal static class StressBench
{
    private const int Samples = 9;
    private const int Calls = 2048;

    private sealed class Series
    {
        private readonly List<long> _bytes = new(Samples);
        private readonly List<double> _time = new(Samples);

        public T Measure<T>(int round, Func<T> work)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            T result = work();
            double elapsed = Stopwatch.GetElapsedTime(start).TotalNanoseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (round >= 0)
            {
                _time.Add(elapsed);
                _bytes.Add(bytes);
            }
            return result;
        }

        public object Median(int divisor = 1) => new
        {
            ns = Math.Round(_time.Order().ElementAt(Samples / 2) / divisor, 2),
            bytes = (double)_bytes.Order().ElementAt(Samples / 2) / divisor
        };
    }

    public static int Run(Fixture fixture, bool wrap = false, bool stackCallbacks = false)
    {
        var world = new StressWorld(fixture, wrap, stackCallbacks);
        var scenarios = new List<object>();
        foreach (var count in new[] { 0, 1, 10, 50, StressWorld.Size })
        {
            var schedule = StressWorld.Schedule(count, wrap);
            var paths = world.Mods[..count];
            var weave = new Series();
            var bind = new Series();
            var first = new Series();
            var mixed = new Series();
            var direct = new Series();
            string? hash = null, reportHash = null;
            for (int round = -2; round < Samples; round++)
            {
                var plan = weave.Measure(round, () => MixinWeaver.Weave(world.Host, paths));
                StressWorld.CheckPlan(plan, count, wrap);
                hash ??= plan.Host.Sha256;
                string hooks = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan.Hooks)));
                reportHash ??= hooks;
                if (plan.Host.Sha256 != hash || reportHash != hooks)
                    throw new Exception("Output or report changed between benchmark rounds");
                using (var session = bind.Measure(round, () => new StressWorld.Session(plan)))
                {
                    var result = first.Measure(round, () =>
                    {
                        session.Begin(-1, -1);
                        return (session.Compute(3), session.Hot(3));
                    });
                    int hot = 4 + count * (count + 1) / 2;
                    int expected = StressWorld.Expected(3, schedule);
                    if (result != (expected, hot) || !session.Trace().SequenceEqual(schedule))
                        throw new Exception("Cold execution or order mismatch");
                    Loop(session, false);
                    Loop(session, true);
                    if (mixed.Measure(round, () => Loop(session, false)) != (long)expected * Calls ||
                        direct.Measure(round, () => Loop(session, true)) != (long)hot * Calls)
                        throw new Exception("Incorrect benchmark checksum");
                }
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
            scenarios.Add(new
            {
                mods = count,
                weave = weave.Median(),
                bind = bind.Median(),
                first = first.Median(),
                mixed = mixed.Median(Calls),
                direct = direct.Median(Calls),
                sha256 = hash,
                reportSha256 = reportHash
            });
        }
        var version = typeof(MixinWeaver).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            version,
            runtime = Environment.Version.ToString(),
            rid = RuntimeInformation.RuntimeIdentifier,
            processors = Environment.ProcessorCount,
            wrap,
            callback = stackCallbacks ? "CallbackRef" : "CallbackInfo",
            samples = Samples,
            calls = Calls,
            scenarios
        }, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    private static long Loop(StressWorld.Session session, bool direct)
    {
        long sum = 0;
        for (int i = 0; i < Calls; i++)
        {
            if (direct) sum += session.Hot(3);
            else
            {
                session.Begin(-1, -1);
                sum += session.Compute(3);
            }
        }
        return sum;
    }
}
