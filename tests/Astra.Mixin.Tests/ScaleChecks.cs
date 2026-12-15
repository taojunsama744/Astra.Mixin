using System.Security.Cryptography;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.ScaleWorld;

namespace Astra.Mixin.Tests;

internal static class ScaleChecks
{
    public static int Run(Fixture f, string? verifier = null)
    {
        var world = new ScaleWorld(f, MaxMods);
        var plan = world.Plan();
        world.CheckPlan(plan);
        world.CheckExecution(plan);
        Console.WriteLine($"PASS {world.GeneratedMethods} generated methods, {MaxMods} plugins, {plan.Hooks.Count} hooks, " +
            "32 closed bindings, 256 cancellation positions");
        string json = plan.Snapshot().ToJson();
        var baseline = PlanSnapshot.Parse(json);
        var reversed = world.Mods.Reverse().ToArray();
        Check(MixinWeaver.Weave(world.Host, reversed).Snapshot().ToJson() == json, "Reversing input changed plan or IL");
        var report = MixinWeaver.Audit(new(world.Host, reversed, []), baseline);
        Check(report.ComparedToBaseline && report.Status == AuditStatus.Ready && report.Findings.Length == 0 &&
            report.HookCount == plan.Hooks.Count, "Unexpected baseline drift");
        foreach (var image in plan.Mods.Prepend(plan.Host))
            Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(image.FilePath))) ==
                (image == plan.Host ? plan.OriginalSha256 : image.Sha256), $"Modified input {image.Name}");
        Console.WriteLine("PASS unchanged inputs, byte-identical reversed plan, baseline review and overload isolation");
        return verifier == null ? 0 : IlChecks.VerifyImages(verifier, true, plan);
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var batch = new Lazy<ScaleWorld>(() => new ScaleWorld(f, 16));
        var plan = new Lazy<WeaveResult>(() => batch.Value.Plan());
        test("Large host resolves methods on separate classes with identical method names", () =>
            batch.Value.CheckPlan(plan.Value));
        test("Large host preserves typed overloads, mixed cancellations and unselected generic branches", () =>
            batch.Value.CheckExecution(plan.Value));
        test("Large plan remains identical after reversing mixed plugin inputs", () =>
        {
            string expected = plan.Value.Snapshot().ToJson();
            var other = MixinWeaver.Weave(batch.Value.Host, batch.Value.Mods.Reverse().ToArray());
            Check(other.Snapshot().ToJson() == expected, "Changed plan or image");
            Check(other.Snapshot().CompareTo(PlanSnapshot.Parse(expected)).Status == AuditStatus.Ready, "Changed baseline");
        });
        test("Large plans still reject a tampered method selection", () =>
        {
            var baseline = PlanSnapshot.Parse(plan.Value.Snapshot().ToJson());
            baseline.Selections[0] = baseline.Selections[0] with { Target = "Invalid" };
            try { PlanSnapshot.Parse(baseline.ToJson()); }
            catch (MixinException e) when (e.Code == "AM160") { return; }
            throw new Exception("Tampered plan accepted");
        });

        // Same assembly and type names, different overload lists. Warm up lookups before
        // each potentially ambiguous selector, even on the failing path.
        string source = HostSource(160);
        string Host(string directory, string code) => f.Component(directory, "Line", code);
        string normal = Host("normal", source);
        string changed = Host("changed", source.Replace("Quote(string x)", "Label(string x)"));
        string reversed = Host("reversed", source.Replace("public static int Quote(int x) => x + 1;", "")
            .Replace("Quote(string x) => x;", "Quote(string x) => x; public static int Quote(int x) => x + 1;"));
        string head = string.Join("\n", Enumerable.Range(0, 12).Select(i =>
            $"[ModifyReturnValue(\"Item{i}\")] public static int H{i}(int x) => x + 10;"));
        string Rules(string name, string body) => f.Component("lookups", name, $$"""
            using Astra.Mixin;
            [Mixin(typeof(Catalog), Id="lookup")]
            public static class Rules {
                {{head}}
                {{body}}
            }
            """, normal);
        string ambiguous = Rules("Ambiguous", """
            [ModifyReturnValue("Quote")] public static int Apply(int x) => x * 2;
            """);
        string explicitMod = Rules("Explicit", """
            [ModifyReturnValue("Quote", ParameterTypes = new[]{typeof(int)})] public static int Apply(int x) => x * 2;
            """);

        static void Expect(string path, string mod, params string[] fragments)
        {
            try { MixinWeaver.Weave(path, mod); }
            catch (MixinException e) when (e.Code == "AM120")
            {
                int start = 0;
                foreach (var fragment in fragments)
                {
                    int offset = e.Message.IndexOf(fragment, start, StringComparison.Ordinal);
                    Check(offset >= 0, e.Message);
                    start = offset + fragment.Length;
                }
                return;
            }
            throw new Exception("Expected AM120");
        }
        test("Ambiguity keeps both signatures in declaration order on a wide type", () =>
            Expect(normal, ambiguous, "lookup", "Apply", "matched 2", "Quote(System.Int32)", "Quote(System.String)"));
        test("Reordered metadata changes candidate order without changing an explicit selection", () =>
        {
            Expect(reversed, ambiguous, "Quote(System.String)", "Quote(System.Int32)");
            using var runtime = MixinRuntime.Load(reversed, explicitMod);
            Check(Quote(runtime)(5) == 12, "Wrong overload");
        });
        test("A failed lookup cannot poison a host revision or a later retry", () =>
        {
            Expect(normal, ambiguous, "matched 2");
            using var runtime = MixinRuntime.Load(changed, ambiguous);
            Check(Quote(runtime)(5) == 12, "Stale overload");
            Expect(normal, ambiguous, "matched 2");
        });
        test("Concurrent plans isolate same-named host revisions and diagnostic details", () =>
        {
            Parallel.For(0, 12, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
            {
                if (i % 2 == 0) Expect(normal, ambiguous, "matched 2");
                else Check(MixinWeaver.Weave(changed, ambiguous).Hooks.Count == 13, "Lost handler");
            });
        });
        test("Case-sensitive names remain distinct after repeated lookups", () =>
        {
            var mod = Rules("Lower", """[ModifyReturnValue("quote")] public static int Other(int n) => n * 3;""");
            using var runtime = MixinRuntime.Load(normal, mod);
            var other = runtime.Host.GetType("Catalog")!.GetMethod("quote")!.CreateDelegate<Func<int,int>>();
            Check(Quote(runtime)(4) == 5 && other(4) == 9, "Case-only overload selected");
        });
        test("An optional miss leaves a visible selection and permits valid handlers", () =>
        {
            string mod = Rules("Optional", """
                [ModifyReturnValue("Absent", Require=0)] public static int Maybe(int x) => x;
                """);
            var result = MixinWeaver.Weave(normal, mod);
            Check(result.Hooks.Count == 12 && result.Selections.Single(s => s.Method == "Absent") is
                { Require: 0, Selected: 0, Target: null }, "Optional miss lost");
        });
        test("Required misses keep the original handler and target in audit findings", () =>
        {
            string mod = Rules("Missing", """[ModifyReturnValue("Absent")] public static int Need(int x) => x;""");
            Expect(normal, mod, "lookup", "Need", "Absent", "matched 0");
            var audit = MixinWeaver.Audit(new(normal, [mod], []));
            Check(audit.Status == AuditStatus.Blocked && audit.Findings.Single() is
                { Code: "AM120", Id: "lookup", Target: "Catalog", Handler: { } h } && h.Contains("Need"), "Lost audit context");
        });
        test("Synthetic static constructors remain separate from ordinary lookup", () =>
        {
            string mod = Rules("StaticInit", """
                [Inject(".cctor", At.Return)] public static void Init(CallbackInfo info) { }
                """);
            var result = MixinWeaver.Weave(normal, mod);
            Check(result.Constructors.Single().Synthesized && result.Hooks.Count == 13, "Missing synthetic constructor");
        });
    }
}
