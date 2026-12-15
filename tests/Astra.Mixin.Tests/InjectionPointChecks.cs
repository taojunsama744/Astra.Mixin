using System.Text.Json.Nodes;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class InjectionPointChecks
{
    private sealed class Rule(Func<InjectionPointContext, IEnumerable<int>> find,
        string id = "test.match", string revision = "1") : InjectionPoint(id, revision)
    {
        public override IEnumerable<int> Find(InjectionPointContext context) => find(context);
    }

    private const string Observer = """
        [Inject("Pair", At.Custom, Point = "test.match", PointArgument = "Scale", Require = 2)]
        public static void See() => Model.Count++;
        """;

    private const string Mix = """
        [Inject("Pair", At.Custom, Point = "test.match", PointArgument = "Scale", Require = 2,
            Ordinal = 1, Shift = Shift.After)]
        public static void Observe(int n) => Model.Count += n;

        [ModifyArg("Pair", typeof(Model), "Scale", 1, Point = "test.match", Require = 2, Ordinal = 1)]
        public static int Triple(int value) => value * 3;

        [Redirect("Pair", typeof(Model), "Scale", Point = "test.match", Require = 2, Ordinal = 1)]
        public static int Replace(int n, int factor) => n + factor;

        [Inject("Pair", At.Invoke, Owner = typeof(Model), Member = "Scale", Require = 2, Ordinal = 1)]
        public static void Before() => Model.Count = 10;
        """;

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new Exception(message);
    }

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MixinException e) when (e.Code == code) { return; }
        throw new Exception($"Expected {code}");
    }

    private static IEnumerable<int> All(InjectionPointContext c) => c.Candidates.Select(i => i.Offset);
    private static IEnumerable<int> Backwards(InjectionPointContext c) => All(c).Reverse();
    private static WeaveRequest Request(string host, string plugin, params InjectionPoint[] rules) =>
        new(host, [plugin], []) { InjectionPoints = rules };

    internal static WeaveResult ForVerification(Fixture f) =>
        MixinWeaver.Weave(Request(f.Host, f.Plugin(Mix), new Rule(Backwards)));

    internal static void Register(Fixture f, Action<string, Action> test)
    {
        var mod = f.Plugin(Observer);
        WeaveRequest With(params InjectionPoint[] rules) => Request(f.Host, mod, rules);
        WeaveResult Apply(string code, Func<InjectionPointContext, IEnumerable<int>> find) =>
            MixinWeaver.Weave(Request(f.Host, f.Plugin(code), new Rule(find)));
        static PlanSnapshot Read(WeaveResult result) => PlanSnapshot.Parse(result.Snapshot().ToJson());
        static int Count(MixinRuntime runtime) => (int)Call(runtime, "GetCount")!;

        test("Point receives original read-only instructions, target, member identity and argument", () =>
        {
            var calls = 0;
            var result = MixinWeaver.Weave(With(new Rule(c =>
            {
                calls++;
                Check(c.TargetAssembly == "TestHost" && c.Target.Contains("Model::Pair") && c.Argument == "Scale", "context");
                Check(c.Instructions is [.., { OpCode: "ret" }] && c.Candidates.Count == 2 &&
                    c.Candidates.All(i => i is { OwnerAssembly: "TestHost", Owner: "Model", Member: "Scale", OpCode: "call" }
                        && i.Signature!.Contains("Scale(System.Int32,System.Int32)")), "member identity");
                foreach (var list in new[] { c.Instructions, c.Candidates })
                {
                    try { ((IList<InjectionInstruction>)list)[0] = list[0]; }
                    catch (NotSupportedException) { continue; }
                    throw new Exception("mutable projection");
                }
                return Backwards(c);
            })));
            Check(calls == 1 && Read(result).Hooks is [
                {
                    Point: HookKind.Custom, Sites: 2,
                    CustomPoint: { Id: "test.match", Argument: "Scale" }
                }], "custom plan");
            using var runtime = new MixinRuntime(result);
            Check((int)Call(runtime, "Pair", 4)! == 56 && Count(runtime) == 2 && calls == 1, "planning only");
        });
        test("Custom offset order normalized before Ordinal, argument edits, redirect and after", () =>
        {
            var result = ForVerification(f);
            var plan = Read(result);
            Check(plan.Hooks.Select(h => h.Point).SequenceEqual([HookKind.Invoke, HookKind.ModifyArg,
                HookKind.Redirect, HookKind.Custom]) && plan.Hooks.Select(h => h.Offsets.Single()).Distinct().Count() == 1,
                "dispatch order");
            using var runtime = new MixinRuntime(result);
            // n = 4 would produce 56 both before and after rewriting the second call.
            Check((int)Call(runtime, "Pair", 3)! == 45 && Count(runtime) == 13, "30 + (3 + 12)");
        });
        test("Point cannot observe the instructions outside its Slice", () =>
        {
            var code = """
                [Slice(FromOwner = typeof(Model), From = "Scale", FromOrdinal = 0, FromShift = Shift.After)]
                [Inject("Pair", At.Invoke, Owner = typeof(Model), Member = "Scale", Point = "test.match")]
                public static void Observe() => Model.Count++;
                """;
            var result = Apply(code, c =>
            {
                Check(c.Instructions.Count(i => i.Member == "Scale") == 1 && c.Instructions[0].Offset > 0, "slice leak");
                return All(c);
            });
            Check(Read(result).Hooks.Single().Slice != null, "slice not recorded");
            var outside = MixinWeaver.Weave(With(new Rule(All))).Hooks[0].Offsets[0];
            Reject("AM253", () => Apply(code, _ => [outside]));
        });
        test("Candidate validation happens after filtering and before ordinal", () =>
        {
            var code = Observer.Replace("Require = 2", "Require = 1, Expect = 2");
            var request = Request(f.Host, f.Plugin(code), new Rule(c => All(c).Take(1)));
            var audit = MixinWeaver.Audit(request);
            Check(audit.Selections is [{ Candidates: 1, Selected: 1, ExpectationMissed: true }] &&
                audit.Findings is [{ Code: "AM197" }], "count order");
            Reject("AM131", () => MixinWeaver.Weave(With(new Rule(c => All(c).Take(1)))));
        });
        test("Point keeps optional misses and injection groups visible", () =>
        {
            var code = """
                [Group("one", Min = 1, Max = 1)]
                [AlsoTarget("Missing")]
                [AlsoTarget("Compute")]
                [Inject("Pair", At.Custom, Point = "test.match", Require = 0, Allow = 2)]
                public static void See() { }
                """;
            int calls = 0;
            var plan = Read(Apply(code, c => { calls++; return All(c); }));
            Check(calls == 2 && plan.Groups is [{ Matched: 1, Total: 3 }] && plan.Selections.Length == 3 &&
                plan.Selections.All(s => s.CustomPoint?.Id == "test.match"), "optional point");
        });
        test("Provider revision alone forces review even with identical host and mod bytes", () =>
        {
            var initial = MixinWeaver.Weave(With(new Rule(All)));
            var baseline = Read(initial);
            var request = With(new Rule(All, revision: "2"));
            var next = MixinWeaver.Weave(request);
            Check(next.Host.Sha256 == initial.Host.Sha256, "different bytes");
            foreach (var report in new[] { MixinWeaver.Audit(request, baseline), Read(next).CompareTo(baseline) })
                Check(report is { Status: AuditStatus.Review, Findings: [{ Code: "AM254" }] }, report.ToJson());
        });
        test("Reverse provider enumeration and concurrent requests have stable, independent plans", () =>
        {
            var forward = Read(MixinWeaver.Weave(With(new Rule(All))));
            var json = forward.ToJson();
            Parallel.For(0, 10, i =>
            {
                if (i % 2 == 0) Check(Read(MixinWeaver.Weave(With(new Rule(Backwards)))).ToJson() == json, "permutation");
                else Reject("AM131", () => MixinWeaver.Weave(With(new Rule(_ => []))));
            });
            Reject("AM251", () => MixinWeaver.Weave(With()));
        });

        test("Custom observers mix calls, field writes, field reads and object creation", () =>
        {
            var host = f.Component("point/mixed", "PointHost", """
                public sealed class Product { public int Units; }
                public static class Model {
                    public static int Count;
                    public static int GetCount() => Count;
                    public static int Twice(int n) => n * 2;
                    public static int Total(int n) => Twice(new Product { Units = n }.Units);
                }
                """);
            var plugin = f.Component("point/mixed", "PointHooks", """
                using Astra.Mixin;
                [Mixin(typeof(Model))] public static class Trace {
                    [Inject("Total", At.Custom, Point = "test.match", Require = 4, Shift = Shift.After)]
                    public static void See() => Model.Count++;
                }
                """, host);
            var result = MixinWeaver.Weave(Request(host, plugin, new Rule(All)));
            Check(Read(result).Hooks.Single().Members.Length == 4, "expected four members");
            using var runtime = new MixinRuntime(result);
            Check((int)Call(runtime, "Total", 8)! == 16 && Count(runtime) == 4, "stack balance");
        });
        test("Point supports initialized local capture across try/finally", () =>
        {
            var host = f.Component("point/capture", "PointCapture", """
                public static class Model {
                    public static int Count;
                    public static int GetCount() => Count;
                    public static int Next(int n) => n + 1;
                    public static int Calc(int n) {
                        int total = n * 3;
                        try { return Next(total); }
                        finally { Count += total; }
                    }
                }
                """);
            var plugin = f.Component("point/capture", "CaptureRule", """
                using Astra.Mixin;
                [Mixin(typeof(Model))] public static class Trace {
                    [Inject("Calc", At.Custom, Point = "test.match")]
                    public static void See([LocalCapture(0)] int due) => Model.Count += due;
                }
                """, host);
            var result = MixinWeaver.Weave(Request(host, plugin, new Rule(c => c.Candidates
                .Where(i => i.Member == "Next").Select(i => i.Offset))));
            Check(Read(result).Hooks.Single().CapturedLocals.Length == 1, "slot");
            using var runtime = new MixinRuntime(result);
            Check((int)Call(runtime, "Calc", 3)! == 10 && Count(runtime) == 18, "capture and finally");
        });
        test("Custom site rejects prefixed fields even for an explicit match", () =>
        {
            var host = f.Component("point/prefix", "Prefix", """
                public class Model { public static volatile int V; public static int Value() => V; }
                """);
            var plugin = f.Component("point/prefix", "Prefixed", """
                using Astra.Mixin;
                [Mixin(typeof(Model))] public static class Trace {
                    [Inject("Value", At.Custom, Point = "test.match")] public static void See() { }
                }
                """, host);
            Reject("AM132", () => MixinWeaver.Weave(Request(host, plugin, new Rule(All))));
        });
        test("Custom selection refines typed constants", () =>
        {
            var result = Apply("""
                [ModifyConstant("Cost", 5, Point = "test.match")]
                public static int Add(int n) => n + 1;
                """, c =>
            {
                Check(c.Candidates is [{ Int32Value: 5 }] && c.Instructions.Any(i => i.Int32Value == 1), "constant view");
                return All(c);
            });
            using var runtime = new MixinRuntime(result);
            Check((int)Call(runtime, "Cost", 3)! == 19, "constant");
        });
        test("Already typed selectors cannot broaden to an unrelated overload", () =>
        {
            Reject("AM253", () => Apply("""
                [Inject("Use", At.Invoke, Owner = typeof(Model), Member = "Pick",
                    CallParameterTypes = new[] { typeof(int) }, Point = "test.match")]
                public static void See() { }
                """, c => [c.Instructions.Last(i => i.Member == "Pick").Offset]));
        });
        test("Point refinement preserves exclusive redirect conflicts", () =>
        {
            var code = """
                [Redirect("Pair", typeof(Model), "Scale", Require = 2, Ordinal = 1)]
                public static int A(int n, int factor) => n;
                [Redirect("Pair", typeof(Model), "Scale", Point = "test.match")]
                public static int B(int n, int factor) => factor;
                """;
            var request = Request(f.Host, f.Plugin(code), new Rule(c => [c.Candidates[^1].Offset]));
            var audit = MixinWeaver.Audit(request);
            Check(audit.Findings is [{ Code: "AM134", Participants.Length: 2 }], "exclusive redirect");
        });
        test("Custom rule failures are contextual, including deferred iteration", () =>
        {
            static IEnumerable<int> Fail(InjectionPointContext c)
            {
                yield return c.Candidates[0].Offset;
                throw new InvalidOperationException("rule failure");
            }
            var report = MixinWeaver.Audit(With(new Rule(Fail)));
            Check(report.Status == AuditStatus.Blocked && report.Findings is [{ Code: "AM252" }] &&
                report.Findings[0].Message.Contains("test.match") && report.Findings[0].Message.Contains("rule failure"),
                report.ToJson());
            Check(MixinWeaver.Audit(With(new Rule(All))).Status == AuditStatus.Ready, "failed rule polluted another request");
        });
        test("Custom point plan rejects stale or inconsistent records", () =>
        {
            var plan = Read(MixinWeaver.Weave(With(new Rule(All))));
            void Bad(Action<JsonNode> mutate)
            {
                var json = JsonNode.Parse(plan.ToJson())!;
                mutate(json);
                Reject("AM160", () => PlanSnapshot.Parse(json.ToJsonString()));
            }
            Bad(p => p["SchemaVersion"] = 8);
            Bad(p => p["Hooks"]![0]!.AsObject().Remove("CustomPoint"));
            Bad(p => p["Selections"]![0]!.AsObject().Remove("CustomPoint"));
            Bad(p => p["Hooks"]![0]!["CustomPoint"] = null);
            Bad(p => p["Selections"]![0]!["CustomPoint"]!["Argument"] = "wrong");
            Bad(p => p["Hooks"]![0]!["CustomPoint"]!["Id"] = "other");
            Bad(p => p["Hooks"]![0]!["Operation"] = "Field");
            Bad(p => p["Hooks"]![0]!["Shift"] = null);
            Bad(p =>
            {
                foreach (var key in new[] { "Hooks", "Selections" })
                    p[key]![0]!["CustomPoint"]!["ModuleVersionId"] = Guid.Empty;
            });
        });

        foreach (var (label, code, rules) in new (string, string, InjectionPoint[])[]
        {
            ("unknown", "AM251", []),
            ("empty registry entry", "AM250", [null!]),
            ("duplicate ID", "AM250", [new Rule(All), new Rule(All)]),
            ("invalid registered ID", "AM250", [new Rule(All, "Test")]),
            ("blank revision", "AM250", [new Rule(All, revision: " ")]),
            ("null result", "AM252", [new Rule(_ => null!)]),
            ("eager exception", "AM252", [new Rule(_ => throw new Exception("selection failed"))]),
            ("duplicate offset", "AM253", [new Rule(c => All(c).Concat(All(c)))]),
            ("negative offset", "AM253", [new Rule(_ => [-1])]),
            ("ret instead of candidate", "AM253", [new Rule(c => [c.Instructions[^1].Offset])]),
            ("no mandatory matches", "AM131", [new Rule(_ => [])])
        })
            test("Point rejects " + label, () => Reject(code, () => MixinWeaver.Weave(With(rules))));

        foreach (string syntax in new[]
        {
            "At.Custom", "At.Custom, Point = null", "At.Custom, Point = \"bad id\"",
            "At.Custom, Point = \"test.match\", Owner = typeof(Model)",
            "At.Custom, Point = \"test.match\", Access = FieldAccess.Read",
            "At.Head, Point = \"test.match\"", "At.Return, PointArgument = \"x\"",
            "At.Invoke, Owner = typeof(Model), Member = \"Scale\", PointArgument = \"x\""
        })
            test("Weaver and analyzer reject invalid point " + syntax, () =>
            {
                string code = $"[Inject(\"Pair\", {syntax})] public static void See() {{ }}";
                f.Analyzer("ASA023", code);
                Reject("AM250", () => Apply(code, All));
            });
        test("A missing optional target still requires explicit registration", () =>
        {
            var code = Observer.Replace("Pair", "Missing").Replace("Require = 2", "Require = 0");
            Reject("AM251", () => MixinWeaver.Weave(Request(f.Host, f.Plugin(code))));
        });
        test("Point observers cannot cancel or take CallbackInfo", () =>
        {
            Reject("AM136", () => Apply(Observer.Replace("Require = 2", "Cancellable = true, Require = 2"), All));
            Reject("AM136", () => Apply(Observer.Replace("See()", "See(CallbackInfo<int> callback)"), All));
        });
        test("Analyzer accepts a registered-at-runtime custom point", () => f.Analyzer(null, Observer));
    }
}
