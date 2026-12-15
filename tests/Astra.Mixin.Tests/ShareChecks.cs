using System.Runtime.CompilerServices;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class ShareChecks
{
    private const string Rules = """
        [Inject("Nested", At.Head)]
        public static void Enter(int n, [Share("input")] ref int input, [Share("name")] ref string name, CallbackRef<int> cb)
        {
            if (input != 0 || name != null) throw new Exception("Leaked invocation");
            input = n;
            name = "ok";
        }
        [Inject("Nested", At.Return)]
        public static void Exit(int n, [Share("name")] ref string name, [Share("input")] ref int input, CallbackInfo<int> cb)
        {
            if (input != n || name != "ok") throw new Exception("Overwritten by nested call");
            cb.ReturnValue += input;
        }
        [Inject("Cost", At.Invoke, Owner = typeof(Model), Member = "Scale")]
        public static void Observe(int n, [Share("input")] ref int input) => input = n + 4;
        [ModifyReturnValue("Cost")]
        public static int Price(int price, int n, [Share("input")] ref int input) => price + input + n;
        [Inject("Pair", At.Invoke, Owner = typeof(Model), Member = "Scale", Require=2)]
        public static void Count([Share("counter")] ref int counter) => Model.Count += ++counter;
        """;
    private const string Owner = """
        [Inject("Compute", At.Head)]
        public static void Begin([Share("state")] ref int saved, CallbackInfo<int> cb) => saved = 10;
        """;
    private const string User = """
        [ModifyReturnValue("Compute")]
        public static int End(int current, [Share("state")] ref int saved) => current + saved;
        """;

    public static WeaveResult ForVerification(Fixture f) => MixinWeaver.Weave(f.Host, f.Plugin(Rules + Owner + User));

    // Keep delegate creation and assertion formatting out of the measured loop. Warm up
    // this exact loop, including the counter reads, before checking every subsequent batch.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (int Sum, long Bytes) Measure(Func<int, int> call)
    {
        long start = GC.GetAllocatedBytesForCurrentThread();
        int sum = 0;
        for (int i = 0; i < 10000; i++) sum += call(i);
        return (sum, GC.GetAllocatedBytesForCurrentThread() - start);
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        static void Assert(bool ok, string reason = "Incorrect shared value")
        {
            if (!ok) throw new Exception(reason);
        }
        static void Reject(string code, Action action)
        {
            try { action(); }
            catch (MixinException ex) when (ex.Code == code) { return; }
            throw new Exception("Expected " + code);
        }
        var plugin = f.Plugin(Rules);
        test("Share makes typed zero-initialized slots per invocation and type", () =>
        {
            f.Analyzer(null, Rules);
            using var r = MixinRuntime.Load(f.Host, plugin);
            Assert(Equals(Call(r, "Nested", 4), 14) && Equals(Call(r, "Nested", 2), 5));
            Assert(Equals(Call(r, "Cost", 2), 19));
            Assert(Equals(Call(r, "Pair", 3), 42) && Equals(Call(r, "GetCount"), 3));
            Call(r, "Pair", 2);
            Assert(Equals(Call(r, "GetCount"), 6), "site-only slots persisted");
        });
        test("Share slots are isolated under concurrent recursion", () =>
        {
            using var r = MixinRuntime.Load(f.Host, plugin);
            var call = r.Host.GetType("Model")!.GetMethod("Nested")!.CreateDelegate<Func<int, int>>();
            Parallel.For(0, 256, i =>
            {
                int n = i % 8;
                Assert(call(n) == n + n * (n + 1) / 2);
            });
        });
        test("Share preserves state across callbacks without allocating per call", () =>
        {
            using var runtime = MixinRuntime.Load(f.Host, f.Plugin(Owner.Replace("CallbackInfo", "CallbackRef") + User));
            var call = runtime.Host.GetType("Model")!.GetMethod("Compute")!.CreateDelegate<Func<int, int>>();
            Assert(Measure(call).Sum == 50105000, "Incorrect warm-up result");
            for (int batch = 1; batch <= 3; batch++)
            {
                var (sum, allocated) = Measure(call);
                Assert(sum == 50105000 && allocated == 0, $"batch={batch}, sum={sum}, allocated={allocated}");
            }
        });
        test("An exception or cancellation leaves the next invocation clean", () =>
        {
            var mod = f.Plugin("""
                [Inject("Compute", At.Head, Cancellable=true)]
                public static void Enter(int n, [Share("state")] ref int saved, CallbackInfo<int> cb) {
                    if (saved != 0) throw new Exception("stale");
                    saved = 42;
                    if (n < 0) throw new ArgumentException();
                    if (n == 0) cb.CancelWith(123);
                }
                """ + User);
            using var runtime = MixinRuntime.Load(f.Host, mod);
            try { Call(runtime, "Compute", -1); throw new Exception("missing exception"); }
            catch (ArgumentException) { }
            Assert(Equals(Call(runtime, "Compute", 0), 123) && Equals(Call(runtime, "Compute", 5), 48));
        });
        static string Explicit(string rule) => rule.Replace("[Share(\"state\")]", "[Share(\"state\", Namespace=\"rate\")]");
        test("Separate mods share only through the same explicit namespace", () =>
        {
            int Compute(string a, string b)
            {
                using var r = MixinRuntime.Load(f.Host, f.Plugin(a, ", Id=\"rate\""), f.Plugin(b, ", Id=\"fee\""));
                return (int)Call(r, "Compute", 6)!;
            }
            Assert(Compute(Owner, User) == 7 && Compute(Owner, Explicit(User)) == 7);
            Assert(Compute(Explicit(Owner), Explicit(User)) == 17);
        });
        test("Incompatible shared types report the actual participants and block before emission", () =>
        {
            var mods = new[] { f.Plugin(Explicit(Owner), ", Id=\"alpha\""),
                f.Plugin(Explicit(User).Replace("ref int saved", "ref long saved").Replace("+ saved", "+ (int)saved"), ", Id=\"beta\"") };
            var report = MixinWeaver.Audit(new(f.Host, mods, []));
            var failure = report.Findings.Single();
            Assert(report.Status == AuditStatus.Blocked && failure.Code == "AM218" && failure.Participants.Length == 2 &&
                failure.Message.Contains("System.Int64") && failure.Message.Contains("System.Int32"), report.ToJson());
            Reject("AM218", () => MixinWeaver.Weave(f.Host, mods));
        });
        test("Share metadata survives snapshot, audit and rejected edits", () =>
        {
            var plan = MixinWeaver.Weave(f.Host, plugin).Snapshot();
            var loaded = PlanSnapshot.Parse(plan.ToJson());
            Assert(loaded.CompareTo(plan).Status == AuditStatus.Ready);
            Assert(loaded.Hooks.All(h => h.Shares is { Length: > 0 }));
            Assert(MixinWeaver.Audit(new(f.Host, [plugin], [])).Sites.All(s => s.Chain.All(c => c.Shares != null)));
            Reject("AM160", () => PlanSnapshot.Parse((loaded with { SchemaVersion = 17 }).ToJson()));
            var hook = loaded.Hooks.First(h => h.Shares!.Length == 2);
            hook.Shares![1] = hook.Shares[0];
            Reject("AM160", () => PlanSnapshot.Parse(loaded.ToJson()));
        });
        test("Legacy 17 plans remain readable for unchanged rules", () =>
        {
            var current = MixinWeaver.Weave(f.Host, f.Plugin(Sources.Double)).Snapshot();
            var old = PlanSnapshot.Parse((current with { SchemaVersion = 17 }).ToJson());
            Assert(current.CompareTo(old).Status == AuditStatus.Ready);
        });
        foreach (var (label, text) in new[]
        {
            ("missing ref", Owner.Replace("ref int saved", "int saved")),
            ("invalid name", Owner.Replace("state", " ")),
            ("blank namespace", Explicit(Owner).Replace("rate", "")),
            ("duplicate slot", Owner.Replace("ref int saved", "ref int saved, [Share(\"state\")] ref int other")),
            ("misplaced slot", Owner.Replace("saved,", "saved, int n,")),
            ("out parameter", Owner.Replace("ref int", "out int")),
            ("wrong hook", """[ModifyArg("Cost",typeof(Model),"Scale",0)] public static int Change([Share("s")] ref int s) => s;""")
        })
            test("Share rejects " + label, () =>
            {
                f.Analyzer("ASA043", text);
                Reject("AM217", () => MixinWeaver.Weave(f.Host, f.Plugin(text)));
            });
    }
}
