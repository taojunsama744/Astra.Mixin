using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class SurrogateChecks
{
    private const string Price = """
        [ModifyReturnValue("Compute")]
        public static int Price(int current, int n) => current + n;
        [Surrogate]
        public static long Price(long current, string s) => current + s.Length;
        """;
    private const string Revised = """
        public class Model {
            public static long Compute(string s) => 40;
            public static int Other(int n) => n+1;
        }
        """;
    private const string Callbacks = """
        [Inject("Compute", At.Head)]
        public static void Begin(ref int n, CallbackInfo<int> cb) => n++;
        [Surrogate]
        public static void Begin(ref string s, [Share("value")] ref long value, CallbackRef<long> cb)
        { s += "!"; value = s.Length; }
        [Inject("Compute", At.Tail)]
        public static void End(CallbackInfo<int> cb) => cb.ReturnValue += 10;
        [Surrogate]
        public static void End(string s, [Share("value")] ref long value, CallbackRef<long> cb)
        { cb.ReturnValue += value + s.Length; }
        """;
    private const string Locals = """
        [Inject("Compute", At.Return)]
        public static void Read([LocalCapture(0)] int n, CallbackInfo<int> cb) => cb.ReturnValue += n;
        [Surrogate]
        public static void Read([LocalCapture(0)] string s, CallbackInfo<int> cb) => cb.ReturnValue += s.Length;
        """;
    private const string WithLocal = """
        public class Model {
            static void Keep(ref string text) {}
            public static int Compute(int n) { string s = "test"; Keep(ref s); return n; }
        }
        """;

    public static WeaveResult ForVerification(Fixture f) => MixinWeaver.Weave(f.Revision(Revised), f.Plugin(Callbacks + Price));

    public static void Register(Fixture f, Action<string, Action> test)
    {
        string updated = f.Revision(Revised);
        static void Check(bool valid)
        {
            if (!valid) throw new Exception("Incorrect overload selection.");
        }
        void Reject(string body, string code = "AM219", string? host = null, string? contains = null)
        {
            try { MixinWeaver.Weave(host ?? f.Host, f.Plugin(body)); }
            catch (MixinException e) when (e.Code == code && (contains == null || e.Message.Contains(contains))) { return; }
            throw new Exception("Expected " + code);
        }
        test("One compiled result transform uses the primary or an exact alternate across updates", () =>
        {
            var plugin = f.Plugin(Price);
            f.Analyzer(null, Price);
            f.Analyzer(null, Price, hostPath: updated);
            using var old = MixinRuntime.Load(f.Host, plugin);
            var image = MixinWeaver.Weave(updated, plugin);
            using var current = new MixinRuntime(image);
            Check(Equals(Call(old, "Compute", 2), 5) && Equals(Call(current, "Compute", "ABC"), 43L));
            var plan = PlanSnapshot.Parse(image.Snapshot().ToJson());
            Check(plan.Hooks.Single().Handler.Contains("System.Int64,System.String") &&
                plan.Hooks[0].Handler == plan.Selections.Single().Handler &&
                plan.Selections[0].PrimaryHandler!.Contains("System.Int32,System.Int32"));
            plan.Selections[0] = plan.Selections[0] with { PrimaryHandler = "System.Int32 Patch::Other(System.Int32)" };
            try { PlanSnapshot.Parse(plan.ToJson()); }
            catch (MixinException e) when (e.Code == "AM160") { return; }
            throw new Exception("Unrelated primary accepted");
        });
        test("One multi-class mixin may bind a different overload on each class", () =>
        {
            var host = f.Revision(Revised + "\npublic class Extra { public static int Compute(int n) => n+1; }");
            var source = $$"""
                using Astra.Mixin;
                [Mixin(typeof(Model),typeof(Extra))] public static class Patch {
                    {{Price}}
                }
                """;
            f.AnalyzeSource(null, source, host);
            var image = MixinWeaver.Weave(host, f.Component("alternate-class", "SameName", source, host));
            var plan = PlanSnapshot.Parse(image.Snapshot().ToJson());
            Check(plan.Selections.Length == 2 && plan.Selections.Count(s => s.PrimaryHandler != null) == 1);
            using var current = new MixinRuntime(image);
            Check(Equals(Call(current, "Compute", "ABC"), 43L));
            Check(Equals(current.Host.GetType("Extra")!.GetMethod("Compute")!.Invoke(null, [2]), 5));
        });
        test("Alternate Head and Tail handlers share values, stack callbacks and ref arguments", () =>
        {
            var plugin = f.Plugin(Callbacks);
            f.Analyzer(null, Callbacks, hostPath: updated);
            using var old = MixinRuntime.Load(f.Host, plugin);
            using var current = MixinRuntime.Load(updated, plugin);
            Check(Equals(Call(old, "Compute", 2), 14) && Equals(Call(current, "Compute", "AB"), 46L));
        });
        test("AlsoTarget selects independently and a group counts each selected binding once", () =>
        {
            var body = "[Group(\"value\", Min=2, Max=2)] [AlsoTarget(\"Other\")]\n" + Price;
            f.Analyzer(null, body, hostPath: updated);
            var image = MixinWeaver.Weave(updated, f.Plugin(body));
            var plan = PlanSnapshot.Parse(image.Snapshot().ToJson());
            Check(plan.Groups.Single().Matched == 2 && plan.Hooks.Select(h => h.Handler).Distinct().Count() == 2);
            using var current = new MixinRuntime(image);
            Check(Equals(Call(current, "Other", 2), 5) && Equals(Call(current, "Compute", "ABC"), 43L));
        });
        test("Primary wins even if another overload could omit the target parameters", () =>
        {
            var body = Price + "\n[Surrogate] public static int Price(int current) => 0;";
            f.Analyzer(null, body);
            using var r = MixinRuntime.Load(f.Host, f.Plugin(body));
            Check(Equals(Call(r, "Compute", 2), 5));
        });
        test("A changed local type selects the matching alternate", () =>
        {
            var host = f.Revision(WithLocal);
            f.Analyzer(null, Locals, hostPath: host);
            using var r = MixinRuntime.Load(host, f.Plugin(Locals));
            Check(Equals(Call(r, "Compute", 2), 6));
        });
        test("An unsafe read is never suppressed by an alternate", () =>
        {
            var host = f.Revision(WithLocal.Replace("string s = \"test\"; Keep(ref s);", "if (n > 0) { string s = \"test\"; Keep(ref s); }"));
            Reject(Locals.Replace("int n, CallbackInfo", "string n, CallbackInfo")
                .Replace("+= n;", "+= n.Length;").Replace("[LocalCapture(0)] string s, ", "")
                .Replace("+= s.Length;", "+= 9;"), "AM213", host);
        });
        test("An absent PDB does not silently drop a named capture", () =>
            Reject(Locals.Replace("LocalCapture(0)", "LocalCapture(\"s\")"), "AM283", f.Revision(WithLocal)));
        test("Alternates never choose a target overload for the author", () =>
            Reject(Price, "AM120", f.Revision(Revised.Replace("int Other", "int Compute"))));
        test("Inactive merged alternatives are removed from the host", () =>
        {
            var source = $$"""
                using Astra.Mixin;
                [Mixin(typeof(Model))] public class Patch {
                    [Unique] private static int Bonus() => 1;
                    {{Price.Replace("s.Length;", "s.Length + Bonus();")}}
                }
                """;
            var image = MixinWeaver.Weave(updated, f.Build("AlternateMerged", source));
            var plan = PlanSnapshot.Parse(image.Snapshot().ToJson());
            Check(plan.Members.Count(m => m.Kind == MemberKind.Handler) == 1);
            using var r = new MixinRuntime(image);
            Check(Equals(Call(r, "Compute", "ABC"), 44L));
        });
        const string none = """
            [Inject("Compute", At.Return)] public static void Read(CallbackInfo<string> cb) {}
            [Surrogate] public static void Read(CallbackRef<long> cb) {}
            """;
        const string two = none + """

            [Surrogate] public static void Read(int x, CallbackInfo<int> cb) {}
            [Surrogate] public static void Read(CallbackRef<int> cb) {}
            """;
        void Invalid(string name, string body, string? reason = null) => test(name, () =>
        {
            Reject(body, contains: reason);
            f.Analyzer("ASA044", body);
        });
        Invalid("All handler signatures disagree", none, "found 0");
        Invalid("Two matching alternate handlers are ambiguous", two, "found 2");
        Invalid("An orphan alternate needs one primary", "[Surrogate] public static int Edit(int n) => n;");
        Invalid("An alternate cannot carry its own target", Price.Replace("[Surrogate]", "[Surrogate, AlsoTarget(\"Other\")]"));
        Invalid("An operation is not a method callback", """
            [ModifyArg("Cost", typeof(Model), "Scale", 0)] public static int Edit(int n) => n;
            [Surrogate] public static long Edit(long n) => n;
            """);
    }
}
