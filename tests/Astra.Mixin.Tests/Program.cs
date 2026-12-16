using Astra.Mixin.Runtime;
using Astra.Mixin.Tests;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

if (args is ["--public-api"])
{
    Console.WriteLine(PublicApi.Snapshot());
    return 0;
}
using var f = new Fixture();
if (args is ["--scale-bench", var scenario]) return ScaleBench.Run(f, scenario);
if (args is ["--scale"]) return ScaleChecks.Run(f);
if (args is ["--scale", "--verify-il", var scaleTool]) return ScaleChecks.Run(f, scaleTool);
if (args is ["--bench"]) return Bench.Run(f);
if (args is ["--bench", "--json"]) return Bench.Run(f, json: true);
if (args is ["--stress-returns", var cli]) return StressChecks.CheckReturns(f, cli);
if (args is ["--stress-bench"]) return StressBench.Run(f);
if (args is ["--stress-bench", "--wrap"]) return StressBench.Run(f, wrap: true);
if (args is ["--stress-bench", "--ref"]) return StressBench.Run(f, stackCallbacks: true);
if (args is ["--stress-bench", "--wrap", "--ref"]) return StressBench.Run(f, wrap: true, stackCallbacks: true);
if (args is ["--stress", "--ref"]) return StressChecks.Run(f, stackCallbacks: true);
if (args is ["--stress", "--ref", "--verify-il", var refTool]) return StressChecks.Run(f, refTool, stackCallbacks: true);
if (args is ["--stress"]) return StressChecks.Run(f);
if (args is ["--stress", "--verify-il", var stressTool]) return StressChecks.Run(f, stressTool);
if (args is ["--verify-il", var tool]) return IlChecks.Verify(f, tool);
bool diagnosticsOnly = args is ["--diagnostics"];
if (!diagnosticsOnly && args.Length != 0) throw new ArgumentException(
    "Expected --scale-bench small|sparse|batch|steady, --scale [--verify-il <tool>], --diagnostics, --public-api, --bench [--json], --stress-returns <cli.dll>, --stress-bench [--wrap] [--ref], --stress [--ref] [--verify-il <tool>], --verify-il <tool>, or no arguments.");
string host = f.Host;
var original = File.ReadAllBytes(host);
string combined = f.Plugin(Sources.Hooks);
string times = f.Plugin(Sources.Double, ", Id = \"times\", Priority = 15");
string plus = f.Plugin(Sources.Plus, ", Id = \"plus\", Priority = 10");

int passed = 0, failed = 0;
void Test(string name, Action action)
{
    try { action(); passed++; Console.WriteLine($"PASS {name}"); }
    catch (Exception e) { failed++; Console.Error.WriteLine($"FAIL {name}: {e}"); }
}

EditorChecks.Register(f, Test);
CompilerChecks.Register(f, Test);
if (diagnosticsOnly)
{
    Console.WriteLine($"{passed} passed, {failed} failed.");
    return failed == 0 ? 0 : 1;
}

void Equal(object expected, object? actual)
{
    if (!expected.Equals(actual)) throw new Exception($"Expected {expected}, received {actual}");
}

void Reject(string code, params string[] mods)
{
    try { MixinWeaver.Weave(host, mods); }
    catch (MixinException ex) { Equal(code, ex.Code); return; }
    throw new Exception($"Expected {code}");
}

void Run(string name, Action<MixinRuntime> check) => Test(name, () =>
{
    using var context = MixinRuntime.Load(host, combined);
    check(context);
});

