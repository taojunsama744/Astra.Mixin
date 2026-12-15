using System.Reflection;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class SelectionChecks
{
    private const string Fallback = """
        [Group("update", Min = 1, Max = 1)]
        [Inject("Compute", At.Head, Require = 0)]
        public static void Old(ref int n, CallbackInfo<int> ci) => n += 2;
        [Group("update", Min = 1, Max = 1)]
        [Inject("Evaluate", At.Head, Require = 0)]
        public static void New(ref int n, CallbackInfo<int> ci) => n += 5;
        """;
    private const string Alternate = """
        [Group("update", Max = 1)]
        [Inject("Compute", At.Return, Require = 0)]
        [AlsoTarget("Evaluate")]
        public static void End(CallbackInfo<int> ci) => ci.ReturnValue *= 2;
        """;
    private const string Overloads = """
        [Group("zeros", Min = 2, Max = 2)]
        [ModifyReturnValue("Zero", ParameterTypes = new Type[0])]
        [AlsoTarget("Zero", ParameterTypes = new[] { typeof(int) })]
        public static int Add(int n) => n + 3;
        """;
    private const string Calls = """
        [Group("prices", Min = 2, Max = 2)]
        [ModifyArg("Pair", typeof(Model), "Scale", 0, Require = 1, Allow = 2)]
        [AlsoTarget("Cost")]
        public static int Raise(int n) => n + 1;
        """;
    private const string Absent = """
        [Inject("Absent", At.Return, Require = 0)]
        public static void NoCall(CallbackInfo<int> ci) => throw new Exception();
        """;
    private const string Merged = """
        using Astra.Mixin;
        [Mixin(typeof(Model))]
        public class Extension
        {
            [Unique] private readonly int bonus = 10;
            [ModifyReturnValue("Instance", Require = 0)]
            [AlsoTarget("Missing")]
            int Extra(int n) => n + bonus;
            [Inject("Gone", At.Return, Require = 0)]
            void Nothing(CallbackInfo<int> ci) => throw new System.Exception();
        }
        """;

    private static void Equal(object expected, object? actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, received {actual}");
    }

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MixinException e) when (e.Code == code) { return; }
        throw new Exception($"Expected {code}");
    }

    public static WeaveResult ForVerification(Fixture f) => MixinWeaver.Weave(f.Host,
        f.Plugin(Fallback + Overloads + Calls), f.Plugin(Alternate), f.Build("MergedChoices", Merged));

    public static void Register(Fixture f, Action<string, Action> test)
    {
        string renamed = f.Revision(Sources.Host.Replace("int Compute(", "int Evaluate("));
        string both = f.Revision(Sources.Host.Replace("public static int Count;", """
            public static int Count;
            public static int Evaluate(int n) => n + 1;
            """));
        string neither = f.Revision(Sources.Host.Replace("int Compute(", "int Other("));
        string plugin = f.Plugin(Fallback);
        string alternate = f.Plugin(Alternate);

        test("Exactly one of two optional callbacks runs in each host revision", () =>
        {
            using var first = MixinRuntime.Load(f.Host, plugin);
            using var next = MixinRuntime.Load(renamed, plugin);
            Equal(7, Call(first, "Compute", 4));
            Equal(10, Call(next, "Evaluate", 4));
            var result = MixinWeaver.Weave(f.Host, plugin);
            Equal(1, result.Hooks.Count);
            Equal(1, result.Groups.Single().Matched);
            Equal(2, result.Groups.Single().Total);
            Equal("Evaluate", result.Selections.Single(s => s.Target == null).Method);
        });
        test("Both methods present exceeds Max, neither method present fails Min", () =>
        {
            foreach (string host in new[] { both, neither })
            {
                Reject("AM196", () => MixinWeaver.Weave(host, plugin));
                var audit = MixinWeaver.Audit(new(host, [plugin], []));
                Equal(AuditStatus.Blocked, audit.Status);
                Equal("AM196", audit.Findings.Single().Code);
                Equal(host == both ? 2 : 0, audit.Groups.Single().Matched);
                Equal(2, audit.Selections.Length);
            }
        });
        test("One handler can follow a rename and cannot bind twice under Max 1", () =>
        {
            using var a = MixinRuntime.Load(f.Host, alternate);
            using var b = MixinRuntime.Load(renamed, alternate);
            Equal(10, Call(a, "Compute", 4));
            Equal(10, Call(b, "Evaluate", 4));
            Reject("AM196", () => MixinWeaver.Weave(both, alternate));
        });
        test("A change of active candidate requires baseline review even at the same group count", () =>
        {
            var baseline = MixinWeaver.Weave(f.Host, alternate).Snapshot();
            var review = MixinWeaver.Audit(new(renamed, [alternate], []), baseline);
            Equal(AuditStatus.Review, review.Status);
            Equal(true, review.ComparedToBaseline);
            Equal(2, review.Findings.Count(i => i.Code == "AM198"));
            Equal(1, review.Groups.Single().Matched);
        });
        test("Separate mixins can reuse one group name and compose deterministically", () =>
        {
            var a = MixinWeaver.Weave(f.Host, plugin, alternate);
            var b = MixinWeaver.Weave(f.Host, alternate, plugin);
            Equal(2, a.Groups.Count);
            Equal(a.Snapshot().ToJson(), b.Snapshot().ToJson());
            using var runtime = new MixinRuntime(a);
            Equal(14, Call(runtime, "Compute", 4));
        });
        test("Same-name groups in independent mixins within one DLL stay local", () =>
        {
            var mod = f.Build("Dual", $$"""
                using Astra.Mixin;
                [Mixin(typeof(Model))] public static class A { {{Fallback}} }
                [Mixin(typeof(Model))] public static class B { {{Alternate}} }
                """);
            Equal(2, MixinWeaver.Weave(f.Host, mod).Groups.Count);
        });
        test("Multiple exact overloads share a handler and retain unique hook identities", () =>
        {
            var result = MixinWeaver.Weave(f.Host, f.Plugin(Overloads));
            Equal(2, result.Hooks.Count);
            Equal(2, result.Selections.Select(s => s.Signature).Distinct().Count());
            var snapshot = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal(0, result.Snapshot().CompareTo(snapshot).Findings.Length);
            using var runtime = new MixinRuntime(result);
            Equal(6, Call(runtime, "Zero"));
            Equal(12, Call(runtime, "Zero", 9));
        });
        test("Distinct parameter filters allow one missing overload without an ambiguous fallback", () =>
        {
            var result = MixinWeaver.Weave(f.Host, f.Plugin(Overloads.Replace("Min = 2", "Min = 1")
                .Replace("typeof(int)", "typeof(bool)").Replace("ParameterTypes = new Type", "Require = 0, ParameterTypes = new Type")));
            Equal(1, result.Hooks.Count);
            Equal(1, result.Selections.Count(s => s.Selected == 0));
        });
        test("Instruction bounds are per method and Group counts bindings instead of sites", () =>
        {
            var result = MixinWeaver.Weave(f.Host, f.Plugin(Calls));
            Equal(3, result.Hooks.Sum(h => h.Sites));
            Equal(2, result.Groups.Single().Matched);
            using var runtime = new MixinRuntime(result);
            Equal(42, Call(runtime, "Pair", 2));
            Equal(16, Call(runtime, "Cost", 2));
        });
        test("Check range and Expect before Ordinal, emit only the chosen call", () =>
        {
            var mod = f.Plugin("""
                [ModifyArg("Pair", typeof(Model), "Scale", 0, Require=1, Allow=3, Expect=2, Ordinal=1)]
                public static int Edit(int n) => n + 1;
                """);
            var result = MixinWeaver.Weave(f.Host, mod);
            var s = result.Selections.Single();
            Equal(2, s.Candidates);
            Equal(1, s.Selected);
            Equal(false, s.ExpectationMissed);
            Equal(0, MixinWeaver.Audit(new(f.Host, [mod], [])).Findings.Length);
            using var runtime = new MixinRuntime(result);
            Equal(32, Call(runtime, "Pair", 2));
        });
        test("Multiple Return offsets contribute one group binding", () =>
        {
            var mod = f.Plugin("""
                [Group("returns", Max=1)]
                [Inject("Many", At.Return, Require=2, Allow=4)]
                public static void After(CallbackInfo<int> ci) => ci.ReturnValue += 5;
                """);
            var result = MixinWeaver.Weave(f.Host, mod);
            Equal(1, result.Groups.Single().Matched);
            Equal(3, result.Selections.Single().Candidates);
            using var runtime = new MixinRuntime(result);
            Equal(4, Call(runtime, "Many", -1));
            Equal(8, Call(runtime, "Many", 0));
            Equal(47, Call(runtime, "Many", 1));
        });
        test("An absent optional method produces a real no-op with a round-trippable plan", () =>
        {
            var result = MixinWeaver.Weave(f.Host, f.Plugin(Absent));
            Equal(result.OriginalSha256, result.Host.Sha256);
            Equal(0, result.Targets.Count);
            Equal(0, result.Hooks.Count);
            var snapshot = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal(0, snapshot.CompareTo(snapshot).Findings.Length);
            Equal(0, snapshot.Selections.Single().Candidates);
        });
        test("Missing instructions skip the transform without treating the enclosing method as missing", () =>
        {
            var mod = f.Plugin("""
                [Group("optional", Min=0, Max=0)]
                [ModifyConstant("Cost", 777, Require=0, Ordinal=0)]
                public static int Change(int n) => n + 1;
                """);
            var result = MixinWeaver.Weave(f.Host, mod);
            var plan = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal(true, plan.Selections.Single().Target!.Contains("::Cost("));
            Equal(0, plan.Hooks.Length);
            Equal(result.OriginalSha256, result.Host.Sha256);
        });
        test("Optional Return on a throw-only method emits no prologue or epilogue", () =>
        {
            var result = MixinWeaver.Weave(f.Host, f.Plugin(Absent.Replace("Absent", "Fail")));
            Equal(0, result.Hooks.Count);
            Equal(result.OriginalSha256, result.Host.Sha256);
            Equal(true, result.Selections.Single().Target!.Contains("::Fail("));
        });
        test("Expect produces Info without suppressing a real injection or comparison", () =>
        {
            var mod = f.Plugin(Alternate.Replace("Require = 0", "Require = 0, Expect = 1"));
            var result = MixinWeaver.Weave(f.Host, mod);
            var snapshot = PlanSnapshot.Parse(result.Snapshot().ToJson());
            foreach (var audit in new[] { snapshot.CompareTo(snapshot), MixinWeaver.Audit(new(f.Host, [mod], []), snapshot) })
            {
                Equal(true, audit.ComparedToBaseline);
                Equal(AuditStatus.Ready, audit.Status);
                Equal(FindingSeverity.Info, audit.Findings.Single().Severity);
                Equal("AM197", audit.Findings.Single().Code);
            }
            using var runtime = new MixinRuntime(result);
            Equal(10, Call(runtime, "Compute", 4));
        });
        test("An entirely skipped merged template leaves the host and its constructors untouched", () =>
        {
            var plugin = f.Build("AllSkipped", Merged.Replace("\"Instance\"", "\"GoneToo\""));
            var result = MixinWeaver.Weave(f.Host, plugin);
            Equal(0, result.Members.Count);
            Equal(0, result.Constructors.Count);
            Equal(result.OriginalSha256, result.Host.Sha256);
            Equal(3, PlanSnapshot.Parse(result.Snapshot().ToJson()).Selections.Length);
        });
        test("A partially active merged template copies its initializer once and drops unused callbacks", () =>
        {
            var result = MixinWeaver.Weave(f.Host, f.Build("PartiallyActive", Merged));
            var snapshot = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal(1, snapshot.Members.Count(m => m.Kind == MemberKind.Handler));
            Equal(1, snapshot.Constructors.Single().Initializers.Length);
            using var runtime = new MixinRuntime(result);
            Equal(19, Call(runtime, "Instance", 2));
            Equal(false, runtime.Host.GetType("Model")!.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
                .Any(m => m.Name.EndsWith("_Nothing", StringComparison.Ordinal)));
        });
        test("Skipped merged handlers cannot leak through a copied call", () =>
        {
            var plugin = f.Build("BadCall", Merged.Replace("=> n + bonus;", "{ Nothing(null); return n + bonus; }"));
            Reject("AM173", () => MixinWeaver.Weave(f.Host, plugin));
        });
        test("Optional inactive Redirect does not own a site or block another injection", () =>
        {
            var mod = f.Plugin("""
                [Group("call", Max=1)]
                [Redirect("Cost", typeof(Model), "Gone", Require=0)]
                public static int Missing(int n, int k) => -1;
                [Group("call", Max=1)]
                [Redirect("Cost", typeof(Model), "Scale", Require=0)]
                public static int Replace(int n, int k) => n + k;
                """);
            var result = MixinWeaver.Weave(f.Host, mod);
            Equal(1, result.Hooks.Count);
            using var runtime = new MixinRuntime(result);
            Equal(8, Call(runtime, "Cost", 2));
        });
        test("Group guard survives deterministic concurrent planning", () =>
        {
            var plans = new string[8];
            Parallel.For(0, plans.Length, i =>
                plans[i] = MixinWeaver.Weave(f.Host, plugin, alternate).Snapshot().ToJson());
            Equal(1, plans.Distinct().Count());
        });
        test("Changing only a group's hard upper bound is visible to review", () =>
        {
            var snapshot = MixinWeaver.Weave(f.Host, alternate).Snapshot();
            var prior = snapshot with { Groups = [snapshot.Groups[0] with { Max = 2 }] };
            var review = snapshot.CompareTo(prior);
            Equal(AuditStatus.Review, review.Status);
            Equal("AM198", review.Findings.Single().Code);
        });
        test("An inactive method becoming visible with zero matching instructions is still reported", () =>
        {
            var mod = f.Plugin("""
                [ModifyConstant("Evaluate", 777, Require=0)]
                public static int Raise(int n) => n + 2;
                """);
            var before = MixinWeaver.Weave(f.Host, mod).Snapshot();
            var after = MixinWeaver.Weave(renamed, mod).Snapshot();
            Equal(0, after.Hooks.Length);
            Equal(true, after.CompareTo(before).Findings.Any(e => e.Code == "AM198"));
        });
        test("Reject inconsistent schema, dangling, missing and duplicated target selection rows", () =>
        {
            var plan = MixinWeaver.Weave(f.Host, alternate).Snapshot();
            var bound = plan.Selections.Single(s => s.Selected > 0);
            var skipped = plan.Selections.Single(s => s.Selected == 0);
            var group = plan.Groups.Single();
            void Bad(PlanSnapshot snapshot) => Reject("AM160", () => PlanSnapshot.Parse(snapshot.ToJson()));
            Bad(plan with { SchemaVersion = 4 });
            Bad(plan with { Selections = [] });
            Bad(plan with { Selections = [null!] });
            Bad(plan with { Selections = [bound, skipped, skipped] });
            Bad(plan with { Selections = [bound, skipped with { Candidates = 1, Selected = 1 }] });
            Bad(plan with { Selections = [bound with { Selected = 0 }, skipped] });
            Bad(plan with { Selections = [bound with { Target = null }, skipped] });
            Bad(plan with { Selections = [bound with { TargetType = "Wrong" }, skipped] });
            Bad(plan with { Selections = [bound with { Handler = "Wrong" }, skipped] });
            Bad(plan with { Selections = [bound, skipped with { Group = null }] });
            Bad(plan with { Groups = [null!] });
            Bad(plan with { Groups = [] });
            Bad(plan with { Groups = [group, group] });
            Bad(plan with { Groups = [group with { Max = 0 }] });
            Bad(plan with { Groups = [group with { Matched = 0 }] });
            Bad(plan with { Groups = [group with { Total = 3 }] });
        });

        const string site = """
            [ModifyArg("Pair",typeof(Model),"Scale",0, Require=1, Allow=2)]
            public static int Modify(int n) => n+1;
            """;
        void Invalid(string title, string code, string declaration) =>
            test(title, () => Reject(code, () => MixinWeaver.Weave(f.Host, f.Plugin(declaration))));
        Invalid("Reject negative Require", "AM194", Absent.Replace("Require = 0", "Require = -1"));
        Invalid("Reject inverted hard bounds", "AM194", site.Replace("Allow=2", "Allow=0"));
        Invalid("Reject invalid advisory sentinel", "AM194", site.Replace("Allow=2", "Expect=-2"));
        Invalid("Reject actual count over Allow", "AM131", site.Replace("Allow=2", "Allow=1"));
        Invalid("Reject actual count under Require", "AM131", site.Replace("Require=1, Allow=2", "Require=3, Allow=4"));
        Invalid("Allowing zero does not hide an out-of-range ordinal on a nonempty selection", "AM131",
            site.Replace("Require=1, Allow=2", "Require=0, Allow=5, Ordinal=2"));
        Invalid("Optional does not hide ambiguous overloads", "AM120", Absent.Replace("Absent", "Pick"));
        Invalid("Optional does not hide unsupported targets", "AM121", Absent.Replace("Absent", "Take"));
        Invalid("Optional does not hide callback result mismatch", "AM125", Absent.Replace("Absent", "Touch"));
        Invalid("Optional does not hide an invalid callback declaration", "AM125", Absent.Replace("CallbackInfo<int>", "string"));
        Invalid("Optional does not hide an extra target signature mismatch", "AM125", Alternate.Replace("Evaluate", "Touch"));
        Invalid("Optional does not hide an invalid site selector", "AM135", """
            [Inject("Absent", At.Invoke, Require=0)] public static void NoSelector() {}
            """);
        Invalid("Missing callback still validates CaptureInstance", "AM126", """
            [Inject("Gone", At.Head, CaptureInstance=true, Require=0)]
            public static void Bad(string fake, CallbackInfo ci) {}
            """);
        Invalid("Missing callback still validates explicit parameters", "AM126", """
            [Inject("Gone", At.Head, ParameterTypes=new[]{typeof(string)}, Require=0)]
            public static void Bad(int n, CallbackInfo ci) {}
            """);
        Invalid("Missing Return still rejects by-ref arguments", "AM127", """
            [Inject("Gone", At.Return, Require=0)]
            public static void Bad(ref int n, CallbackInfo ci) {}
            """);
        Invalid("Empty Slice is invalid even with no target method", "AM137", """
            [Slice, ModifyConstant("Gone", 2, Require=0)]
            public static int Bad(int n) => n;
            """);
        Invalid("Optional method cannot hide a malformed boundary", "AM137", """
            [Slice(From="A"), ModifyConstant("Gone", 2, Require=0)]
            public static int Bad(int n) => n;
            """);
        Invalid("Optional instruction cannot hide a missing slice boundary", "AM137", """
            [Slice(From="A", FromOwner=typeof(Model)), ModifyConstant("Compute", 2, Require=0)]
            public static int Bad(int n) => n;
            """);
        Invalid("Optional wrapper without any matching calls still needs its continuation", "AM138", """
            [WrapOperation("Cost", typeof(Model), "Gone", Require=0)]
            public static int Bad(int n) => n;
            """);
        Invalid("Missing call filter cannot contain null types", "AM199", """
            [Redirect("Cost", typeof(Model), "Gone", Require=0, CallParameterTypes=new Type[]{null})]
            public static int Bad(int n) => n;
            """);
        test("An optional wrapper and a multi-target invocation observer keep independent counts", () =>
        {
            var mod = f.Plugin("""
                [WrapOperation("Cost", typeof(Model), "Absent", Require=0)]
                public static int Skip(int n, Func<int,int> next) => next(n);
                [Group("calls", Min=2, Max=2)]
                [Inject("Cost", At.Invoke, Owner=typeof(Model), Member="Scale", Require=1, Allow=2)]
                [AlsoTarget("Pair")] public static void Trace() => Model.Count++;
                """);
            var result = MixinWeaver.Weave(f.Host, mod);
            Equal(2, result.Groups.Single().Matched);
            Equal(3, result.Selections.Sum(s => s.Selected));
            using var runtime = new MixinRuntime(result);
            Equal(28, Call(runtime, "Pair", 2));
            Equal(11, Call(runtime, "Cost", 2));
            Equal(3, Call(runtime, "GetCount"));
        });
        Invalid("Optional sites retain hard redirect conflicts", "AM134", """
            [Redirect("Cost", typeof(Model), "Scale", Require=0)] public static int A(int n,int k) => 1;
            [Redirect("Cost", typeof(Model), "Scale", Require=0)] public static int B(int n,int k) => 2;
            """);
        Invalid("Secondary constructor selector honors constructor restrictions", "AM190", """
            [Inject("Compute", At.Head)] [AlsoTarget(".ctor")] public static void H(CallbackInfo<int> ci) {}
            """);
        Invalid("Reject missing secondary target when required", "AM120", Calls.Replace("\"Cost\"", "\"Absent\""));
        Invalid("Reject repeated explicit target", "AM199", Alternate.Replace("Evaluate", "Compute"));
        Invalid("Reject distinct selectors resolving to same method", "AM199",
            Alternate.Replace("AlsoTarget(\"Evaluate\")", "AlsoTarget(\"Compute\",ParameterTypes=new[]{typeof(int)})"));
        Invalid("Reject empty secondary method", "AM199", Alternate.Replace("Evaluate", " "));
        Invalid("Reject null ParameterTypes entries", "AM199", Overloads.Replace("new[] { typeof(int) }", "new Type[]{null}"));
        Invalid("Reject empty injection group", "AM195", Alternate.Replace("update", " "));
        Invalid("Reject inverted group limits", "AM195", Alternate.Replace("Max = 1", "Min = 3, Max = 1"));
        Invalid("Reject conflicting limits inside the same group", "AM195", Fallback.Replace("Max = 1)]\n[Inject(\"Evaluate", "Max = 2)]\n[Inject(\"Evaluate"));
        Invalid("Group without a patch does not disappear", "AM115", "[Group(\"fake\")] public static void NoPatch() {}");
        Invalid("AlsoTarget without a patch does not disappear", "AM115", "[AlsoTarget(\"Compute\")] public static void NoPatch() {}");

        test("Analyzer accepts optional alternatives", () => f.Analyzer(null, Fallback));
        test("Analyzer accepts shared overload handler", () => f.Analyzer(null, Overloads));
        test("Analyzer accepts Allow greater than Require", () =>
            f.Analyzer(null, site.Replace("Allow=2", "Allow=2, Ordinal=1, Expect=2")));
        test("Analyzer catches malformed bounds", () => f.Analyzer("ASA015", site.Replace("Allow=2", "Allow=0")));
        test("Analyzer catches malformed groups", () => f.Analyzer("ASA016", Alternate.Replace("Max = 1", "Max = 0")));
        test("Analyzer catches inconsistent group bounds", () =>
            f.Analyzer("ASA016", Fallback.Replace("Max = 1)]\n[Inject(\"Evaluate", "Max = 2)]\n[Inject(\"Evaluate")));
        test("Analyzer catches duplicate explicit targets", () => f.Analyzer("ASA017", Alternate.Replace("Evaluate", "Compute")));
        test("Analyzer checks overloads on additional targets", () => f.Analyzer("ASA003", Alternate.Replace("Evaluate", "Pick")));
        test("Analyzer checks callback type on additional targets", () => f.Analyzer("ASA002", Alternate.Replace("Evaluate", "Touch")));
        test("Analyzer checks constructor restrictions on additional targets", () =>
            f.Analyzer("ASA013", Alternate.Replace("Evaluate", ".ctor").Replace("At.Return", "At.Head")));
    }
}
