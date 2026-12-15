using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class SiteChecks
{
    private const string Redirection = """
        [Redirect(nameof(Model.Cost), typeof(Model), nameof(Model.Scale))]
        public static int Sum(int v, int k) => v + k;
        """;
    private const string Modify = """
        [ModifyArg(nameof(Model.Cost), typeof(Model), nameof(Model.Scale), 1)]
        public static int DoubleArgument(int k) => k * 2;
        """;
    private const string Constants = """
        [ModifyConstant(nameof(Model.Cost), 5)]
        public static int Cost(int k) => k + 1;
        """;

    public static void Register(Fixture f, Action<string, Action> test)
    {
        void Expect(string method, int input, int expected, params string[] mods)
        {
            using var runtime = MixinRuntime.Load(f.Host, mods);
            var got = Call(runtime, method, input);
            if (!Equals(expected, got)) throw new Exception($"Expected {expected}, got {got}");
        }
        void Reject(string code, params string[] mods)
        {
            try { MixinWeaver.Weave(f.Host, mods); }
            catch (MixinException e) when (e.Code == code) { return; }
            throw new Exception($"Expected {code}");
        }

        test("ModifyConstant on compact integer instruction", () => Expect("Cost", 2, 13, f.Plugin(Constants)));
        test("ModifyArg second argument with existing stack", () => Expect("Cost", 2, 21, f.Plugin(Modify)));
        test("ModifyArg first argument", () => Expect("Cost", 2, 21,
            f.Plugin(Modify.Replace("Scale), 1", "Scale), 0"))));
        test("Static Redirect", () => Expect("Cost", 2, 8, f.Plugin(Redirection)));
        test("Constant, argument, redirect, normal Return compose", () =>
            Expect("Cost", 2, 18, f.Plugin(Redirection), f.Plugin(Modify), f.Plugin(Constants),
                f.Plugin(Sources.Plus.Replace("Compute", "Cost"))));
        test("Only second call redirected", () =>
            Expect("Pair", 3, 30 + 3 + 4,
                f.Plugin(Redirection.Replace("Model.Cost", "Model.Pair")
                    .Replace("Scale))", "Scale), Require = 2, Ordinal = 1)"))));
        test("Multiple sites explicitly allowed", () =>
            Expect("Pair", 3, 3 + 10 + 3 + 4, f.Plugin(Redirection.Replace("Model.Cost", "Model.Pair")
                .Replace("Scale))", "Scale), Require = 2)"))));
        test("Matching an overloaded callee", () =>
            Expect("Use", 4, 11, f.Plugin("""
                [Redirect("Use", typeof(Model), "Pick", CallParameterTypes = new[] { typeof(int) })]
                public static int Change(int v) => v + 5;
                """)));
        test("Static call with no arguments", () =>
            Expect("NoArgs", 10, 20, f.Plugin("""
                [Redirect("NoArgs", typeof(Model), "Zero")]
                public static int Change() => 10;
                """)));
        test("Two redirected calls to one site produce conflict diagnostics", () =>
        {
            try
            {
                MixinWeaver.Weave(f.Host, f.Plugin(Redirection, ", Id = \"first-id\""),
                    f.Plugin(Redirection, ", Id = \"other-id\""));
            }
            catch (MixinException e) when (e.Code == "AM134" && e.Message.Contains("first-id") &&
                e.Message.Contains("other-id") && e.Message.Contains("IL_") && e.Message.Contains("WrapOperation") &&
                e.Message.Contains("::Scale(")) { return; }
            throw new Exception("Missing conflict information");
        });
        test("Unexpected match count", () =>
            Reject("AM131", f.Plugin(Redirection.Replace("Model.Cost", "Model.Pair"))));
        test("Ordinal outside expected range", () =>
            Reject("AM131", f.Plugin(Redirection.Replace("Scale))", "Scale), Ordinal = 1)"))));
        test("Incorrect redirect signature", () =>
            Reject("AM133", f.Plugin(Redirection.Replace("int Sum", "long Sum"))));
        test("Reject missing constant", () =>
            Reject("AM131", f.Plugin(Constants.Replace("5)", "321)"))));
        test("Reject wrong transformation type", () =>
            Reject("AM130", f.Plugin(Constants.Replace("int Cost", "long Cost"))));
        test("Argument out of range", () =>
            Reject("AM133", f.Plugin(Modify.Replace("Scale), 1", "Scale), 2"))));
    }
}
