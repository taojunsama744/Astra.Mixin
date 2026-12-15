using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class StringArgumentChecks
{
    private const string Model = """
        public class Model
        {
            public static int Calls;
            public static int Given;
            public static int Read() => Given;
            public static int Count() => Calls;
            public int Give(string id, int units) { Calls++; Given = units; return units; }
            public static int Value(int n) => n + 1;
            public static int Label(int n, string id) => n;
            public static int Pair(string key, string id, int n) => n;
            public static string Key() => "fruit.apple";
            public static int Single(string id) => 5;
            public int Mixed() => Give("fruit.pear", 2) * 100 + Give("fruit.apple", Value(2));
            public int Moved() => Give("fruit.apple", Value(2)) + Give("fruit.pear", 2) * 100;
            public int Repeat() => Give("fruit.apple", 1) * 100 + Give("fruit.pear", 2) * 10 + Give("fruit.apple", 3);
            public int Dynamic(string id) => Give(id, 3);
            public int Computed() => Give(Key(), 3);
            public int Branch(bool b) => Give(b ? "fruit.apple" : "fruit.pear", 3);
            public int Quantity(bool b) => Give("fruit.apple", b ? 3 : 4);
            public int Other() => Give("FRUIT.APPLE", 2);
            public int DoubleKey() => Pair("box", "fruit.apple", 4);
            public int Last() => Label(5, "fruit.apple");
            public int Empty() => Single("") + Single(" ");
            public int Unicode() => Single("果园.苹果") + Single("梨");
            public int Joined(bool b) => Give(b ? "fruit.apple" : Key(), Value(2));
            public int Generic() => Echo("fruit.apple", 3) + Echo("fruit.pear", 2);
            public static T Echo<T>(string id, T value) => value;
        }
        """;
    private const string Modify = """
        [ModifyArg("Mixed", typeof(Model), "Give", 1, StringArg="fruit.apple")]
        public static int Double(int n) => 2*n;
        """;
    private const string Observe = """
        [Inject("Repeat", At.Invoke, Owner=typeof(Model), Member="Give", StringArg="fruit.apple",
            AtOrdinal=1, Shift=Shift.After)]
        public static void Mark() => Model.Given += 10;
        """;
    private static string Mod(Fixture f, string host, string rules) =>
        f.Component("named-call", "NamedRules", $$"""
            using Astra.Mixin;
            [Mixin(typeof(Model), Id="garden.rules")]
            public static class Patch { {{rules}} }
            """, host);

    internal static WeaveResult ForVerification(Fixture f)
    {
        var host = f.Revision(Model);
        return MixinWeaver.Weave(host, Mod(f, host, Modify + Observe));
    }

    internal static void Register(Fixture f, Action<string, Action> test)
    {
        var host = f.Revision(Model);
        WeaveResult Apply(string rules) => MixinWeaver.Weave(host, Mod(f, host, rules));
        static PlanSnapshot Saved(WeaveResult image) => PlanSnapshot.Parse(image.Snapshot().ToJson());
        static void Equal(object? expected, object? actual)
        {
            if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, received {actual}");
        }
        static void Reject(string code, Action action)
        {
            try { action(); }
            catch (MixinException e) when (e.Code == code) { return; }
            throw new Exception($"Expected {code}");
        }
        void Play(string name, string method, string rules, int expected, params object[] args) => test(name, () =>
        {
            f.Analyzer(null, rules, hostPath: host);
            var image = Apply(rules);
            Saved(image);
            using var runtime = new MixinRuntime(image);
            Equal(expected, Call(runtime, method, args));
        });
        Play("StringArg selects only apples across instance calls and nested quantity evaluation", "Mixed", Modify, 206);
        Play("StringArg keeps the same item when the call order changes", "Moved", Modify.Replace("Mixed", "Moved"), 206);
        Play("StringArg survives a join in a different argument", "Quantity", Modify.Replace("Mixed", "Quantity"), 8, false);
        Play("StringArg supports trailing strings and explicit parameter lists", "Last",
            Modify.Replace("Mixed", "Last").Replace("\"Give\", 1", "\"Label\", 0, CallParameterTypes=new[]{typeof(int),typeof(string)}"), 10);
        Play("StringArgIndex disambiguates two string parameters", "DoubleKey",
            Modify.Replace("Mixed", "DoubleKey").Replace("\"Give\", 1", "\"Pair\", 2, StringArgIndex=1"), 8);
        Play("A literal filter works on an expression result including Unicode", "Unicode", """
            [ModifyExpressionValue("Unicode", typeof(Model), "Single", StringArg="果园.苹果")]
            public static int Add(int n) => n+7;
            """, 17);
        Play("An empty literal is distinct from a space", "Empty", """
            [Redirect("Empty", typeof(Model), "Single", StringArg="")]
            public static int Change(string key) => 1;
            """, 6);
        Play("StringArg can cancel before the intended call", "Mixed", """
            [Inject("Mixed", At.Invoke, Owner=typeof(Model), Member="Give", StringArg="fruit.apple", Cancellable=true)]
            public static void Cancel(CallbackInfo<int> ci) => ci.CancelWith(Model.Calls);
            """, 1);
        Play("StringArg wraps only a matching call and preserves its receiver", "Mixed", """
            [WrapOperation("Mixed", typeof(Model), "Give", StringArg="fruit.apple")]
            public static int Wrap(Model owner, string id, int n, System.Func<Model,string,int,int> next)
                => next(owner, id, n) + 4;
            """, 207);
        Play("StringArg filters by the original ID before any ModifyArgs edits", "Mixed", """
            [ModifyArgs("Mixed", typeof(Model), "Give", StringArg="fruit.apple")]
            public static void Change(ref string id, ref int n) { id = "fruit.pear"; n++; }
            [ModifyExpressionValue("Mixed", typeof(Model), "Give", StringArg="fruit.apple")]
            public static int Bonus(int n) => n * 2;
            """, 208);
        Play("StringArg can select a closed generic call", "Generic", """
            [ModifyArg("Generic", typeof(Model), "Echo", 1, CallGenericArguments=new[]{typeof(int)}, StringArg="fruit.apple")]
            public static int Double(int n) => n * 2;
            """, 8);
        Play("A string filter and the existing global ordinal compose without changing hard bounds", "Repeat",
            Modify.Replace("Mixed", "Repeat").Replace("StringArg=", "Require=2, Ordinal=1, StringArg="), 126);
        test("InvokeAssign selects the named call before choosing the result anchor", () =>
        {
            var image = Apply("""
                [Inject("Mixed", At.InvokeAssign, Owner=typeof(Model), Member="Give", StringArg="fruit.apple")]
                public static void After() => Model.Calls += 10;
                """);
            Equal(1, Saved(image).Hooks.Single().Assignments.Length);
            using var runtime = new MixinRuntime(image);
            Equal(203, Call(runtime, "Mixed"));
            Equal(12, Call(runtime, "Count"));
        });
        test("StringArg precedes the independent ordinal, not the raw call index", () =>
        {
            var image = Apply(Observe);
            Equal(1, Saved(image).Selections.Single().Candidates);
            using var runtime = new MixinRuntime(image);
            Equal(123, Call(runtime, "Repeat"));
            Equal(13, Call(runtime, "Read"));
        });
        test("Each AlsoAt can name a different literal and overlapping hits run only once", () =>
        {
            var rules = """
                [Inject("Mixed", At.Invoke, Owner=typeof(Model), Member="Give", StringArg="fruit.pear", Require=2)]
                [AlsoAt(At.Invoke, Owner=typeof(Model), Member="Give", StringArg="fruit.apple")]
                [AlsoAt(At.Invoke, Owner=typeof(Model), Member="Give", StringArg="fruit.pear")]
                public static void Mark() => Model.Calls += 10;
                """;
            f.Analyzer(null, rules, hostPath: host);
            var image = Apply(rules);
            Equal(2, Saved(image).Selections.Single().Candidates);
            using var runtime = new MixinRuntime(image);
            Call(runtime, "Mixed");
            Equal(22, Call(runtime, "Count"));
        });
        foreach (string method in new[] { "Computed", "Dynamic", "Branch", "Joined", "Other" })
            test("StringArg refuses unproven or different values in " + method, () =>
            {
                var code = Modify.Replace("Mixed", method);
                Reject("AM131", () => Apply(code));
                var skipped = Apply(code.Replace("StringArg=", "Require=0, StringArg="));
                Equal(0, Saved(skipped).Selections.Single().Selected);
                Equal(true, File.ReadAllBytes(host).AsSpan().SequenceEqual(skipped.Host.Bytes.Span));
            });
        foreach (var (caseName, code) in new[] {
            ("negative index", Modify.Replace("StringArg=", "StringArgIndex=-2, StringArg=")),
            ("index without literal", Modify.Replace("StringArg=\"fruit.apple\"", "StringArgIndex=0")),
            ("null literal", Modify.Replace("\"fruit.apple\"", "null")),
            ("wrong parameter type", Modify.Replace("StringArg=", "CallParameterTypes=new[]{typeof(string),typeof(int)}, StringArgIndex=1, StringArg=")),
            ("method callback", """[Inject("Mixed", At.Return, StringArg="apple")] public static void Bad(CallbackInfo<int> ci) {}"""),
            ("field", """[Inject("Mixed", At.Field, Owner=typeof(Model), Member="Given", StringArg="apple")] public static void Bad() {}""")
        })
            test("Invalid StringArg declaration: " + caseName, () =>
            {
                f.Analyzer("ASA005", code, hostPath: host);
                Reject("AM260", () => Apply(code));
            });
        test("Plans and upgrade findings retain literal identity without exposing literal values", () =>
        {
            var plan = Saved(Apply(Modify));
            Equal(false, plan.ToJson().Contains("fruit.apple"));
            Equal(true, plan.Selections.Single().PointSpec!.StartsWith("StringArg[", StringComparison.Ordinal));
            var other = Saved(Apply(Modify.Replace("fruit.apple", "fruit.pear")));
            var audit = other.CompareTo(plan);
            Equal(true, audit.Findings.Any(i => i.Code == "AM198"));
            Equal(false, audit.ToJson().Contains("fruit."));
            plan.Selections[0] = plan.Selections[0] with { PointSpec = "StringArg[1]=bad" };
            Reject("AM160", () => PlanSnapshot.Parse(plan.ToJson()));
        });
    }
}
