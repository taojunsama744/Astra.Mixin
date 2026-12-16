using System.Diagnostics;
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
        foreach (var count in BatchSizes)
            test($"{count} mod(s) preserve plan, output and execution trace after input reordering", () =>
            {
                var batch = world.Value;
                var reference = count == StressWorld.Size ? plan.Value : batch.Plan(count);
                var snapshot = reference.Snapshot().ToJson();
                var expected = StressWorld.Schedule(count);
                foreach (var paths in Orders(batch, count))
                {
                    var next = MixinWeaver.Weave(batch.Host, paths);
                    StressWorld.CheckPlan(next, count);
                    if (next.Host.Sha256 != reference.Host.Sha256 || next.Snapshot().ToJson() != snapshot)
                        throw new Exception("Reordering inputs changed the plan or emitted bytes");
                    using var session = new StressWorld.Session(next);
                    session.Check(42, expected);
                    if (session.Hot(7) != 8 + count * (count + 1) / 2)
                        throw new Exception("Incorrect direct return chain");
                }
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

    private static readonly int[] BatchSizes = [1, 10, StressWorld.Size];

    private static IEnumerable<string[]> Orders(StressWorld batch, int count)
    {
        var paths = batch.Mods[..count];
        yield return paths;
        yield return paths.Reverse().ToArray();
        var shuffled = paths.ToArray();
        new Random(781).Shuffle(shuffled);
        yield return shuffled;
    }

    // AM187 is a CLI policy. Exercise its actual JSON and exit code without widening the library API.
    public static int CheckReturns(Fixture f, string cli)
    {
        var batch = new StressWorld(f);
        foreach (int count in BatchSizes)
        {
            var exits = batch.Plan(count).Hooks.Where(h => h.Point == HookKind.Return)
                .GroupBy(h => h.Target).ToDictionary(g => g.Key, g => g.Select(h => h.Id).ToArray());
            if (exits.Count != 2 || exits.Values.Any(ids => ids.Length != count))
                throw new Exception("Expected one Compute and one Hot return handler per mod");
            foreach (bool strict in new[] { false, true })
            {
                bool blocked = strict && count > 1;
                string Audit(string[] paths) => RunAudit(cli, batch.Host, paths, strict, blocked ? 2 : 0);
                var reports = Orders(batch, count).Select(Audit).ToArray();
                if (reports.Any(json => json != reports[0]))
                    throw new Exception($"Input order changed the audit for {count} mods, strict={strict}");
                using var report = JsonDocument.Parse(reports[0]);
                var root = report.RootElement;
                var findings = root.GetProperty("Findings");
                if (root.GetProperty("Status").GetString() != (blocked ? "Blocked" : "Ready") ||
                    findings.GetArrayLength() != (count == 1 ? 0 : exits.Count))
                    throw new Exception($"Unexpected audit for {count} mods, strict={strict}");
                if (count == 1) continue;
                foreach (var (target, ids) in exits)
                {
                    var issue = findings.EnumerateArray().Single(v => v.GetProperty("Target").GetString() == target);
                    var site = root.GetProperty("Sites").EnumerateArray().Single(v =>
                        v.GetProperty("Target").GetString() == target &&
                        v.GetProperty("Offset").GetInt32() == issue.GetProperty("Offset").GetInt32());
                    var writers = issue.GetProperty("Participants").EnumerateArray().Select(p => p.GetProperty("Id").GetString());
                    if (site.GetProperty("Conflict").GetBoolean() != blocked || !writers.SequenceEqual(ids) ||
                        issue.GetProperty("Code").GetString() != "AM187" ||
                        issue.GetProperty("Severity").GetString() != (strict ? "Error" : "Info"))
                        throw new Exception($"Wrong AM187 order or severity at {target}");
                }
            }
            Console.WriteLine($"PASS batch of {count}: stable CLI audits and exit codes in normal and strict mode");
        }
        return 0;
    }

    private static string RunAudit(string cli, string host, string[] mods, bool strict, int expectedExit)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            ArgumentList = { cli, "audit", host, "--json" }
        };
        if (strict) start.ArgumentList.Add("--strict-returns");
        foreach (var path in mods)
        {
            start.ArgumentList.Add("--mod");
            start.ArgumentList.Add(path);
        }
        using var process = Process.Start(start)!;
        string json = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != expectedExit)
            throw new Exception($"Audit of {mods.Length} mods, strict={strict}: expected {expectedExit}, got {process.ExitCode}");
        return json;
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