Test("No mods preserve original bytes", () =>
{
    var raw = MixinWeaver.Weave(host);
    Equal(true, raw.Host.Bytes.Span.SequenceEqual(original));
    using var clean = new MixinRuntime(raw);
    Equal(5, Call(clean, "Compute", 4));
});
Test("A retained callback cannot cancel another handler or a later invocation", () =>
{
    var mod = f.Plugin("""
        private static CallbackInfo<int> saved;
        [Inject("Compute", At.Return, Cancellable = true, Order = 1)]
        public static void Keep(CallbackInfo<int> current) {
            if (saved != null) saved.CancelWith(-99);
            saved = current;
            current.ReturnValue += 2;
        }
        [Inject("Compute", At.Return, Cancellable = true, Order = 2)]
        public static void Finish(CallbackInfo<int> current) {
            saved.CancelWith(-20);
            current.ReturnValue *= 2;
        }
        """);
    using var runtime = MixinRuntime.Load(host, mod);
    Equal(14, Call(runtime, "Compute", 4));
    Equal(16, Call(runtime, "Compute", 5));
});
Run("Head cancellation skips body and Return", r =>
{
    Equal(77, Call(r, "Compute", -1));
    Equal(123, Call(r, "Compute", -2));
});
Run("Head ref mutation and ordered Return chain", r => Equal(42, Call(r, "Compute", 2)));
Run("Return cancellation stops later callbacks", r => Equal(-10, Call(r, "Compute", 1)));
Run("Void cancel skips all later callbacks", r =>
{
    Call(r, "Touch", -3);
    Equal(0, Call(r, "GetCount"));
    Call(r, "Touch", 4);
    Equal(5, Call(r, "GetCount"));
});
Run("Overload selection including empty signature", r =>
{
    Equal(99, Call(r, "Pick", 42));
    Equal("x", Call(r, "Pick", "x"));
    Equal(9, Call(r, "Zero"));
    Equal(8, Call(r, "Zero", 8));
});
Run("All normal exits are transformed exactly once", r =>
{
    Equal(-2, Call(r, "Many", -2));
    Equal(6, Call(r, "Many", 0));
    Equal(84, Call(r, "Many", 2));
});
Run("Normal return runs after finally", r => Equal(9, Call(r, "Guarded", 2)));
Run("Caught exception runs after finally", r => Equal(3, Call(r, "Guarded", 0)));
Run("Escaping exception skips Return", r =>
{
    try { Call(r, "Guarded", 1); }
    catch (ArgumentException) { Equal(1, Call(r, "GetCount")); return; }
    throw new Exception("Expected ArgumentException");
});
Run("Instance receiver, this + parameters", r => Equal(28, Call(r, "Instance", 2)));
Run("Recursion keeps method identity", r => Equal(7, Call(r, "Nested", 3)));
Run("Return receives snapshot after Head", r => Equal(20, Call(r, "Args", 3)));
Run("String result", r => Equal("ABC!", Call(r, "Text", "abc")));
Run("Constructed generic result", r => Equal("3,7", string.Join(',', (List<int>)Call(r, "Values")!)));

Test("Stable plugin order and deterministic output", () =>
{
    var a = MixinWeaver.Weave(host, times, plus);
    var b = MixinWeaver.Weave(host, plus, times);
    Equal(a.Host.Sha256, b.Host.Sha256);
    Equal("times", b.Hooks[0].Id);
    using var c1 = new MixinRuntime(a);
    using var c2 = new MixinRuntime(b);
    Equal(13, Call(c1, "Compute", 4));
    Equal(13, Call(c2, "Compute", 4));
    Equal(false, c1.Host == c2.Host);
});
Test("Ordinal ID tiebreaker", () =>
{
    var last = f.Plugin(Sources.Double, ", Id = \"z\"");
    var first = f.Plugin(Sources.Plus, ", Id = \"a\"");
    using var runtime = MixinRuntime.Load(host, last, first);
    Equal(16, Call(runtime, "Compute", 4));
});
Test("Cannot cancel without permission", () =>
{
    var invalid = f.Plugin("[Inject(\"Compute\", At.Head)] public static void Try(CallbackInfo<int> ci) => ci.Cancel();");
    using var c = MixinRuntime.Load(host, invalid);
    try { Call(c, "Compute", 1); }
    catch (InvalidOperationException) { return; }
    throw new Exception("Cancellation was not rejected");
});
Test("Double weaving is rejected", () =>
{
    var first = MixinWeaver.Weave(host, plus);
    var path = Path.Combine(Path.GetDirectoryName(host)!, "Woven.dll");
    File.WriteAllBytes(path, first.Host.Bytes.Span);
    try { MixinWeaver.Weave(path, times); }
    catch (MixinException e) { Equal("AM105", e.Code); return; }
    throw new Exception("Double weaving was not rejected");
});
Test("Duplicate DLL", () => Reject("AM102", plus, plus));
Test("Duplicate mixin ID", () => Reject("AM111", plus, f.Plugin(Sources.Double, ", Id = \"plus\"")));
Test("Missing target invalidates the batch", () => Reject("AM120", times, f.Plugin(Sources.Plus.Replace("Compute", "Unknown"))));
Test("Ambiguous overload", () => Reject("AM120", f.Plugin(Sources.Double.Replace("Compute", "Pick"))));
Test("No Return site", () => Reject("AM122", f.Plugin(Sources.Double.Replace("Compute", "Fail"))));
Test("Generic method refused", () => Reject("AM121", f.Plugin(Sources.Double.Replace("Compute", "Unsupported"))));
Test("Ref target refused", () => Reject("AM121", f.Plugin(Sources.Double.Replace("Compute", "Take"))));
Test("Receiver on static target refused", () => Reject("AM123", f.Plugin(Sources.Double.Replace("At.Return", "At.Return, CaptureInstance = true"))));
Test("Bad callback result type", () => Reject("AM125", f.Plugin(Sources.Double.Replace("<int>", "<long>"))));
Test("No ref mutation on Return", () => Reject("AM127", f.Plugin(Sources.Double.Replace("Twice(", "Twice(ref int n, "))));
Test("Callback protection and host unchanged", () => Equal(true, File.ReadAllBytes(host).SequenceEqual(original)));

