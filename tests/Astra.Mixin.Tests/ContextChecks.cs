using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class ContextChecks
{
    private const string Host = """
        public class Model {
            public int Fee = 60;
            public static int Calls;
            public static int Done() => Calls;
            public static int Quote(int price, int units, int fee) => (price * units + fee) + price * units / 5;
            public static bool CanBuy(int price, int units, int wallet) => price * units <= wallet;
            public static int Tax(int n) { Calls++; return n * 2; }
            public static int Tax(string s) => s.Length;
            public int Total(int n) => Tax(n) + Fee;
            public static int Local(int n) { int value = n + 1; if (value < 0) return 0; return value * n; }
        }
        """;

    private const string Rules = """
        [ModifyExpressionValue("Quote"), Expression("@(cost * qty) + fee")]
        [Definition("cost", Argument=0, Type=typeof(int)), Definition("qty", Argument=1)]
        public static int Half(int subtotal) => subtotal / 2;
        [ModifyExpressionValue("CanBuy"), Expression("@(? * units) <= wallet")]
        public static int Discount(int amount) => amount / 2;
        [ModifyExpressionValue("Total"), Expression("@(Shop.Double(?)) + this.baseFee")]
        [Definition("Shop", Type=typeof(Model))]
        [Definition("Double", Type=typeof(Model), Method=nameof(Model.Tax), ParameterTypes=new[]{typeof(int)})]
        [Definition("baseFee", Type=typeof(Model), Field=nameof(Model.Fee))]
        public static int Cut(int amount) => amount - 3;
        [ModifyExpressionValue("Local"), Expression("saved * ?"), Definition("saved", Local=0, Type=typeof(int))]
        public static int Local(int result) => result + 1;
        """;

    private static string Source(string body) =>
        "using Astra.Mixin; [Mixin(typeof(Model))] public static class Rules {" + body + "}";
    private static string Mod(Fixture f, string host, string id, string body) =>
        f.Component("context", id, Source(body), host);

    public static WeaveResult ForVerification(Fixture f)
    {
        string host = f.Revision(Host);
        return MixinWeaver.Weave(host, Mod(f, host, "Focus", Rules));
    }

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    internal static void Reject(string code, Action apply, params string[] clues)
    {
        try { apply(); }
        catch (MixinException e) when (e.Code == code && clues.All(c => e.Message.Contains(c, StringComparison.Ordinal))) { return; }
        throw new Exception("Expected " + code);
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var host = f.Revision(Host);
        const string marker = """[ModifyExpressionValue("Quote"), Expression("@(price * units) + fee")] public static int F(int v) => v;""";
        var mod = Mod(f, host, "Focus", Rules);
        test("Context survives reordering and renaming without selecting the surcharge", () =>
        {
            string update = f.Revision(Host.Replace("(price * units + fee) + price * units / 5",
                "price * units / 5 + (price * units + fee)").Replace("price", "renamed"));
            f.AnalyzeSource(null, Source(Rules), host);
            foreach (var version in new[] { host, update })
            {
                var result = MixinWeaver.Weave(version, mod);
                var saved = PlanSnapshot.Parse(result.Snapshot().ToJson());
                Require(saved.Selections.Single(s => s.Method == "Quote") is { Candidates: 1, PointSpec: "Expression @($0 * $1) + fee" }, "slot binding");
                using var runtime = new MixinRuntime(result);
                Require(Equals(Call(runtime, "Quote", 100, 3, 60), 270), "delivery or surcharge changed");
                Require(Equals(Call(runtime, "CanBuy", 100, 3, 160), true), "comparison used instead of captured int");
                Require(Equals(Call(runtime, "Total", 5), 67) && Equals(Call(runtime, "Done"), 1), "call evaluated twice");
                Require(Equals(Call(runtime, "Local", 4), 21), "local slot");
            }
        });
        test("Wildcard ambiguity lists the actual products and an incomplete slice cannot select either", () =>
        {
            var ambiguous = marker.Replace("@(price * units) + fee", "? * units");
            Reject("AM131", () => MixinWeaver.Weave(host, Mod(f, host, "Ambiguous", ambiguous)), "found 2", "IL_", "Ordinal");
            var slice = """[Slice(FromKind = At.Constant, FromConstant = 5)]""" + marker;
            Reject("AM131", () => MixinWeaver.Weave(host, Mod(f, host, "Outside", slice)), "found 0");
        });
        test("Definition verifies owner, overload and slot type", () =>
        {
            foreach (var (key, body) in new[]
            {
                ("Owner", Rules.Replace("baseFee\", Type=typeof(Model)", "baseFee\", Type=typeof(string)")),
                ("Slot", Rules.Replace("Argument=0, Type=typeof(int)", "Argument=0, Type=typeof(long)")),
                ("Overload", Rules.Replace("new[]{typeof(int)}", "new[]{typeof(string)}"))
            }) Reject("AM131", () => MixinWeaver.Weave(host, Mod(f, host, key, body)), "found 0");
        });
        foreach (var (label, rule) in new[]
        {
            ("CaptureLeaf", marker.Replace("@(price * units)", "@(price)")),
            ("TwoCaptures", marker.Replace("+ fee", "+ @(price * units)")),
            ("BareWildcard", marker.Replace("@(price * units) + fee", "?")),
            ("MultiRole", """[Definition("price", Argument=0, Local=0)]""" + marker),
            ("Repeated", """[Definition("price", Argument=0), Definition("price", Argument=1)]""" + marker),
            ("Unused", """[Definition("x", Argument=0)]""" + marker),
            ("Orphan", """[Definition("x", Argument=0)] public static int F(int n) => n;""")
        })
            test("Invalid expression declaration " + label, () =>
            {
                f.AnalyzeSource("ASA045", Source(rule), host);
                Reject("AM340", () => MixinWeaver.Weave(host, Mod(f, host, label, rule)));
            });
    }
}
