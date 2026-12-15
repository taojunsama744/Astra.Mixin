using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class InvokeCancellationChecks
{
    private const string Host = """
        using System;
        public class Model
        {
            public static int Trace;
            public static int Read() => Trace;
            public static int Argument(int n) { Trace = 1; return n; }
            public static int Pick(int n) { Trace = Trace * 10 + 2; return n * 2; }
            public static void Finish() => Trace = Trace * 10 + 3;
            public static void Record() => Trace = Trace * 10 + 4;
            public int Harvest(int n)
            {
                try
                {
                    try { return 100 + Pick(Argument(n)); }
                    finally { Finish(); }
                }
                finally { Record(); }
            }
            public static string Describe(int n) => (10 + Pick(Argument(n))).ToString();
            public static void Store(int n) { Pick(Argument(n)); Finish(); }
            public static int Recover(int n)
            {
                try { throw new InvalidOperationException(); }
                catch (InvalidOperationException) { return Pick(Argument(n)); }
            }
            public static bool Filter() => true;
            public static int Guard()
            {
                try { throw new Exception(); }
                catch (Exception) when (Filter()) { return 1; }
            }
            public static int Two(int n) => Pick(Argument(n)) + Pick(n + 1);
            public static int Saved(int n)
            {
                int original = Argument(n);
                return Pick(n) + original;
            }
        }
        """;

    private const string Rules = """
        [Inject("Harvest", At.Invoke, Owner=typeof(Model), Member="Pick", Cancellable=true,
            Id="bag.full", CaptureInstance=true, Order=1)]
        public static void Before(Model self, int n, CallbackInfo<int> ci)
        {
            if (self == null || ci.Point != At.Invoke || ci.Id != "bag.full" || !ci.Cancellable || ci.ReturnValue != 0)
                throw new Exception("callback metadata");
            if (n == 0) ci.CancelWith(17);
            if (n < 0) throw new ArgumentException();
        }
        [Inject("Harvest", At.Invoke, Owner=typeof(Model), Member="Pick", Order=2)]
        public static void Later() => Model.Trace = Model.Trace * 10 + 5;
        [Inject("Harvest", At.Return)]
        public static void Complete(CallbackInfo<int> ci) => ci.ReturnValue++;

        [Inject("Describe", At.Invoke, Owner=typeof(Model), Member="Pick", Shift=Shift.After, Cancellable=true)]
        public static void After(int n, CallbackRef<string> ci)
        {
            if (ci.Point != At.Invoke || ci.Id != "Describe" || ci.ReturnValue != null) throw new Exception();
            if (n == 0) ci.ReturnValue = "full";
        }
        [Inject("Store", At.Invoke, Owner=typeof(Model), Member="Pick", Cancellable=true)]
        public static void Stop(int n, CallbackRef ci) { if (n == 0) ci.Cancel(); }
        [Inject("Recover", At.Invoke, Owner=typeof(Model), Member="Pick", Cancellable=true)]
        public static void Catch(CallbackInfo<int> ci) => ci.ReturnValue = 41;
        [Inject("Two", At.Invoke, Owner=typeof(Model), Member="Pick", AtOrdinal=1, Cancellable=true, Require=2)]
        [AlsoAt(At.Invoke, Owner=typeof(Model), Member="Argument", AtOrdinal=0)]
        public static void Select(CallbackRef<int> ci)
        {
            if (Model.Trace == 12) ci.CancelWith(91);
        }
        [Inject("Saved", At.Invoke, Owner=typeof(Model), Member="Pick", Cancellable=true)]
        public static void Local([LocalCapture(0)] int value, CallbackInfo<int> ci) => ci.CancelWith(value + 1);
        """;

    private static string Plugin(Fixture f, string host, string rules) =>
        f.Component("call-control", "Basket", $$"""
            using System;
            using Astra.Mixin;
            [Mixin(typeof(Model), Id="orchard.bag")]
            public static class Patch { {{rules}} }
            """, host);

    internal static WeaveResult ForVerification(Fixture f)
    {
        string host = f.Revision(Host);
        return MixinWeaver.Weave(host, Plugin(f, host, Rules));
    }

    internal static void Register(Fixture f, Action<string, Action> test)
    {
        string host = f.Revision(Host);
        var plan = new Lazy<WeaveResult>(() => MixinWeaver.Weave(host, Plugin(f, host, Rules)));
        static void Equal(object expected, object? value)
        {
            if (!Equals(expected, value)) throw new Exception($"Expected {expected}, got {value}");
        }
        void Check(string name, string method, int n, object? result, int trace) => test(name, () =>
        {
            using var runtime = new MixinRuntime(plan.Value);
            var actual = Call(runtime, method, n);
            if (!Equals(result, actual)) throw new Exception($"Expected {result}, got {actual}");
            Equal(trace, Call(runtime, "Read"));
        });
        Check("Invoke Before skips the callee, later observers and Return but runs both finally blocks",
            "Harvest", 0, 17, 134);
        Check("Invoke non-cancellation preserves a pending operand, ordered callbacks and typed Return",
            "Harvest", 3, 107, 15234);
        Check("Invoke After preserves side effects and can return a different enclosing type", "Describe", 0, "full", 12);
        Check("Invoke After continues the enclosing expression normally", "Describe", 4, "18", 12);
        Check("A void method can cancel before a value-producing call", "Store", 0, null, 1);
        Check("A void method can also continue after a cancellable hook", "Store", 2, null, 123);
        Check("A catch block can return from a selected call", "Recover", 1, 41, 1);
        Check("A cancellable union selects only the second Pick with a pending left operand", "Two", 7, 91, 12);
        Check("A cancellation callback follows the captured locals", "Saved", 9, 10, 1);
        test("Throwing inside a call hook still unwinds nested finally blocks", () =>
        {
            using var runtime = new MixinRuntime(plan.Value);
            try { Call(runtime, "Harvest", -1); }
            catch (ArgumentException) { Equal(134, Call(runtime, "Read")); return; }
            throw new Exception("Expected ArgumentException");
        });
        test("Compiler and saved plans recognize cancellable Invoke and reject changed callback metadata", () =>
        {
            f.Analyzer(null, Rules, hostPath: host);
            var saved = PlanSnapshot.Parse(plan.Value.Snapshot().ToJson());
            Equal(AuditStatus.Ready, plan.Value.Snapshot().CompareTo(saved).Status);
            int index = Array.FindIndex(saved.Hooks, h => h.CallbackId == "bag.full");
            saved.Hooks[index] = saved.Hooks[index] with { Cancellable = false };
            try { PlanSnapshot.Parse(saved.ToJson()); }
            catch (MixinException e) when (e.Code == "AM160") { return; }
            throw new Exception("Accepted altered cancellation flag");
        });

        const string Valid = """
            [Inject("Harvest", At.Invoke, Owner=typeof(Model), Member="Pick", Cancellable=true)]
            public static void Stop(CallbackInfo<int> ci) {}
            """;
        foreach (var (reason, code, checkCompiler) in new[] {
            ("wrong enclosing result", Valid.Replace("Info<int>", "Info<string>"), true),
            ("callback missing", Valid.Replace("CallbackInfo<int> ci", ""), true),
            ("mixed operation", "[AlsoAt(At.Constant)]" + Valid, true),
            ("finally", Valid.Replace("Pick", "Finish"), false),
            ("filter", Valid.Replace("Harvest", "Guard").Replace("Pick", "Filter"), false)
        })
            test("Reject unsafe Invoke cancellation: " + reason, () =>
            {
                if (checkCompiler) f.Analyzer("ASA006", code, hostPath: host);
                try { MixinWeaver.Weave(host, Plugin(f, host, code)); }
                catch (MixinException e) when (e.Code == "AM136") { return; }
                throw new Exception("Expected AM136");
            });
    }
}
