using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class AdvancedMemberChecks
{
    private const string Host = """
        using System;
        public interface IQuote { int Quote(int n); }
        public interface IFee { int Fee(int n); }
        public class Parent { public virtual int Price(int n) => n * 2; }
        public class Model : Parent {
            public static int Calls;
            public static Model New() => new Model();
            public static Model Derived() => new Child();
            public static int Count() => Calls;
            public static int ViaBase(int n) => ((Parent)new Model()).Price(n);
            public int Sell(int n) => n;
            public virtual int Quote(int n) {
                try { return n >= 0 ? n * 3 : throw new ArgumentOutOfRangeException(); }
                finally { ++Calls; }
            }
        }
        public class Child : Model { public override int Quote(int n) => base.Quote(n) + 100; }
        """;

    private const string Closure = """
        using System;
        using System.Collections.Generic;
        using Astra.Mixin;
        [Mixin(typeof(Model), Id="bonus", AutoMerge = true)]
        public sealed class Bonus {
            private sealed class Counter {
                public int Total { get; set; }
                public int Next() => ++Total;
            }
            private readonly List<Counter> counters = new();
            private readonly Func<int,int> scale = static x => x * 2;
            private int bonus = 3;
            [ModifyReturnValue("Sell")] private int Add(int n) {
                if (counters.Count == 0) counters.Add(new Counter());
                int count = counters[0].Next();
                Func<int,int> reward = x => x + count + bonus;
                return reward(scale(n));
            }
        }
        """;

    private const string Override = """
        using Astra.Mixin;
        [Mixin(typeof(Model), Id="price")]
        public abstract class PriceRule {
            [Shadow("Price", SearchBaseTypes=true)] protected abstract int Original(int n);
            [VirtualOverride("Price")] private int Adjust(int n) => Original(n) + 4;
        }
        """;

    private const string Bridge = """
        using Astra.Mixin;
        [Mixin(typeof(Model), Id="quote"), MixinInterface(typeof(IQuote), Prefix="Shop_")]
        public class QuoteRule {
            [Intrinsic(Displace=true)] private int Shop_Quote(int n) => Shop_Quote(n) + 5;
        }
        """;

    private static string Mod(Fixture f, string host, string name, string text) =>
        f.Component("advanced", name, text, host);

    public static WeaveResult ForVerification(Fixture f)
    {
        string host = f.Revision(Host);
        return MixinWeaver.Weave(host, Mod(f, host, "Bonus", Closure),
            Mod(f, host, "Quotes", Bridge), Mod(f, host, "PriceRule", Override));
    }

    private static void Equal(object expected, object? actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}");
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        string host = f.Revision(Host);
        string Plugin(string name, string text) => Mod(f, host, name, text);
        static object? View(MixinRuntime runtime, string slot, string method, object instance, int input) =>
            runtime.Host.GetType(slot)!.GetMethod(method)!.Invoke(instance, [input]);

        test("AutoMerge moves nested properties, generic containers, cached and capturing lambdas", () =>
        {
            f.AnalyzeSource(null, Closure, host);
            var mod = Plugin("Bonus", Closure);
            var result = MixinWeaver.Weave(host, mod);
            var plan = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal(true, plan.Members.Count(m => m.Kind == MemberKind.NestedType) >= 3);
            ContextChecks.Reject("AM160", () => PlanSnapshot.Parse((plan with { SchemaVersion = 20 }).ToJson()), "schema 21");
            using var runtime = new MixinRuntime(result);
            var player = Call(runtime, "New")!;
            var sell = player.GetType().GetMethod("Sell")!;
            Equal(14, sell.Invoke(player, [5]));
            Equal(15, sell.Invoke(player, [5]));
            Equal(14, Call(runtime, "Sell", 5));
            var second = Plugin("OtherBonus", Closure.Replace("\"bonus\"", "\"bonus2\""));
            var combined = MixinWeaver.Weave(host, second, mod);
            Equal(combined.Snapshot().ToJson(), MixinWeaver.Weave(host, mod, second).Snapshot().ToJson());
            using var both = new MixinRuntime(combined);
            Equal(32, Call(both, "Sell", 5));
        });
        test("VirtualOverride dispatches through the inherited slot and calls the base body once", () =>
        {
            f.AnalyzeSource(null, Override, host);
            var mod = Plugin("PriceRule", Override);
            var result = MixinWeaver.Weave(host, mod);
            var plan = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal("Parent", plan.Members.Single(m => m.Kind == MemberKind.VirtualOverride).Shadow!.DeclaringType);
            using var runtime = new MixinRuntime(result);
            Equal(14, Call(runtime, "ViaBase", 5));
            Equal(14, View(runtime, "Parent", "Price", Call(runtime, "Derived")!, 5));
            var other = Plugin("OtherRule", Override.Replace("\"price\"", "\"other\""));
            ContextChecks.Reject("AM344", () => MixinWeaver.Weave(host, mod, other), "price", "other", "Price");
            var sealedHost = f.Revision(Host.Replace("public static int Calls;",
                "public sealed override int Price(int n) => n; public static int Calls;"));
            f.AnalyzeSource("ASA049", Override, sealedHost);
            ContextChecks.Reject("AM344", () => MixinWeaver.Weave(sealedHost, mod), "Price");
        });
        test("Intrinsic preserves virtual entry, base calls and exception cleanup", () =>
        {
            f.AnalyzeSource(null, Bridge, host);
            var mod = Plugin("Quotes", Bridge);
            var result = MixinWeaver.Weave(host, mod);
            var plan = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal(1, plan.Members.Count(m => m.Kind == MemberKind.IntrinsicDisplace));
            using var runtime = new MixinRuntime(result);
            Equal(20, Call(runtime, "Quote", 5));
            Equal(20, View(runtime, "IQuote", "Quote", Call(runtime, "New")!, 5));
            Equal(120, View(runtime, "Model", "Quote", Call(runtime, "Derived")!, 5));
            try { Call(runtime, "Quote", -1); throw new Exception("Missing original exception"); }
            catch (ArgumentOutOfRangeException) { }
            Equal(4, Call(runtime, "Count"));
            var hook = Plugin("Extra", """
                using Astra.Mixin;
                [Mixin(typeof(Model), Id="extra")] public static class More {
                    [ModifyReturnValue("Quote")] public static int Add(int n) => n + 1;
                }
                """);
            ContextChecks.Reject("AM184", () => MixinWeaver.Weave(host, mod, hook), "quote", "extra", "Intrinsic.Displace");
        });
        test("Intrinsic defaults to host dispatch or a non-recursive interface fallback", () =>
        {
            const string direct = """
                using Astra.Mixin;
                [Mixin(typeof(Model)), MixinInterface] public class Prices : IQuote, IFee {
                    [Intrinsic] public int Quote(int n) => -1;
                    [Intrinsic] int IFee.Fee(int n) => n + 7;
                }
                """;
            f.AnalyzeSource(null, direct, host);
            var result = MixinWeaver.Weave(host, Plugin("Projection", direct));
            var plan = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal(2, plan.Members.Count(m => m.Kind == MemberKind.Intrinsic));
            using var runtime = new MixinRuntime(result);
            Equal(115, View(runtime, "IQuote", "Quote", Call(runtime, "Derived")!, 5));
            Equal(12, View(runtime, "IFee", "Fee", Call(runtime, "New")!, 5));
            Equal(1, Call(runtime, "Count"));
            var alias = Plugin("Alias", direct.Replace("[Intrinsic] public int Quote(int n) => -1;",
                """
                [Shadow("Quote")] private int Previous(int n) => throw new System.NotSupportedException();
                [Intrinsic(Displace=true)] public int Quote(int n) => Previous(n) + 9;
                """));
            using var original = MixinRuntime.Load(host, alias);
            Equal(24, Call(original, "Quote", 5));
        });
        test("Unsafe nested helpers, missing slots and recursive Intrinsic fallbacks fail during planning", () =>
        {
            var generic = Closure.Replace("private int bonus", "private class Extra<T> { } private int bonus");
            f.AnalyzeSource("ASA048", generic, host);
            ContextChecks.Reject("AM343", () => MixinWeaver.Weave(host, Plugin("Generic", generic)), "Extra");
            var manual = Closure.Replace("= true", "= false").Replace("private int bonus", "[Unique] private int bonus");
            ContextChecks.Reject("AM170", () => MixinWeaver.Weave(host, Plugin("Manual", manual)), "AutoMerge");
            var invalid = Override.Replace("[VirtualOverride(\"Price\")]", "[Intrinsic]");
            f.AnalyzeSource("ASA050", invalid, host);
            ContextChecks.Reject("AM345", () => MixinWeaver.Weave(host, Plugin("NoSlot", invalid)), "MixinInterface");
            var missing = Bridge.Replace("Displace=true", "\"Absent\", Displace=true");
            ContextChecks.Reject("AM345", () => MixinWeaver.Weave(host, Plugin("Loop", missing)), "Absent");
            var indirect = Bridge.Replace("=> Shop_Quote(n) + 5;", "=> Helper(n); [Unique] int Helper(int n) => Shop_Quote(n);");
            ContextChecks.Reject("AM345", () => MixinWeaver.Weave(host, Plugin("Indirect", indirect)), "Helper", "Quote");
            const string viaInterface = """
                using Astra.Mixin;
                [Mixin(typeof(Model)), MixinInterface] public class Loop : IQuote {
                    [Intrinsic(Displace=true)] int IQuote.Quote(int n) => ((IQuote)this).Quote(n);
                }
                """;
            ContextChecks.Reject("AM345", () => MixinWeaver.Weave(host, Plugin("InterfaceLoop", viaInterface)), "IQuote", "IL_");
        });
    }
}
