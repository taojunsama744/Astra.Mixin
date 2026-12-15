using System.Reflection;
using System.Text.Json.Nodes;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class OverwriteChecks
{
    private const string Host = """
        public class Fare
        {
            private int fee = 3;
            private int Core(int n) => n + 1;
            public int Get(int n) => Core(n);
            public virtual int Quote(int n) => n * 2;
            public int Quote(string name) => 10;
            public static int Discount(int n) => n - 1;
            public int Fee => fee;
            public int Guarded(int n) { try { return n; } finally { fee += 100; } }
        }
        public class Express : Fare
        {
            public override int Quote(int n) => base.Quote(n) + 100;
        }
        """;

    private const string Body = """
        [Shadow] private int fee;
        [Unique] private int count;
        [Unique] private int Price(int n) => n * fee + ++count;
        [Overwrite("Quote")] private int Replace(int n) => Price(n);
        [Overwrite] private int Core(int n) => n + 10;
        [Overwrite] private static int Discount(int n) => n <= 1 ? 1 : n * Discount(n - 1);
        [Overwrite] private int Guarded(int n)
        {
            try {
                if (n < 0) throw new ArgumentException();
                return Price(n);
            } catch (ArgumentException) when (n == -1) { return -10; }
            finally { fee++; }
        }
        """;
    private static string Mod(Fixture f, string host, string name, string methods, int priority = 0) =>
        f.Component("replacements", name, $$"""
            using System;
            using Astra.Mixin;
            [Mixin(typeof(Fare), Id="{{name}}", Priority={{priority}})]
            public class Patch { {{methods}} }
            """, host);

    public static WeaveResult ForVerification(Fixture f)
    {
        var host = f.Component("overwrite-il", "Travel", Host);
        return MixinWeaver.Weave(host, Mod(f, host, "PriceIL", Body));
    }

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception(reason);
    }

    private static int Run(object value, string name, object arg) =>
        (int)value.GetType().GetMethod(name, [arg.GetType()])!.Invoke(value, [arg])!;

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MixinException ex) when (ex.Code == code) { return; }
        throw new Exception("Expected " + code);
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var host = f.Component("replacements", "Travel", Host);
        var before = File.ReadAllBytes(host);
        var price = Mod(f, host, "FareRule", Body);
        test("Overwrite replaces only matching signatures and keeps existing private callers", () =>
        {
            var result = MixinWeaver.Weave(host, price);
            var snapshot = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Check(snapshot.Hooks.Length == 0 && snapshot.Members.Count(m => m.Kind == MemberKind.Overwrite &&
                m.BodySha256?.Length == 64 && m.TargetMethod != null) == 4, "replacement map");
            using var runtime = new MixinRuntime(result);
            var fare = Activator.CreateInstance(runtime.Host.GetType("Fare")!)!;
            Check(Run(fare, "Quote", 2) == 7 && Run(fare, "Quote", 2) == 8, "stateful overwrite");
            Check(Run(fare, "Get", 4) == 14 && Run(fare, "Quote", "x") == 10, "wrong overload or private target");
            Check(Run(fare, "Discount", 5) == 120, "recursive call escaped the merged body");
            Check(fare.GetType().GetMethod("Core", BindingFlags.Instance | BindingFlags.NonPublic)!.IsPrivate,
                "lost private visibility");
            Check(before.SequenceEqual(File.ReadAllBytes(host)), "host changed");
        });
        test("Virtual dispatch and derived base calls survive replacement", () =>
        {
            using var runtime = MixinRuntime.Load(host, price);
            var express = Activator.CreateInstance(runtime.Host.GetType("Express")!)!;
            var quote = runtime.Host.GetType("Fare")!.GetMethod("Quote", [typeof(int)])!;
            Check(quote.IsVirtual && quote.IsPublic && Equals(quote.Invoke(express, [2]), 107), "virtual slot changed");
        });
        test("Old exception regions disappear and new exception filters and finally execute", () =>
        {
            using var runtime = MixinRuntime.Load(host, price);
            var fare = Activator.CreateInstance(runtime.Host.GetType("Fare")!)!;
            Check(Run(fare, "Guarded", 2) == 7 && Run(fare, "Guarded", -1) == -10, "replacement catch");
            try { Run(fare, "Guarded", -2); throw new Exception("exception should propagate"); }
            catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException) { }
            Check(Equals(fare.GetType().GetProperty("Fee")!.GetValue(fare), 6), "old finally executed");
        });
        test("Original method fingerprint change requests review even when fully replaced", () =>
        {
            var baseline = MixinWeaver.Weave(host, price).Snapshot();
            var revised = f.Component("upgrade-fares", "Travel", Host.Replace("n * 2", "n * 3"));
            var check = MixinWeaver.Audit(new(revised, [price], []), baseline);
            Check(check.Status == AuditStatus.Review && check.Findings.Any(i => i.Code == "AM176" &&
                i.Handler!.Contains("Replace") && i.Before != i.After), "missed overwritten method drift");
        });
        test("A member template may add an interface and replace a separate method", () =>
        {
            var plugin = f.Component("replacements", "Meter", """
                using Astra.Mixin;
                public interface IMeter { int Value { get; } }
                [Mixin(typeof(Fare)), MixinInterface]
                public class Meter : IMeter
                {
                    [Unique] int total;
                    public int Value => total;
                    [Overwrite("Quote")] private int Charge(int n) => total += 3 * n;
                }
                """, host);
            var result = MixinWeaver.Weave(host, plugin);
            Check(result.Snapshot().CompareTo(PlanSnapshot.Parse(result.Snapshot().ToJson())).Status == AuditStatus.Ready,
                "combined plan");
            using var runtime = new MixinRuntime(result);
            var fare = Activator.CreateInstance(runtime.Host.GetType("Fare")!)!;
            Check(Run(fare, "Quote", 2) == 6 &&
                Equals(fare.GetType().GetInterface("IMeter")!.GetProperty("Value")!.GetValue(fare), 6), "combined state");
        });
        test("Two Overwrites report both owners regardless of priority and order", () =>
        {
            var competitor = Mod(f, host, "Competitor", "[Overwrite] int Quote(int n) => n;", 999);
            Reject("AM184", () => MixinWeaver.Weave(host, competitor, price));
            var left = MixinWeaver.Audit(new(host, [price, competitor], []));
            var right = MixinWeaver.Audit(new(host, [competitor, price], []));
            var error = left.Findings.Single();
            Check(left.Status == AuditStatus.Blocked && left.ToJson() == right.ToJson() &&
                error.Code == "AM184" && error.Message.Contains("FareRule") && error.Message.Contains("Competitor") &&
                error.Target!.Contains("::Quote(System.Int32)"), "incomplete conflict");
        });
        string Rule(string name, int order, string expression, int priority = 0) =>
            Mod(f, host, name, $$"""
                [Inject("Discount", At.Return, Order = {{order}})]
                public static void Apply(CallbackInfo<int> result) => result.ReturnValue {{expression}};
                """, priority);
        var half = Rule("Half", 0, "/= 2");
        var fee = Rule("Fee", 100, "+= 60");
        int Total(params string[] mods)
        {
            using var runtime = MixinRuntime.Load(host, mods);
            var calculate = runtime.Host.GetType("Fare")!.GetMethod("Discount")!.CreateDelegate<Func<int, int>>();
            return calculate(301);
        }
        test("Two return callbacks consume the previous price exactly once", () =>
            Check(Total(half, fee) == 210 && Total(fee, half) == 210, "DLL order changed the price"));
        test("Lower Order can put a fixed fee before a percentage discount", () =>
            Check(Total(half, Rule("Early", -100, "+= 60")) == 180, "incorrect order"));
        test("Higher Priority takes precedence over numeric Order", () =>
            Check(Total(half, Rule("PriorityFee", 100, "+= 60", 1)) == 180, "incorrect priority"));
        test("A cancelling price handler prevents later adjustments", () =>
        {
            var fixedPrice = Mod(f, host, "StopPrice", """
                [Inject("Discount", At.Return, Cancellable = true, CancelOnSet = true, Order = -1)]
                public static void Stop(CallbackInfo<int> result) => result.ReturnValue = 129;
                """);
            Check(Total(fee, fixedPrice, half) == 129, "cancellation ignored");
        });
        test("An exclusive price conflict identifies both binaries and handlers before emission", () =>
        {
            try { MixinWeaver.Weave(host, half, price); }
            catch (MixinException e) when (e.Code == "AM184")
            {
                foreach (string part in new[] { "FareRule.dll", "Half.dll", "::Apply", "::Discount", "WrapMethod" })
                    Check(e.Message.Contains(part), e.Message);
                Check(before.SequenceEqual(File.ReadAllBytes(host)) && Total(half) == 150, "retry failed");
                return;
            }
            throw new Exception("Expected AM184");
        });
        test("An independent overload hook does not conflict with Overwrite", () =>
        {
            var plugin = Mod(f, host, "OtherOverload", """
                [ModifyReturnValue("Quote", ParameterTypes = new[] { typeof(string) })]
                public static int Extra(int n) => n + 2;
                """);
            using var runtime = MixinRuntime.Load(host, price, plugin);
            var fare = Activator.CreateInstance(runtime.Host.GetType("Fare")!)!;
            Check(Run(fare, "Quote", "x") == 12 && Run(fare, "Quote", 3) == 10, "overload conflict");
        });
        test("Head, Return and instruction patch cannot be orphaned by replacing their method", () =>
        {
            var competing = Mod(f, host, "ExistingHooks", """
                [Inject("Discount", At.Head)] public static void Head(CallbackInfo<int> info) {}
                [ModifyReturnValue("Core")] public static int Post(int n) => n + 1;
                [ModifyConstant("Quote", 2, ParameterTypes = new[] { typeof(int) })]
                public static int Change(int n) => 3;
                """);
            var report = MixinWeaver.Audit(new(host, [price, competing], []));
            Check(report.Status == AuditStatus.Blocked && report.Findings.Count(i => i.Code == "AM184") == 3,
                "some conflicts lost");
            Reject("AM184", () => MixinWeaver.Weave(host, price, competing));
        });
        test("Modified baseline cannot omit the original method hash", () =>
        {
            var json = JsonNode.Parse(MixinWeaver.Weave(host, price).Snapshot().ToJson())!;
            var entry = json["Members"]!.AsArray().First(m => (string?)m!["Kind"] == "Overwrite")!;
            entry["BodySha256"] = null;
            Reject("AM160", () => PlanSnapshot.Parse(json.ToJsonString()));
        });
        int index = 0;
        void Bad(string name, string code, string methods)
        {
            string id = $"BadReplacement{index++}";
            test(name, () => Reject(code, () => MixinWeaver.Weave(host, Mod(f, host, id, methods))));
        }
        Bad("Missing overwrite target", "AM183", "[Overwrite] int Missing(int n) => n;");
        Bad("Static mismatch in overwrite", "AM183", "[Overwrite] static int Core(int n) => n;");
        Bad("Wrong return type in overwrite", "AM183", "[Overwrite] long Get(int n) => n;");
        Bad("Wrong parameter type in overwrite", "AM183", "[Overwrite] int Get(long n) => 0;");
        Bad("Reject constructor replacement", "AM183", "[Overwrite(\".ctor\")] void Init() {}");
        Bad("Reject property accessor replacement", "AM183", "[Overwrite(\"get_Fee\")] int Get() => 0;");
        Bad("Reject mixed overwrite and member roles", "AM170", "[Overwrite, Unique] int Get(int n) => n;");
        Bad("Reject mixed overwrite and hook roles", "AM170", "[Overwrite, ModifyReturnValue(\"Get\")] int Get(int n) => n;");
        Bad("Reject duplicate overwrites in one class", "AM184",
            "[Overwrite] int Get(int n) => n; [Overwrite(\"Get\")] int Other(int n) => n;");
        Bad("Reject byref overwrite", "AM170", "[Overwrite] int Get(ref int n) => n;");
        Bad("A Shadow alias cannot call the previous body from its own Overwrite", "AM186", """
            [Shadow("Get")] int Old(int n) => throw new NotSupportedException();
            [Overwrite("Get")] int New(int n) => Old(n) + 1;
            """);
        test("Analyzer accepts an instance replacement", () =>
            f.Analyzer(null, "[Overwrite] int Instance(int n) => 4;", true));
        test("Analyzer reports conflicting replacement roles", () =>
            f.Analyzer("ASA012", "[Unique, Overwrite] int Instance(int n) => 4;", true));
        test("Analyzer reports generic replacement", () =>
            f.Analyzer("ASA012", "[Overwrite] T Instance<T>(T n) => n;", true));
    }
}
