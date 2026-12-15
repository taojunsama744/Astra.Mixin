using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static partial class OperationChecks
{
    private const string Host = """
        using System;
        public interface IRate { int Apply(int n, int k); }
        public class Rate : IRate {
            public int Bias = 2;
            protected int Fee;
            protected virtual void Charge(int n) { Fee += n; }
            public virtual int Apply(int n, int k) {
                Model.Trace += "C";
                if (n < 0) throw new InvalidOperationException("negative");
                return n * k + Bias;
            }
            public void Save(int n) { Model.Trace += "V"; Bias = n; }
        }
        public sealed class Special : Rate {
            public override int Apply(int n, int k) => 100 + base.Apply(n,k);
        }
        public class Model : Rate {
            public static string Trace = "";
            public static string Log() => Trace;
            public static int Field;
            public static Rate Make() { Trace += "M"; return new Special(); }
            public static int Arg(int n) { Trace += "A"; return n; }
            public static int Work(int n) => 7 + Make().Apply(Arg(n), 3);
            public static int Interface(int n) => ((IRate)Make()).Apply(n, 2);
            public int BaseCall(int n) => base.Apply(n, 3);
            public int Pay(int n) { Charge(n); return Fee; }
            private int Inner(int n) => n + 7;
            public int Self(int n) => Inner(n);
            public static int Guard(int n) {
                Rate r = n == 0 ? null : Make();
                try { return r.Apply(Arg(n), 3); }
                catch(NullReferenceException) { Trace += "N"; return -1; }
                catch(InvalidOperationException) { Trace += "E"; return -2; }
                finally { Trace += "F"; }
            }
            public static int Save(int n) { var r = Make(); r.Save(n); return r.Bias; }
            public static Rate Destination = new Rate();
            public static int Deliver(int n) {
                var r = n == 0 ? null : Make();
                try {
                    r.Save(Arg(n));
                    Trace += "S";
                    return r.Bias * 100 + Destination.Bias;
                } catch (NullReferenceException) { Trace += "N"; return -1; }
                catch (InvalidOperationException) { Trace += "E"; return -2; }
                finally { Trace += "F"; }
            }
            public static int Assign(int n) {
                var r = Make();
                r.Bias = Arg(n);
                return 10 + r.Bias;
            }
            public static void Give(string id, int amount) { Trace += id; Field += amount; }
            public static int Reward(int amount) {
                Give("apple", Arg(amount));
                Give("pear", Arg(amount));
                Close();
                return Field;
            }
            public static int Twice(int n) => n * 2;
            public static int Static(int n) => Twice(n);
            public static int Alt(int n) => 3 + Twice(n == 0 ? 2 : 5);
            public static void Open() { Trace += "["; }
            public static void Close() { Trace += "]"; }
            public static int Batch(int n) {
                int x = Twice(n);
                Open();
                x += Twice(n+1);
                x += Twice(n+2);
                Close();
                return x;
            }
            public static int Fields(int n) { Field = n; return Field + Field; }
            public static int Local(int n) {
                int x;
                try { x = n + 1; } finally { Trace += "F"; }
                return x * 10 + x;
            }
            public static int Fetch() => 11;
            public static int NoArgs(int n) { Open(); return n + Fetch(); }
            public static string Label(string s) => s + "!";
            public static int Text(int n) => Label("a").Length + n;
        }
        """;

    private const string Outer = """
        [WrapOperation("Work", typeof(Rate), "Apply", Order=-10)]
        public static int Outer(Rate r, int n, int k, Func<Rate,int,int,int> next) {
            Model.Trace += "X";
            int result = next(r, n+1, k);
            Model.Trace += "x";
            return result * 2;
        }
        """;
    private const string Inner = """
        [WrapOperation("Work", typeof(Rate), "Apply")]
        public static int Inner(Rate r, int n, int k, Func<Rate,int,int,int> next) {
            Model.Trace += "Y";
            int result = next(r, n, k);
            Model.Trace += "y";
            return result + 4;
        }
        """;
    private const string Surround = """
        [Inject("Work", At.Invoke, Owner=typeof(Rate), Member="Apply")]
        public static void Before() => Model.Trace += "B";
        [ModifyArg("Work", typeof(Rate), "Apply", 0)]
        public static int Bump(int n) { Model.Trace += "P"; return n+1; }
        [ModifyExpressionValue("Work", typeof(Rate), "Apply")]
        public static int Transform(int n) { Model.Trace += "T"; return n-3; }
        [Inject("Work", At.Invoke, Owner=typeof(Rate), Member="Apply", Shift=Shift.After)]
        public static void After() => Model.Trace += "D";
        """;
    private const string Redirect = """
        [Redirect("Work", typeof(Rate), "Apply")]
        public static int Price(Rate r, int n, int k) { Model.Trace += "R"; return n*k; }
        """;
    private const string Action = """
        [WrapOperation("Save", typeof(Rate), "Save")]
        public static void Write(Rate r, int n, Action<Rate,int> next) {
            Model.Trace += "W"; next(r, n+3); Model.Trace += "w";
        }
        """;
    private const string Static = """
        [WrapOperation("Static", typeof(Model), "Twice")]
        public static int Change(int n, Func<int,int> next) => next(n+1) + 3;
        """;
    private const string NoArgs = """
        [WrapOperation("NoArgs", typeof(Model), "Open")]
        public static void Start(Action next) { next(); next(); }
        [WrapOperation("NoArgs", typeof(Model), "Fetch")]
        public static int Fetch(Func<int> next) => next()*2;
        """;
    private const string Interface = """
        [WrapOperation("Interface", typeof(IRate), "Apply")]
        public static int Use(IRate r, int n, int k, Func<IRate,int,int,int> next) => next(r,n,k)*2;
        """;
    private const string Self = """
        [WrapOperation("Self", typeof(Model), "Inner")]
        public static int Direct(Model m, int n, Func<Model,int,int> next) => next(m,n)+2;
        """;
    private const string Field = """
        [ModifyExpressionValue("Save", typeof(Rate), "Bias", Kind=At.Field)]
        public static int Read(int n) => n*3;
        """;
    private const string Store = """
        [ModifyVariable("Local", 0, LocalAccess.Store)]
        public static int Set(int n) => n+2;
        """;
    private const string Load = """
        [ModifyVariable("Local", 0, LocalAccess.Load, Require=2, Ordinal=0)]
        public static int Get(int n) => n*3;
        """;
    private const string Sliced = """
        [Slice(FromOwner=typeof(Model), From="Open", ToOwner=typeof(Model), To="Close")]
        [WrapOperation("Batch", typeof(Model), "Twice", Require=2, Ordinal=1)]
        public static int Wrap(int n, Func<int,int> next) => next(n+10);
        """;

    private sealed class World(Fixture fixture, string folder)
    {
        private int _index;
        public string Path { get; } = fixture.Component(folder, "OperationHost", Host);
        public string Plugin(string body, int priority = 0, string? id = null)
        {
            string name = $"OpMod{_index++:D3}";
            return fixture.Component(folder, name, $$"""
                using System;
                using Astra.Mixin;
                [Mixin(typeof(Model), Id="{{id ?? name}}", Priority={{priority}})]
                public static class Rules { {{body}} }
                """, Path);
        }

        public WeaveResult Plan(params string[] parts) =>
            MixinWeaver.Weave(Path, parts.Select(code => Plugin(code)).ToArray());

        public void Expect(string method, int input, int expected, string trace, params string[] parts) =>
            Check(Plan(parts), method, input, expected, trace);

        public void Reject(string code, params string[] parts)
        {
            try { Plan(parts); }
            catch (MixinException e) when (e.Code == code) { return; }
            throw new Exception($"Expected {code}");
        }
    }

    private static void Check(WeaveResult plan, string method, int input, int expected, string trace)
    {
        using var runtime = new MixinRuntime(plan);
        var result = Fixture.Call(runtime, method, input);
        var actual = Fixture.Call(runtime, "Log");
        if (!Equals(result, expected) || !Equals(actual, trace))
            throw new Exception($"Expected {expected}/{trace}, got {result}/{actual}");
    }

    public static WeaveResult ForVerification(Fixture f) =>
        new World(f, "operation-verification").Plan(Inner, Outer, Surround, Action, Static, NoArgs, Interface, Self,
            Inner.Replace("Work", "Guard"), Field, Store, Load, Sliced, Static.Replace("Static", "Alt"),
            ConditionChain, MoveReceiver, FieldCondition, RewardCondition, FieldReceiver);

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var w = new World(f, "operations");
        Validate(w, f, test);
        Conditions(w, f, test);
        Composition(w, test);
        test("Two wrappers nest outside a virtual call with observers and transforms", () =>
            w.Expect("Work", 4, 252, "MABPXYCyxTD", Inner, Outer, Surround));
        test("One redirect is the shared terminal of the wrapper chain", () =>
            w.Expect("Work", 4, 48, "MABPXYRyxTD", Surround, Outer, Inner, Redirect));
        test("Wrap a static call", () => w.Expect("Static", 4, 13, "", Static));
        test("Wrap an interface call", () => w.Expect("Interface", 4, 220, "MC", Interface));
        test("Wrap a private nonvirtual instance call", () => w.Expect("Self", 4, 13, "", Self));
        test("Void Action wrapper and field expression transform", () => w.Expect("Save", 4, 21, "MWVw", Action, Field));
        test("Parameterless Action and Func wrappers", () => w.Expect("NoArgs", 3, 25, "[[", NoArgs));
        test("A branch target keeps the surrounding stack", () =>
            w.Expect("Alt", 0, 12, "", Static.Replace("Static", "Alt")));
        test("Slice and ordinal target just the last in-range call", () =>
            w.Expect("Batch", 4, 50, "[]", Sliced));
        test("Store transform runs before the original assignment", () =>
            w.Expect("Local", 4, 77, "F", Store));
        test("Load transform only changes the selected use", () =>
            w.Expect("Local", 4, 155, "F", Load));
        test("Local load and store changes compose across finally", () =>
            w.Expect("Local", 4, 217, "F", Load, Store));
        test("Callvirt preserves null failure before wrapper dispatch", () =>
            w.Expect("Guard", 0, -1, "ANF", Inner.Replace("Work", "Guard")));
        test("Wrapped exception reaches the original catch and finally", () =>
            w.Expect("Guard", -1, -2, "MAYCEF", Inner.Replace("Work", "Guard")));
    }
}
