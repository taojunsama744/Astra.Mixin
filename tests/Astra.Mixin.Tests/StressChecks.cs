using System.Text.Json;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class StressChecks
{
    public static void Register(Fixture f, Action<string, Action> test)
    {
        var world = new Lazy<StressWorld>(() => new StressWorld(f));
        var plan = new Lazy<WeaveResult>(() => world.Value.Plan());
        var schedule = StressWorld.Schedule(StressWorld.Size);
        test("100 mod assemblies produce 500 ordered hooks on one method", () =>
        {
            StressWorld.CheckPlan(plan.Value, StressWorld.Size);
            using var session = new StressWorld.Session(plan.Value);
            session.Check(42, schedule);
            if (session.Hot(7) != 5058) throw new Exception("Direct chain failed");
        });
        test("Reversing 100 inputs preserves emitted bytes and order", () =>
        {
            var batch = world.Value;
            var other = MixinWeaver.Weave(batch.Host, batch.Mods.Reverse().ToArray());
            StressWorld.CheckPlan(other, StressWorld.Size);
            if (other.Host.Sha256 != plan.Value.Host.Sha256) throw new Exception("Output changed");
        });
        test("First, middle and last Head and Return cancellation stop exactly once", () =>
        {
            using var session = new StressWorld.Session(plan.Value);
            foreach (var pos in new[] { 0, 49, 99, schedule.Length - 100, schedule.Length - 50, schedule.Length - 1 })
                session.Check(-11, schedule, stop: schedule[pos]);
        });
        test("Faults during the 500-hook chain respect finally and leave the next call clean", () =>
        {
            using var session = new StressWorld.Session(plan.Value);
            foreach (int phase in Enumerable.Range(1, 5))
            {
                session.Check(9, schedule, fault: phase * 1000 + 17);
                session.Check(10, schedule);
            }
        });
        test("Conflicting redirects in a large batch give a stable diagnostic and permit retry", () =>
        {
            var batch = world.Value;
            string Redirect(string id) => f.Component("stress/conflicts", "Conflict" + id, $$"""
                using Astra.Mixin;
                [Mixin(typeof(Model), Id="conflict.{{id}}")] public static class Conflict {
                    [Redirect("Compute", typeof(Rate), "Apply")]
                    public static int Replace(Rate receiver, int x, int factor) => x + factor;
                }
                """, batch.Host);
            string[] paths = [Redirect("A"), .. batch.Mods, Redirect("B")];
            string Diagnostic(string[] inputs)
            {
                try { MixinWeaver.Weave(batch.Host, inputs); }
                catch (MixinException e) when (e.Code == "AM134") { return e.Message; }
                throw new Exception("Conflicting batch accepted");
            }
            var error = Diagnostic(paths);
            if (!error.Contains("conflict.A/Replace") || !error.Contains("conflict.B/Replace") ||
                !error.Contains("IL_") || Diagnostic(paths.Reverse().ToArray()) != error)
                throw new Exception($"Unstable or incomplete conflict diagnostic: {error}");
            if (batch.Plan().Host.Sha256 != plan.Value.Host.Sha256)
                throw new Exception("Retry after a rejected batch changed the result");
        });
    }

    public static int Run(Fixture f, string? verifier = null, bool stackCallbacks = false)
    {
        var world = new StressWorld(f, wrap: true, stackCallbacks: stackCallbacks);
        var schedule = StressWorld.Schedule(StressWorld.Size, wrap: true);
        var plan = world.Plan();
        StressWorld.CheckPlan(plan, StressWorld.Size, wrap: true);
        var baseline = PlanSnapshot.Parse(plan.Snapshot().ToJson());
        var review = MixinWeaver.Audit(new(world.Host, world.Mods.Reverse().ToArray(), []), baseline);
        if (!review.ComparedToBaseline || review.Status != AuditStatus.Ready || review.Findings.Length != 0 ||
            review.HookCount != 700 || review.Sites.Sum(s => s.Chain.Length) != 700 ||
            review.Sites.Single(s => s.Chain.Any(p => p.Point == HookKind.WrapOperation)).Chain.Length != 400)
            throw new Exception("Large reversed baseline or shared call chain drifted");
        Console.WriteLine("PASS 700-handler baseline comparison, 400 handlers sharing one call, no false conflict");
        Console.WriteLine("PASS 100 nested wrappers in a 600-hook method, 700 hooks across the host");
        string hash = plan.Host.Sha256, report = JsonSerializer.Serialize(plan.Hooks);
        Parallel.For(0, 12, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var paths = world.Mods.ToArray();
            new Random(781 + i).Shuffle(paths);
            var next = MixinWeaver.Weave(world.Host, paths);
            if (next.Host.Sha256 != hash || JsonSerializer.Serialize(next.Hooks) != report)
                throw new Exception($"Concurrent plan changed for seed {781 + i}");
        });
        Console.WriteLine($"PASS 12 shuffled plans, identical hook reports and SHA-256 {hash}");

        using (var session = new StressWorld.Session(plan))
        {
            int cancelled = 0, faults = 0;
            foreach (int code in schedule.Where(c => c >= 1000))
            {
                if (code / 1000 is 1 or 5)
                {
                    session.Check(19, schedule, stop: code);
                    cancelled++;
                }
                session.Check(-7, schedule, fault: code);
                session.Check(code, schedule);
                faults++;
            }
            if (cancelled != 200 || faults != 700) throw new Exception("Stress coverage changed");
            Console.WriteLine($"PASS {cancelled} cancellations and {faults} exceptions with recovery");
        }

        // Start with a fresh host so the workers also share the initial module loads.
        using (var session = new StressWorld.Session(plan))
        using (var start = new Barrier(4))
        {
            var workers = Enumerable.Range(0, 4).Select(worker => Task.Factory.StartNew(() =>
            {
                if (!start.SignalAndWait(TimeSpan.FromSeconds(30))) throw new TimeoutException("Workers failed to start");
                for (int i = 0; i < 2500; i++) session.Check(worker * 2500 + i, schedule);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            Task.WaitAll(workers);
        }
        Console.WriteLine("PASS 10000 shared-context calls on four workers with complete traces and results");

        var contexts = Enumerable.Range(0, 12).Select(_ => StressWorld.RunAndRelease(plan, schedule)).ToArray();
        for (int i = 0; i < 10 && contexts.Any(c => c.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        if (contexts.Any(c => c.IsAlive)) throw new Exception("Disposed load context is still reachable");
        Console.WriteLine("PASS 12 collectible contexts released after execution");
        return verifier == null ? 0 : IlChecks.VerifyImages(verifier, true, plan);
    }
}