Test("Generator handles distinct namespaces and equal simple names", () => f.Generate("""
    [GenerateMixin] public class ValueMixin { private int _v = 17; public int Value => _v; }
    namespace A { [AddMixin(typeof(ValueMixin))] public partial class Policy {} }
    namespace B { [AddMixin(typeof(ValueMixin))] public partial class Policy {} }
    public class Check { public static int Run() => new A.Policy().Value + new B.Policy().Value; }
    """));
Test("Generator multiple source types", () => f.Generate("""
    [GenerateMixin] public class Left { public int L() => 12; }
    [GenerateMixin] public class Right { public int R => 22; }
    [AddMixin(typeof(Left), typeof(Right))] public partial class Both {}
    public class Check { public static int Run() => new Both().L() + new Both().R; }
    """));
Test("Generator rejects non-partial target", () => f.Generate("""
    [GenerateMixin] public class Source { public int X; }
    [AddMixin(typeof(Source))] public class Bad {}
    """, "ASG001"));
Test("Generator detects member collision", () => f.Generate("""
    [GenerateMixin] public class Source { public int X; }
    [AddMixin(typeof(Source))] public partial class Bad { public int X; }
    """, "ASG002"));
Test("Analyzer catches instance handler", () => f.Analyzer("ASA001", Sources.Double.Replace("static void", "void")));
Test("Analyzer catches callback type", () => f.Analyzer("ASA002", Sources.Double.Replace("<int>", "<long>")));
Test("Analyzer catches ambiguous overload", () => f.Analyzer("ASA003", Sources.Double.Replace("Compute", "Pick")));
Test("Analyzer catches arguments", () => f.Analyzer("ASA004", Sources.Double.Replace("Twice(", "Twice(string n, ")));

Test("Direct return transform composes by priority", () =>
{
    var direct = f.Plugin("[ModifyReturnValue(\"Compute\")] public static int Double(int value) => value * 2;",
        ", Priority = 5");
    using var r = MixinRuntime.Load(host, direct, plus);
    Equal(16, Call(r, "Compute", 4));
});
Test("Reject bad direct transform", () => Reject("AM128",
    f.Plugin("[ModifyReturnValue(\"Compute\")] public static int Wrong(long value) => 4;")));
