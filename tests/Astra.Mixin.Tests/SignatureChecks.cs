using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

// Keep the same mod binary when a game update changes only the target signature.
internal static class SignatureChecks
{
    private const string Types = """
        using System;
        public readonly struct Quantity(int value) { public readonly int Value = value; }
        public sealed class Price(int bonus) {
            public int Add(int n, int fee) => n + fee + bonus;
        }
        """;

    private const string Body = """
        {
            marked = 0;
            int subtotal = Price.Add(amount.Value, 7);
            Mark();
            if (subtotal < 0) subtotal = 0;
            return subtotal + Fees[0] + marked;
        }
        """;

    private const string Host = Types + $$"""
        public static class Model {
            static readonly Price Price = new Price(0);
            static readonly int[] Fees = { 4 };
            static int marked;
            public static void Mark() => marked = 1;
            public static int Run(Quantity amount) {{Body}}
            public static int Run<T>(Quantity amount) {{Body}}
            public static int Buy(int count) => Run(new Quantity(count));
            public static int BuyInt(int count) => Run<int>(new Quantity(count));
            public static int BuyText(int count) => Run<string>(new Quantity(count));
        }
        """;

    private sealed record Example(string Name, string Arguments, string Handler, int Expected)
    {
        public bool Wrapper => Name is "WrapMethod" or "WrapOperation";

        public string Source(bool closed = false)
        {
            string types = closed ? ", GenericArguments = new[] { typeof(int) }" : "";
            return $"[{Name}(\"Run\"{Arguments}{types})] public static {Handler}";
        }
    }

    // Buy(3) normally yields (3 + 7) + 4 + 1. Each row is woven independently.
    private static readonly Example[] Cases =
    [
        new("Inject", ", At.Head",
            "void Head(ref Quantity n, CallbackRef<int> cb) => n = new Quantity(n.Value + 1);", 16),
        new("ModifyReturnValue", "",
            "int Result(int value, Quantity n) => value + n.Value;", 18),
        new("ModifyArg", ", typeof(Price), \"Add\", 1",
            "int Arg(int fee) => fee + 1;", 16),
        new("ModifyArgs", ", typeof(Price), \"Add\"",
            "void Args(ref int n, ref int fee) { n++; fee++; }", 17),
        new("ModifyConstant", ", 7",
            "int Constant(int fee) => fee + 1;", 16),
        new("ModifyVariable", ", 0, LocalAccess.Store, Require = 2, Ordinal = 0",
            "int Local(int value) => value + 1;", 16),
        new("ModifyArray", ", typeof(int[]), ArrayAccess.Read",
            "int ArrayFee(int fee) => fee + 1;", 16),
        new("ModifyReceiver", ", typeof(Price), \"Add\"",
            "Price Receiver(Price original) => new Price(1);", 16),
        new("ModifyExpressionValue", ", typeof(Price), \"Add\"",
            "int Sum(int value) => value + 1;", 16),
        new("Redirect", ", typeof(Price), \"Add\"",
            "int Replace(Price self, int n, int fee) => n - fee;", 5),
        new("WrapWithCondition", ", typeof(Model), \"Mark\"",
            "bool Guard() => false;", 14),
        new("WrapOperation", ", typeof(Price), \"Add\"",
            "int Wrap(Price self, int n, int fee, Func<Price, int, int, int> next) => next(self, n, fee) + 1;", 16),
        new("WrapMethod", "",
            "int Whole(Quantity n, Func<Quantity, int> next) => next(n) + 1;", 16)
    ];

    private static string Compile(Fixture f, string host, string name, string body) =>
        f.Component("signatures", name, $$"""
            using System;
            using Astra.Mixin;
            [Mixin(typeof(Model))] public static class Rules { {{body}} }
            """, host);

