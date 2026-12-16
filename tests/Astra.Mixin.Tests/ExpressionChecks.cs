using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class ExpressionChecks
{
    private const string Host = """
        using System;
        public sealed class Shop {
            public int Base = 3;
            public int Rate => 7;
            public int Read(int n) { Model.Calls++; return Base + n; }
        }
        public sealed class Model {
            public static int Calls;
            public static int Done() => Calls;
            public static int Extra = 4;
            public Shop Item = new Shop();
            public static float Quote(float price, float rate, float fee) => price * rate + fee;
            public static decimal Money(decimal price, decimal rate, decimal fee) => price * rate + fee;
            public static int Twice(int x, int y) => x * y + x * y;
            public static int Converted(double price, int rate) => (int)price * rate;
            public static long Promoted(int price, int units, long fee) => price * units + fee;
            public static double PromotedCall(int n) => Lookup(n);
            public static bool Negated(float a, float b) => !(a < b);
            public static bool Positive(uint n) => n > 0;
            public static long UnsignedBranch(ulong n) { if (n > 0) { Calls++; return 1; } return 2; }
            public static bool LongNonzero(long n) => n != 0;
            public static int Subtotal(int price, int count, int fee) => price * count + fee;
            public static float Mixed(int price, float rate) => price * rate;
            public static int Changed(int a, int b) => checked(a + b);
            public static long Long(long n) => n * 10L;
            public static double Fraction(double n) => n * 1.5;
            public static int Other(int n) => (n - 2) % 5;
            public static int Division(int n, int d) => n / d;
            public static int Neg(int n) => -n;
            public static int Penalty(int n) => n + -5;
            public static int Slot(int n) { int value = n + 1; if (value < 0) return 0; return value * n; }
            public int Cost(int n) => Item.Read(n) * Item.Rate + Extra;
            public int Field() => Item.Base;
            public int Price() => Item.Rate;
            public static int StaticPrice() => Extra;
            public static int Lookup(int n) { Calls++; return n + 2; }
            public static int Indirect(int n) => Lookup(n) + 4;
            public static int Pair(int n) => Lookup(n) * 5 + Lookup(n) * 5;
            public static int Merged(bool useA, int a, int b, int n) => (useA ? a : b) * n;
            public static int Protection(int n) {
                try { if (n > 2) { Calls++; return n; } return -1; }
                finally { Calls += 10; }
            }
            public static bool Nonzero(int n) => n != 0;
            public static int Zero(int n) { if (n == 0) { Calls++; return 1; } return 2; }
        """;

    private const string Rules = """
        [ModifyExpressionValue("Quote"), Expression("price * rate")]
        public static float Discount(float amount) => amount * .5f;
        [ModifyExpressionValue("Money"), Expression("price * rate")]
        public static decimal Money(decimal amount) => amount / 2m;
        [ModifyExpressionValue("Long"), Expression("$0 * 10L")]
        public static long Long(long amount) => amount + 1;
        [ModifyExpressionValue("Fraction"), Expression("n * 1.5d")]
        public static double Fraction(double amount) => amount + 1.0;
        [ModifyExpressionValue("Other"), Expression("(n - 2) % 5")]
        public static int Other(int value) => value + 10;
        [ModifyExpressionValue("Division"), Expression("n / d")]
        public static int Division(int value) => value * 2;
        [ModifyExpressionValue("Neg"), Expression("-n")]
        public static int Neg(int value) => value + 1;
        [ModifyExpressionValue("Changed"), Expression("a + b")]
        public static int Checked(int value) => value - 1;
        [ModifyExpressionValue("Slot"), Expression("#0 * n")]
        public static int Slot(int value) => value + 5;
        [ModifyExpressionValue("Mixed"), Expression("price * rate")]
        public static float Mixed(float current) => current + 2;
        [ModifyExpressionValue("Subtotal"), Expression("price * count + fee")]
        public static int Sum(int current, int price, int count, int fee) => current + price - fee;
        [ModifyExpressionValue("Cost"), Expression("this.Item.Read(n) * this.Item.Rate")]
        public static int Cost(int value) => value * 2;
        [ModifyExpressionValue("Field"), Expression("this.Item.Base")]
        public static int Base(int value) => value + 1;
        [ModifyExpressionValue("Price"), Expression("this.Item.Rate")]
        public static int Property(int value) => value - 2;
        [ModifyExpressionValue("StaticPrice"), Expression("Model.Extra")]
        public static int Static(int value) => value * 3;
        [ModifyExpressionValue("Indirect"), Expression("Lookup(n)")]
        public static int Lookup(int value) => value + 10;
        [ModifyExpressionValue("Protection"), Expression("n > 2")]
        public static bool Reverse(bool result) => !result;
        [ModifyExpressionValue("Nonzero"), Expression("n != 0")]
        public static bool Flip(bool result) => !result;
        [ModifyExpressionValue("Zero"), Expression("n == 0")]
        public static bool FlipBranch(bool result) => !result;
        """;

    private static readonly string[] Operators = ["==", "!=", ">", ">=", "<", "<="];

    private static (string Host, string Mod) Build(Fixture f)
    {
        var methods = new System.Text.StringBuilder(Host);
        var patches = new System.Text.StringBuilder(Rules);
        foreach (var type in new[] { "int", "uint", "float", "double", "decimal" })
            for (int i = 0; i < Operators.Length; i++)
            {
                string label = type + i, args = $"{type} a, {type} b", expr = "a " + Operators[i] + " b";
                methods.AppendLine($$"""
                    public static bool Test{{label}}({{args}}) => {{expr}};
                    public static int If{{label}}({{args}}) { if ({{expr}}) { Calls++; return 17; } return 23; }
                    """);
                patches.AppendLine($$"""
                    [ModifyExpressionValue("Test{{label}}"), AlsoTarget("If{{label}}"), Expression("{{expr}}")]
                    public static bool Check{{label}}(bool current) => !current;
                    """);
            }
        var host = f.Revision(methods.Append('}').ToString());
        return (host, Mod(f, host, "Operators", patches.ToString()));
    }

    private static string Mod(Fixture f, string host, string id, string patch) =>
        f.Component("expression", id, Source(id, patch), host);

    private static string Source(string id, string patch) => $$"""
        using Astra.Mixin;
        [Mixin(typeof(Model), Id="{{id}}")] public static class Rules { {{patch}} }
        """;

    private const string Widen = """
        [ModifyExpressionValue("Promoted"), Expression("price * units")]
        public static int Discount(int n) => n / 2;
        [ModifyExpressionValue("Promoted"), Expression("price * units + fee")]
        public static long Tax(long n) => n + 1;
        [ModifyExpressionValue("PromotedCall"), Expression("Model.Lookup(n)")]
        public static int Adjust(int n) => n * 2;
        """;

    private const string Zero = """
        [ModifyExpressionValue("Positive"), AlsoTarget("UnsignedBranch"), Expression("n > 0")]
        public static bool Edit(bool v) => !v;
        [ModifyExpressionValue("LongNonzero"), Expression("n != 0")]
        public static bool Flip(bool v) => !v;
        """;

    public static WeaveResult ForVerification(Fixture f)
    {
        var (host, mod) = Build(f);
        return MixinWeaver.Weave(host, mod, Mod(f, host, "Widen", Widen), Mod(f, host, "UnsignedZero", Zero));
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var (host, mod) = Build(f);
        var plan = new Lazy<WeaveResult>(() => MixinWeaver.Weave(host, mod));
        static void Equal(object expected, object? got)
        {
            if (!expected.Equals(got)) throw new Exception($"Expected {expected}, got {got}");
        }
        static void Reject(string code, Action action, params string[] evidence)
        {
            try { action(); }
            catch (MixinException e) when (e.Code == code && evidence.All(s => e.Message.Contains(s))) { return; }
            throw new Exception($"Expected {code}");
        }
        test("Transform the product without changing the fee, including decimal operators", () =>
        {
            using var r = new MixinRuntime(plan.Value);
            Equal(85f, Call(r, "Quote", 100f, .5f, 60f));
            Equal(85m, Call(r, "Money", 100m, .5m, 60m));
            Equal(41L, Call(r, "Long", 4L));
            Equal(4d, Call(r, "Fraction", 2d));
            Equal(13, Call(r, "Other", 10));
            Equal(6, Call(r, "Division", 10, 3));
            Equal(-3, Call(r, "Neg", 4));
            Equal(8, Call(r, "Changed", 5, 4));
            Equal(17, Call(r, "Slot", 3));
            Equal(4f, Call(r, "Mixed", 4, .5f));
            Equal(20, Call(r, "Subtotal", 5, 3, 7));
            try { Call(r, "Division", 5, 0); throw new Exception("Division by zero was skipped"); }
            catch (DivideByZeroException) { }
            try { Call(r, "Changed", int.MaxValue, 1); }
            catch (OverflowException) { return; }
            throw new Exception("Missing checked overflow");
        });
        test("Field, property, instance and static call patterns preserve once-only evaluation", () =>
        {
            using var r = new MixinRuntime(plan.Value);
            Equal(74, Call(r, "Cost", 2));
            Equal(1, Call(r, "Done"));
            Equal(4, Call(r, "Field"));
            Equal(5, Call(r, "Price"));
            Equal(12, Call(r, "StaticPrice"));
            Equal(19, Call(r, "Indirect", 3));
            Equal(2, Call(r, "Done"));
        });
        test("Comparison edits preserve finally and handle implicit zero comparisons", () =>
        {
            using var r = new MixinRuntime(plan.Value);
            Equal(-1, Call(r, "Protection", 9));
            Equal(1, Call(r, "Protection", 1));
            Equal(21, Call(r, "Done"));
            Equal(false, Call(r, "Nonzero", -1));
            Equal(true, Call(r, "Nonzero", 0));
            Equal(2, Call(r, "Zero", 0));
            Equal(1, Call(r, "Zero", 5));
        });
        foreach (var (type, values) in new (string, object[])[]
        {
            ("int", [-1, 0, int.MaxValue]), ("uint", [0u, 1u, uint.MaxValue]),
            ("float", [-1f, 0f, float.NaN, float.PositiveInfinity]),
            ("double", [-1d, 0d, double.NaN, double.NegativeInfinity]), ("decimal", [-1m, 0m, 2m])
        })
            test($"All six comparisons on {type} in value and branch form", () =>
            {
                using var before = MixinRuntime.Load(host);
                using var after = new MixinRuntime(plan.Value);
                foreach (object a in values)
                    foreach (object b in values)
                        for (int i = 0; i < Operators.Length; i++)
                        {
                            string label = type + i;
                            bool old = (bool)Call(before, "Test" + label, a, b)!;
                            Equal(!old, Call(after, "Test" + label, a, b));
                            Equal(old ? 23 : 17, Call(after, "If" + label, a, b));
                        }
            });
        test("Expression plans preserve the selector and reject incompatible saved metadata", () =>
        {
            var s = PlanSnapshot.Parse(plan.Value.Snapshot().ToJson());
            var q = s.Selections.Single(row => row.Method == "Quote");
            Equal("Expression price * rate", q.PointSpec);
            Equal(AuditStatus.Ready, MixinWeaver.Audit(new(host, [mod], []), s).Status);
            foreach (var spec in new[] { null, "Expression a *", "Expression a + b", "Expression a > b" })
                Reject("AM160", () => PlanSnapshot.Parse((s with
                {
                    Selections = s.Selections.Select(row => row == q ? row with { PointSpec = spec } : row).ToArray()
                }).ToJson()));
            foreach (var (method, spec) in new[] { ("Money", "price + rate"), ("Price", "this.Item.Fee"),
                         ("Field", "this.Item.Other"), ("Indirect", "Model.Find(n)") })
                Reject("AM160", () => PlanSnapshot.Parse((s with
                {
                    Selections = s.Selections.Select(row => row.Method == method ?
                        row with { PointSpec = "Expression " + spec } : row).ToArray()
                }).ToJson()));
        });

        const string pair = """[ModifyExpressionValue("Pair"), Expression("Model.Lookup(n) * 5")] public static int Change(int v) => v + 1;""";
        test("Ambiguous expressions report offsets and need explicit selection", () =>
        {
            var ambiguous = Mod(f, host, "Many", pair);
            Reject("AM131", () => MixinWeaver.Weave(host, ambiguous), "found 2", "IL_", "Ordinal", "Slice");
            var selected = Mod(f, host, "Second", pair.Replace("\"Pair\")", "\"Pair\", Require=2, Ordinal=1)"));
            var chosen = MixinWeaver.Weave(host, selected);
            Equal(2, chosen.Selections.Single().Candidates);
            using var r = new MixinRuntime(chosen);
            Equal(41, Call(r, "Pair", 2));
            Equal(2, Call(r, "Done"));
        });
        test("Expression composition follows priority and never argument order", () =>
        {
            var a = Mod(f, host, "Add", """[ModifyExpressionValue("Quote", Order=2), Expression("price * rate")] public static float Add(float x) => x + 3;""");
            var first = MixinWeaver.Weave(host, mod, a);
            var second = MixinWeaver.Weave(host, a, mod);
            Equal(first.Snapshot().ToJson(), second.Snapshot().ToJson());
            using var r = new MixinRuntime(first);
            Equal(88f, Call(r, "Quote", 100f, .5f, 60f));
        });
        test("No guessing across a conditional merge, even for the adjacent producer", () =>
        {
            string rule = pair.Replace("Pair", "Merged").Replace("Model.Lookup(n) * 5", "b * n");
            Reject("AM131", () => MixinWeaver.Weave(host, Mod(f, host, "Join", rule)), "found 0");
        });
        test("A narrowing conversion cannot masquerade as a direct multiply", () =>
        {
            var patch = pair.Replace("Pair", "Converted").Replace("Model.Lookup(n) * 5", "price * rate");
            Reject("AM131", () => MixinWeaver.Weave(host, Mod(f, host, "Cast", patch)), "found 0");
        });
        test("An implicit widening conversion is not a second product or call", () =>
        {
            var result = MixinWeaver.Weave(host, Mod(f, host, "Widen", Widen));
            var saved = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal(true, saved.Selections.All(s => s.Candidates == 1));
            using var r = new MixinRuntime(result);
            Equal(211L, Call(r, "Promoted", 100, 3, 60L));
            Equal(14d, Call(r, "PromotedCall", 5));
            Equal(1, Call(r, "Done"));
        });
        test("A negated floating comparison is not equivalent to >= for NaN", () =>
        {
            const string wrong = """[ModifyExpressionValue("Negated"), Expression("a >= b")] public static bool Edit(bool v) => !v;""";
            Reject("AM131", () => MixinWeaver.Weave(host, Mod(f, host, "NotLess", wrong)), "found 0");
        });
        test("Unsigned > zero remains selectable when its IL is also used for != zero", () =>
        {
            using var r = MixinRuntime.Load(host, Mod(f, host, "UnsignedZero", Zero));
            Equal(true, Call(r, "Positive", 0u));
            Equal(false, Call(r, "Positive", uint.MaxValue));
            Equal(1L, Call(r, "UnsignedBranch", 0UL));
            Equal(2L, Call(r, "UnsignedBranch", ulong.MaxValue));
            Equal(false, Call(r, "LongNonzero", long.MinValue));
            Equal(true, Call(r, "LongNonzero", 0L));
            Reject("AM131", () => MixinWeaver.Weave(host, Mod(f, host, "SignedZero",
                Zero.Replace("n != 0", "n > 0"))), "found 0");
        });
        test("A slice must contain every producer of the selected expression", () =>
        {
            const string slice = """[Slice(FromOwner=typeof(Model), From="Lookup", FromOrdinal=0, FromShift=Shift.After)]""";
            var result = MixinWeaver.Weave(host, Mod(f, host, "Slice", slice + pair));
            var selected = PlanSnapshot.Parse(result.Snapshot().ToJson()).Selections.Single();
            Equal(1, selected.Candidates);
            using var r = new MixinRuntime(result);
            Equal(41, Call(r, "Pair", 2));
            var clipped = slice.Replace("FromOrdinal=0", "FromOrdinal=1");
            Reject("AM131", () => MixinWeaver.Weave(host, Mod(f, host, "Clipped", clipped + pair)), "found 0");
        });
        test("Expression handlers cannot silently omit one enclosing argument", () =>
        {
            string bad = """[ModifyExpressionValue("Quote"), Expression("price * rate")] public static float X(float current, float price) => current;""";
            f.AnalyzeSource("ASA004", Source("Partial", bad), host);
            Reject("AM139", () => MixinWeaver.Weave(host, Mod(f, host, "Partial", bad)));
        });
        test("Comparison handlers need a bool result even for optional methods", () =>
        {
            string bad = """[ModifyExpressionValue("Missing",Require=0), Expression("n > 0")] public static int X(int current) => current;""";
            f.AnalyzeSource("ASA008", Source("OptionalBool", bad), host);
            Reject("AM139", () => MixinWeaver.Weave(host, Mod(f, host, "OptionalBool", bad)));
        });
        test("Changing a selector on the same instruction is visible to baseline review", () =>
        {
            const string old = """[ModifyExpressionValue("Quote"), Expression("price * rate")] public static float X(float n) => n;""";
            var path = Mod(f, host, "Relabel", old);
            var baseline = MixinWeaver.Weave(host, path).Snapshot();
            var updated = Mod(f, host, "Relabel", old.Replace("price * rate", "$0 * $1"));
            var report = MixinWeaver.Audit(new(host, [updated], []), baseline);
            Equal(AuditStatus.Review, report.Status);
            Equal(true, report.Findings.Any(f => f.Code == "AM198" && f.After!.Contains("$0 * $1")));
        });
        test("Optional missing expressions retain the selector without an active binding", () =>
        {
            string rule = pair.Replace("\"Pair\")", "\"Missing\", Require=0)");
            var result = MixinWeaver.Weave(host, Mod(f, host, "Optional", rule));
            Equal(0, result.Hooks.Count);
            Equal(0, PlanSnapshot.Parse(result.Snapshot().ToJson()).Selections.Single().Selected);
        });
        test("An arithmetic patch must use the actual result type", () =>
        {
            string rule = pair.Replace("Pair", "Quote").Replace("Model.Lookup(n) * 5", "price * rate");
            Reject("AM139", () => MixinWeaver.Weave(host, Mod(f, host, "Mismatch", rule)), "Single");
        });
        test("Analyzer accepts valid expression handlers", () => f.AnalyzeSource(null, Source("Typed", Rules), host));
        int n = 0;
        foreach (string pattern in new[] { "", "a +", "(price * rate", "a = 2", "a && b", "price", "5", "x[0] * x",
                     "System.IO.File.Delete('x')", "$-1 * 5", "#9999999 * 2", "a >>> b", new string('(', 70) + "a + b" + new string(')', 70) })
        {
            string rule = pair.Replace("Model.Lookup(n) * 5", pattern);
            string label = "Invalid" + n++;
            test($"Malformed expression rejected in analyzer and weaver: {pattern}", () =>
            {
                f.AnalyzeSource("ASA045", Source(label, rule), host);
                Reject("AM340", () => MixinWeaver.Weave(host, Mod(f, host, label, rule)));
            });
        }
        foreach (string attrs in new[]
        {
            """[Expression("x + y")]""", """[ModifyExpressionValue("Quote")]""",
            """[ModifyExpressionValue("Quote", typeof(Model), "Lookup"), Expression("x + y")]""",
            """[ModifyExpressionValue("Quote", Kind = At.Invoke), Expression("x + y")]""",
            """[ModifyExpressionValue("Quote", StringArg = "x"), Expression("x + y")]""",
            """[ModifyReturnValue("Quote"), Expression("x + y")]"""
        })
        {
            string label = "Invalid" + n++;
            test($"Invalid expression pairing: {attrs}", () =>
            {
                string rule = attrs + " public static float T(float x) => x;";
                f.AnalyzeSource("ASA045", Source(label, rule), host);
                Reject("AM340", () => MixinWeaver.Weave(host, Mod(f, host, label, rule)));
            });
        }
    }
}