Test("Optional direct transforms check all declared target inputs even when missing", () =>
{
    const string rule = """
        [ModifyReturnValue("Absent", Require = 0, ParameterTypes = new[] { typeof(string) })]
        public static int Cost(int price, string id) => price;
        """;
    Equal(0, MixinWeaver.Weave(host, f.Plugin(rule)).Hooks.Count);
    Reject("AM128", f.Plugin(rule.Replace("string id", "int id")));
    Reject("AM128", f.Plugin(rule.Replace("string id", "ref string id")));
});
Test("Direct return transforms see the post-Head snapshot and the current chained value", () =>
{
    const string rules = """
        [Inject("Args", At.Head)] public static void Increase(ref int n, CallbackRef<int> c) => n++;
        [ModifyReturnValue("Args", Order = -1)] public static int First(int value) => value + 10;
        [ModifyReturnValue("Args")] public static int Next(int value, int n) => value + n;
        [Inject("Args", At.Return, Order = 1)] public static void Last(int n, CallbackInfo<int> c) => c.ReturnValue += n;
        """;
    f.Analyzer(null, rules);
    var woven = MixinWeaver.Weave(host, f.Plugin(rules));
    var plan = woven.Snapshot();
    Equal(AuditStatus.Ready, plan.CompareTo(PlanSnapshot.Parse(plan.ToJson())).Status);
    using var runtime = new MixinRuntime(woven);
    Equal(35, Call(runtime, "Args", 4)); // (4 + 1) * 3 + 10 + 5 + 5
    var index = Array.FindIndex(plan.Hooks, x => x.Handler.Contains("::Next("));
    var hook = plan.Hooks[index];
    plan.Hooks[index] = hook with { Handler = hook.Handler.Replace(",System.Int32)", ",System.String)") };
    try { PlanSnapshot.Parse(plan.ToJson()); }
    catch (MixinException ex) when (ex.Code == "AM160") { return; }
    throw new Exception("Accepted invalid return transform arguments");
});
Test("Direct result and target inputs keep declaration order across branches and cancellation", () =>
{
    const string rules = """
        [ModifyReturnValue("Scale")] public static int Cost(int price, int units, int rate) => price + units * 10 + rate;
        [Inject("Many", At.Head, Cancellable=true)] public static void Skip(int n, CallbackInfo<int> c) {
            if (n == 11) c.CancelWith(70);
        }
        [ModifyReturnValue("Many")] public static int Change(int price, int n) => price - n;
        [ModifyReturnValue("Unsupported", GenericArguments = new[] { typeof(string) })]
        public static string Closed(string current, string original) => current + original;
        """;
    f.Analyzer(null, rules);
    using var runtime = MixinRuntime.Load(host, f.Plugin(rules));
    Equal(29, Call(runtime, "Scale", 2, 3));
    Equal(2, Call(runtime, "Many", -3));
    Equal(3, Call(runtime, "Many", 0));
    Equal(40, Call(runtime, "Many", 2));
    Equal(70, Call(runtime, "Many", 11));
    Equal("xx", runtime.Host.GetType("Model")!.GetMethod("Unsupported")!.MakeGenericMethod(typeof(string)).Invoke(null, ["x"]));
});
Test("Read-only instance field accessor and private invoker", () => f.Generate("""
    public sealed class Box
    {
        private readonly int _count = 10;
        private int Scale(int n) => _count * 2 + n;
    }
    public static partial class Access
    {
        [Accessor("_count")] public static partial int Count(Box box);
        [Invoker("Scale")] public static partial int Multiply(Box box, int n);
    }
    public class Check
    {
        public static int Run()
        {
            var box = new Box();
            return Access.Count(box) + Access.Multiply(box, 4);
        }
    }
    """));
Test("Reject accessor with extra arguments", () => f.Generate("""
    public static partial class Access
    {
        [Accessor("_count")] public static partial int Count(object box, int n);
    }
    """, "ASG003"));
Test("Published API matches the reviewed contract, weaver and runtime signatures", PublicApi.Verify);
SiteChecks.Register(f, Test);
AuditChecks.Register(f, Test);
IlChecks.Register(f, Test);
DependencyChecks.Register(f, Test);
AdvancedSiteChecks.Register(f, Test);
OperationChecks.Register(f, Test);
MemberChecks.Register(f, Test);
MemberResolutionChecks.Register(f, Test);
TypedOperationChecks.Register(f, Test);
RefmapChecks.Register(f, Test);
EnvironmentChecks.Register(f, Test);
MultiTargetChecks.Register(f, Test);
NamedSliceChecks.Register(f, Test);
InvokeCancellationChecks.Register(f, Test);
OptionalMixinChecks.Register(f, Test);
StringArgumentChecks.Register(f, Test);
InterfaceChecks.Register(f, Test);
OverwriteChecks.Register(f, Test);
LifecycleChecks.Register(f, Test);
SelectionChecks.Register(f, Test);
CaptureChecks.Register(f, Test);
ShareChecks.Register(f, Test);
SurrogateChecks.Register(f, Test);
NamedLocalChecks.Register(f, Test);
DeepChecks.Register(f, Test);
CallbackRefChecks.Register(f, Test);
ProfileChecks.Register(f, Test);
InjectionPointChecks.Register(f, Test);
AdvancedPointChecks.Register(f, Test);
UpgradeChecks.Register(f, Test);
GenericChecks.Register(f, Test);
ScaleChecks.Register(f, Test);
ReadinessChecks.Register(f, Test);
SignatureChecks.Register(f, Test);
ExpressionChecks.Register(f, Test);
ContextChecks.Register(f, Test);
ValueExpressionChecks.Register(f, Test);
ExpressionOperationChecks.Register(f, Test);
AutoMergeChecks.Register(f, Test);
AdvancedMemberChecks.Register(f, Test);
AssociatedChecks.Register(f, Test);
ContractChecks.Register(f, Test);
StressChecks.Register(f, Test);
Console.WriteLine($"{passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