    public static IEnumerable<WeaveResult> ForVerification(Fixture f)
    {
        var host = f.Revision(Host);
        foreach (var row in Cases)
        {
            yield return MixinWeaver.Weave(host, Compile(f, host, row.Name, row.Source()));
            if (!row.Wrapper)
                yield return MixinWeaver.Weave(host, Compile(f, host, "Closed" + row.Name, row.Source(closed: true)));
        }
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var host = f.Revision(Host);
        test("The signature matrix covers each public method patch exactly once", () =>
        {
            var contract = typeof(MethodPatchAttribute);
            var names = contract.Assembly.GetExportedTypes()
                .Where(t => !t.IsAbstract && t.IsSubclassOf(contract)).Select(t => t.Name);
            if (!Cases.Select(c => c.Name + "Attribute").Order().SequenceEqual(names.Order()))
                throw new Exception("Update the signature examples and author tables");
        });
        foreach (var row in Cases)
        {
            string name = row.Name;
            test($"{name} supports a by-value struct on a class method", () =>
            {
                using var runtime = MixinRuntime.Load(host, Compile(f, host, name, row.Source()));
                Check(runtime, row.Expected, 15);
            });
            test(row.Wrapper ? $"{name} rejects Run<int> with AM333" : $"{name} selects only Run<int>", () =>
            {
                var mod = Compile(f, host, "Closed" + name, row.Source(closed: true));
                if (row.Wrapper)
                {
                    ExpectBlocked(host, mod, "AM333");
                    return;
                }
                using var runtime = MixinRuntime.Load(host, mod);
                Check(runtime, 15, row.Expected);
            });
        }

        static void Check(MixinRuntime runtime, int ordinary, int closed)
        {
            foreach (var (method, expected) in new[] { ("Buy", ordinary), ("BuyInt", closed), ("BuyText", 15) })
            {
                var result = Fixture.Call(runtime, method, 3);
                if (!Equals(result, expected)) throw new Exception($"{method}: expected {expected}, got {result}");
            }
        }

        static void ExpectBlocked(string host, string mod, string code)
        {
            var report = MixinWeaver.Audit(new(host, [mod], []));
            if (report.Status != AuditStatus.Blocked || report.Findings.Single().Code != code)
                throw new Exception($"Expected {code}: {report.ToJson()}");
        }

        test("An ordinal does not relax a local's default write count", () =>
        {
            var local = Cases.Single(c => c.Name == "ModifyVariable").Source();
            var mod = Compile(f, host, "MissingCount", local.Replace("Require = 2, ", ""));
            ExpectBlocked(host, mod, "AM131");
        });

        var rules = Compile(f, host, "AllRules", string.Join('\n', Cases.Select(c => c.Source())));
        test("A struct may be a value but not the mixin target", () =>
        {
            var changed = f.Revision(Types + "public struct Model { public int Run(Quantity n) => n.Value; }");
            ExpectBlocked(changed, rules, "AM113");
        });
        foreach (var signature in new[] { "ref int", "in int", "out int", "Span<int>", "ReadOnlySpan<int>" })
            Reject($"int Run({signature} n) => throw new Exception();");
        Reject("ref int Run() => throw new Exception();");
        Reject("ref readonly int Run() => throw new Exception();");
        Reject("Span<int> Run() => throw new Exception();");
        Reject("T Run<T>(T n) => n;");
        Reject("async System.Threading.Tasks.Task<int> Run() => await System.Threading.Tasks.Task.FromResult(1);");
        Reject("System.Collections.Generic.IEnumerable<int> Run() { yield return 1; }");

        void Reject(string declaration)
        {
            test($"All {Cases.Length} method patches reject {declaration}", () =>
            {
                var changed = f.Revision(Types + "public static class Model { public static " + declaration + " }");
                var audit = MixinWeaver.Audit(new(changed, [rules], []));
                if (audit.Status != AuditStatus.Blocked || audit.HookCount != 0 ||
                    audit.Findings.Length != Cases.Length || audit.Findings.Any(x => x.Code != "AM121" || x.Handler == null) ||
                    audit.Findings.Select(x => x.Handler).Distinct().Count() != Cases.Length)
                    throw new Exception(audit.ToJson());
            });
        }
    }
}
