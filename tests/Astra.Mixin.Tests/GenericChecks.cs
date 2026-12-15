using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class GenericChecks
{
    private const string Host = """
        using System;
        using System.Collections.Generic;
        public class Box<T>
        {
            private T value;
            public Box(T value) { this.value = value; }
            public T Read() => value;
            public T Set(T next) { value = next; return Read(); }
            private T Copy(T item) => item;
            public U Echo<U>(U item) => Pass.Id(item);
            public T[] Pair(T[] items) => items;
            public List<T> List(List<T> items) => items;
            public int Price() => 5;
            public T Field;
            public T Raw() => Field;
            public T Via(T item) => Pass.Id(item);
            public int Two<U>(U item, T seed) => 1;
            public static T Mirror(T item) => item;
            public string Label() => typeof(T).Name;
            public T Safe(bool fail)
            {
                try { if (fail) throw new ArgumentException(); return value; }
                catch (ArgumentException) { return default(T); }
                finally { Count++; }
            }
            public static int Count;
            public int Ref(ref T item) => 10;
            public int ByValue(T item) => 1;
            public int ByValue(double item) => 2;
        }
        public static class Pass
        {
            public static T Id<T>(T item) => item;
            public static int Tag<T>() => 1;
            public static int Chain<T>() => 3;
            public static V Second<K,V>(K key, V value) => value;
            public static T Recur<T>(T item, int depth) => depth > 0 ? Recur(item, depth - 1) : item;
            public static int Val<T>() where T : struct => 2;
            public static int Ref<T>() where T : class, new() => 3;
            public static int Limit<T>() where T : IComparable<T> => 4;
            public static T Pick<T>(T item) => item;
            public static string Pick(string item) => item;
            public static T? Maybe<T>(T? item) where T : struct => item;
            public static int Run() => Id(2) + Id("ab").Length;
            public static int Read() => new Box<int>(3).Read();
            public static int Use() => new Box<string>("a").Echo(3);
            public static int Batch() => Id(6);
            public static int Wrapped() => Id(3);
            public static int Selected() => Id(2) + Id("hi").Length;
            public static int Field() => new Box<int>(0).Field;
            public static int Score<T>(T item) => item.GetHashCode();
        }
        """;

    private const string Rules = """
        using System;
        using System.Collections.Generic;
        using Astra.Mixin;
        [Mixin(typeof(Box<int>))]
        public class Numbers
        {
            [Shadow] private int value;
            [Shadow] private int Copy(int n) => throw new NotSupportedException();
            [Unique] private int Bonus() => Copy(value);
            [ModifyReturnValue("Read")] private int Add(int result) => result + Bonus();
        }
        [Mixin(typeof(Box<int>))]
        public static class Extra
        {
            [Inject("Set", At.Head, CaptureInstance=true)]
            public static void Change(Box<int> self, ref int item, CallbackRef<int> info) => item += self.Read();
            [ModifyReturnValue("Echo", GenericArguments = new[]{typeof(string)})]
            public static string Text(string n) => n + "!";
            [ModifyExpressionValue("Raw", typeof(Box<int>), "Field", Kind=At.Field)]
            public static int Raw(int n) => n + 10;
            [ModifyArg("Via", typeof(Pass), "Id", 0, CallGenericArguments=new[]{typeof(int)})]
            public static int Arg(int n) => n * 4;
            [Inject("Two", At.Head, GenericArguments=new[]{typeof(string)}, Cancellable=true)]
            public static void Cancel(string item, int seed, CallbackInfo<int> info) => info.CancelWith(item.Length+seed);
            [ModifyReturnValue("Pair")] public static int[] Pair(int[] n) => new[]{n[0]+1};
            [ModifyReturnValue("List")] public static List<int> Many(List<int> n) { n.Add(2); return n; }
            [ModifyReturnValue("Mirror")] public static int Mirror(int n) => n * 3;
            [Inject("Safe", At.Return)] public static void Safe(CallbackInfo<int> info) => info.ReturnValue += 6;
            [ModifyReturnValue("Label")] public static string Label(string n) => n + ".";
            [ModifyReturnValue("ByValue", ParameterTypes = new[]{typeof(int)})]
            public static int Overload(int n) => n + 4;
        }
        [Mixin(typeof(Box<string>))]
        public static class Words
        {
            [ModifyReturnValue("Read")] public static string Word(string result) => result + "?";
            [ModifyReturnValue("Echo", GenericArguments = new[]{typeof(string)})]
            public static string WordEcho(string n) => n + "*";
        }
        [Mixin(typeof(Box<int>),typeof(Box<string>))]
        public static class Shared
        {
            [Group("each", Max=1)]
            [ModifyReturnValue("Price")] public static int Discount(int n) => n - 2;
        }
        [Mixin(typeof(Pass))]
        public static class Patch
        {
            [ModifyReturnValue("Tag", GenericArguments = new[]{typeof(string)})]
            [AlsoTarget("Tag", GenericArguments = new[]{typeof(int)})]
            public static int Tag(int n) => n + 8;
            [ModifyReturnValue("Chain", GenericArguments = new[]{typeof(int)}, Order=1)]
            public static int First(int n) => n + 4;
            [ModifyReturnValue("Chain", GenericArguments = new[]{typeof(int)}, Order=2)]
            public static int Last(int n) => n * 2;
            [ModifyReturnValue("Second", GenericArguments = new[]{typeof(int),typeof(string)})]
            public static string Second(string n) => n + "-second";
            [ModifyReturnValue("Recur", GenericArguments = new[]{typeof(int)})]
            public static int Recur(int n) => n+1;
            [ModifyReturnValue("Tag", GenericArguments = new[]{typeof(object)}, Order=5)]
            public static int Other(int n) => n + 2;
            [ModifyReturnValue("Val", GenericArguments = new[]{typeof(int)})]
            [AlsoTarget("Ref", GenericArguments = new[]{typeof(List<int>)})]
            [AlsoTarget("Limit", GenericArguments = new[]{typeof(string)})]
            public static int Constrained(int n) => n * 2;
            [ModifyReturnValue("Maybe", GenericArguments = new[]{typeof(int)})]
            public static int? Maybe(int? n) => n ?? 12;
            [ModifyReturnValue("Pick", GenericArguments = new[]{typeof(string)}, ParameterTypes=new[]{typeof(string)})]
            public static string Pick(string n) => n + "^";
            [ModifyReturnValue("Pick")]
            public static string Plain(string n) => n + "plain";
            [ModifyReturnValue("Score", GenericArguments = new[]{typeof(int)})]
            public static int Hash(int value) => value + 3;
            [ModifyArgs("Batch", typeof(Pass), "Id", CallGenericArguments=new[]{typeof(int)})]
            public static void Batch(ref int item) => item *= 2;
            [WrapOperation("Wrapped", typeof(Pass), "Id", CallGenericArguments=new[]{typeof(int)})]
            public static int Wrap(int item, Func<int,int> original) => original(item+5);
            [Inject("Selected", At.Invoke, Owner=typeof(Pass), Member="Id", CallGenericArguments=new[]{typeof(string)}, Allow=2)]
            [AlsoAt(At.Invoke, Owner=typeof(Pass), Member="Id", CallGenericArguments=new[]{typeof(int)})]
            public static void See() => Visits++;
            public static int Visits;
            [Inject("Selected", At.Return)] public static void Done(CallbackInfo<int> info) => info.ReturnValue += Visits;
            [Redirect("Field", typeof(Box<int>), "Field", FieldAccess.Read)]
            public static int Field(Box<int> box) => 38;
            [ModifyArg("Run", typeof(Pass), "Id", 0, CallGenericArguments=new[]{typeof(int)}, CallParameterTypes=new[]{typeof(int)})]
            public static int Input(int n) => n + 3;
            [ModifyExpressionValue("Run", typeof(Pass), "Id", CallGenericArguments=new[]{typeof(string)})]
            public static string Output(string n) => n + ".";
            [ModifyExpressionValue("Read", typeof(Box<int>), "Read")]
            public static int More(int n) => n + 5;
            [Redirect("Use", typeof(Box<string>), "Echo", CallGenericArguments=new[]{typeof(int)})]
            public static int Instead(Box<string> box, int item) => item * 10;
        }
        """;

    public static WeaveResult ForVerification(Fixture f)
    {
        var host = f.Component("generic", "GenericHost", Host);
        return MixinWeaver.Weave(host, f.Component("generic", "ClosedRules", Rules, host));
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var host = f.Component("generic", "GenericHost", Host);
        var rules = f.Component("generic", "ClosedRules", Rules, host);
        var result = new Lazy<WeaveResult>(() => MixinWeaver.Weave(host, rules));
        void Verify(string label, object expected, Func<Type, Type, object?> run) => test("Closed " + label, () =>
        {
            using var runtime = new MixinRuntime(result.Value);
            var actual = run(runtime.Host.GetType("Box`1")!, runtime.Host.GetType("Pass")!);
            if (!Equals(expected, actual)) throw new Exception($"Expected '{expected}', got '{actual}'");
        });
        static object? Call(Type box, object value, string name, params object[] args)
        {
            var type = box.MakeGenericType(value.GetType());
            return type.GetMethod(name, args.Select(a => a.GetType()).ToArray())!
                .Invoke(Activator.CreateInstance(type, value), args);
        }
        static object? Echo(Type box, object value, object item)
        {
            var type = box.MakeGenericType(value.GetType());
            return type.GetMethod("Echo")!.MakeGenericMethod(item.GetType()).Invoke(Activator.CreateInstance(type, value), [item]);
        }
        static object? Invoke(Type pass, string name, Type arg, params object?[] args) =>
            pass.GetMethods().Single(m => m.Name == name && m.IsGenericMethod)
                .MakeGenericMethod(arg).Invoke(null, args);
        Verify("Shadow field, method and unique", 8, (box, _) => Call(box, 4, "Read"));
        Verify("reference return", "ok?", (box, _) => Call(box, "ok", "Read"));
        Verify("fallback value type", 7L, (box, _) => Call(box, 7L, "Read"));
        Verify("fallback shared reference code", true, (box, _) =>
        {
            var reference = new object();
            return ReferenceEquals(reference, Call(box, reference, "Read"));
        });
        Verify("ref argument plus receiver and self call", 18, (box, _) => Call(box, 3, "Set", 3));
        Verify("owner and method", "go!", (box, _) => Echo(box, 3, "go"));
        Verify("second owner same method", "go*", (box, _) => Echo(box, "x", "go"));
        Verify("method fallback", 3, (box, _) => Echo(box, "x", 3));
        Verify("owner fallback", "go", (box, _) => Echo(box, 3L, "go"));
        Verify("generic array", 6, (box, _) => ((int[])Call(box, 0, "Pair", new int[] { 5 })!)[0]);
        Verify("nested generic collection", 2, (box, _) => ((List<int>)Call(box, 0, "List", new List<int> { 1 })!).Count);
        Verify("static generic class member", 12, (box, _) => Call(box, 0, "Mirror", 4));
        Verify("catch and default", 6, (box, _) => Call(box, 7, "Safe", true));
        Verify("try and finally", 1, (box, _) =>
        {
            Call(box, 7, "Safe", false);
            return box.MakeGenericType(typeof(int)).GetField("Count")!.GetValue(null);
        });
        Verify("ldtoken type", "Int32.", (box, _) => Call(box, 0, "Label"));
        Verify("substituted overload", 5, (box, _) => Call(box, 0, "ByValue", 1));
        Verify("unselected overload", 2, (box, _) => Call(box, 0, "ByValue", 1d));
        Verify("two target classes", 3, (box, _) => Call(box, "x", "Price"));
        Verify("AlsoTarget with distinct arguments", 9, (_, p) => Invoke(p, "Tag", typeof(int)));
        Verify("reference argument guard", 9, (_, p) => Invoke(p, "Tag", typeof(string)));
        Verify("object is distinct from string", 3, (_, p) => Invoke(p, "Tag", typeof(object)));
        Verify("unused argument fallback", 1, (_, p) => Invoke(p, "Tag", typeof(Uri)));
        Verify("struct constraint", 4, (_, p) => Invoke(p, "Val", typeof(int)));
        Verify("class and new constraints", 6, (_, p) => Invoke(p, "Ref", typeof(List<int>)));
        Verify("generic interface constraint", 8, (_, p) => Invoke(p, "Limit", typeof(string)));
        Verify("nullable null", 12, (_, p) => Invoke(p, "Maybe", typeof(int), (object?)null));
        Verify("nullable value", 8, (_, p) => Invoke(p, "Maybe", typeof(int), 8));
        Verify("generic overload", "ok^", (_, p) => Invoke(p, "Pick", typeof(string), "ok"));
        Verify("ordinary overload", "okplain", (_, p) => p.GetMethods().Single(m => m.Name == "Pick" && !m.IsGenericMethod).Invoke(null, ["ok"]));
        Verify("constrained prefix", 15, (_, p) => Invoke(p, "Score", typeof(int), 12));
        Verify("field read on the selected class", 10, (box, _) => Call(box, 3, "Raw"));
        Verify("closed method call inside projection", 12, (box, _) => Call(box, 0, "Via", 3));
        Verify("head cancellation with both parameter kinds", 5, (box, _) =>
        {
            var type = box.MakeGenericType(typeof(int));
            return type.GetMethod("Two")!.MakeGenericMethod(typeof(string)).Invoke(Activator.CreateInstance(type, 1), ["hi", 3]);
        });
        Verify("ModifyArgs uses concrete stack slots", 12, (_, p) => p.GetMethod("Batch")!.Invoke(null, null));
        Verify("WrapOperation preserves MethodSpec", 8, (_, p) => p.GetMethod("Wrapped")!.Invoke(null, null));
        Verify("Invoke with AlsoAt", 6, (_, p) => p.GetMethod("Selected")!.Invoke(null, null));
        Verify("Redirect generic owner field", 38, (_, p) => p.GetMethod("Field")!.Invoke(null, null));
        Verify("method call argument and expression", 8, (_, p) => p.GetMethod("Run")!.Invoke(null, null));
        Verify("generic owner call", 11, (_, p) => p.GetMethod("Read")!.Invoke(null, null));
        Verify("generic owner plus method redirect", 30, (_, p) => p.GetMethod("Use")!.Invoke(null, null));
        Verify("ordered chain shares one helper", 14, (_, p) => Invoke(p, "Chain", typeof(int)));
        Verify("recursive calls enter the original MethodDef", 5, (_, p) => Invoke(p, "Recur", typeof(int), 1, 3));
        Verify("second method type argument", "a-second", (_, p) =>
            p.GetMethod("Second")!.MakeGenericMethod(typeof(int), typeof(string)).Invoke(null, [1, "a"]));
        Verify("reversed arguments fall back", 9, (_, p) =>
            p.GetMethod("Second")!.MakeGenericMethod(typeof(string), typeof(int)).Invoke(null, ["a", 9]));
        Verify("concurrent closed dispatch", true, (_, p) =>
        {
            Parallel.For(0, 256, i =>
            {
                var arg = (i % 3) switch { 0 => typeof(string), 1 => typeof(object), _ => typeof(Uri) };
                if ((int)Invoke(p, "Tag", arg)! != ((i % 3) switch { 0 => 9, 1 => 3, _ => 1 }))
                    throw new Exception("Wrong instantiation");
            });
            return true;
        });
        test("Closed deterministic output and guards", () =>
        {
            var again = MixinWeaver.Weave(host, rules);
            var baseline = result.Value.Snapshot();
            if (again.Snapshot().ToJson() != baseline.ToJson() || again.Snapshot().CompareTo(baseline).Findings.Length > 0)
                throw new Exception("Same binding changed");
            var guarded = again.Hooks.Where(h => h.GenericBinding != null).ToArray();
            if (guarded.Select(h => h.GenericBinding!.Helper).Distinct().Count() != guarded.Length - 1)
                throw new Exception("Unexpected shared helper count");
        });
        test("Closed plan round trip", () => PlanSnapshot.Parse(result.Value.Snapshot().ToJson()));
        test("Analyzer resolves closed signatures and overloads", () => f.AnalyzeSource(null, Rules, host));
        AdditionalChecks(f, test, host, result);
    }

    private static void AdditionalChecks(Fixture f, Action<string, Action> test, string host, Lazy<WeaveResult> result)
    {
        static string Source(string owner, string body) => $"using System; using System.Collections.Generic; using Astra.Mixin; " +
            $"[Mixin(typeof({owner}))] public class Changes {{ {body} }}";
        static string Tag(string name, string args) =>
            $"[ModifyReturnValue(\"{name}\", GenericArguments = new[]{{{args}}})] public static int Add(int n) => n+1;";

        void Reject(string label, string code, string owner, string body, string? analyzer = null)
        {
            string source = Source(owner, body);
            test("Closed reject " + label, () =>
            {
                var mod = f.Component("bad-generic", "InvalidBinding", source, host);
                try { MixinWeaver.Weave(host, mod); }
                catch (MixinException e) when (e.Code == code) { return; }
                throw new Exception($"Expected {code}");
            });
            if (analyzer != null) test("Analyzer rejects " + label, () => f.AnalyzeSource(analyzer, source, host));
        }
        test("Closed binding change requires baseline review", () =>
        {
            PlanSnapshot Plan(string argument)
            {
                var file = f.Component("changed-generic", "RuleUpdate", Source("Pass", Tag("Tag", argument)), host);
                return MixinWeaver.Weave(host, file).Snapshot();
            }
            var old = Plan("typeof(int)");
            var current = Plan("typeof(long)");
            if (!current.CompareTo(old).Findings.Any(finding => finding.Code == "AM335" && finding.Severity == FindingSeverity.Review))
                throw new Exception("Missing AM335");
        });
        const string price = """[ModifyReturnValue("Price")] public static int Add(int n) => n+1;""";
        Reject("open target", "AM330", "Box<>", price, "ASA030");
        Reject("arity", "AM331", "Pass", Tag("Tag", "typeof(int),typeof(long)"), "ASA033");
        Reject("open type argument", "AM330", "Pass", Tag("Tag", "typeof(List<>)"), "ASA033");
        Reject("ref struct type argument", "AM330", "Pass", Tag("Tag", "typeof(Span<int>)"), "ASA033");
        Reject("void argument", "AM330", "Pass", Tag("Tag", "typeof(void)"), "ASA033");
        Reject("empty list", "AM331", "Pass", Tag("Tag", "").Replace("new[]", "new Type[]"), "ASA033");
        Reject("no generic overload", "AM331", "Box<int>", Tag("Price", "typeof(int)"), "ASA033");
        Reject("struct constraint", "AM332", "Pass", Tag("Val", "typeof(string)"));
        Reject("nullable struct", "AM332", "Pass", Tag("Val", "typeof(int?)"));
        Reject("class constraint", "AM332", "Pass", Tag("Ref", "typeof(int)"));
        Reject("new constraint", "AM332", "Pass", Tag("Ref", "typeof(string)"));
        Reject("interface constraint", "AM332", "Pass", Tag("Limit", "typeof(object)"));
        Reject("optional invalid constraint", "AM332", "Pass", Tag("Limit", "typeof(object)").Replace("GenericArguments", "Require=0, GenericArguments"));
        Reject("unselected generic definition", "AM121", "Pass", price.Replace("Price", "Tag"), "ASA033");
        Reject("ref parameter", "AM121", "Box<int>", price.Replace("Price", "Ref"));
        Reject("wrong closed result", "AM128", "Box<string>", price.Replace("Price", "Read"));
        Reject("nonmatching shadow", "AM171", "Box<string>", "[Shadow] private int value; " + price);
        Reject("layout change", "AM333", "Box<int>", "[Unique] private int state; " + price);
        Reject("overwrite all owners", "AM333", "Box<int>", """[Overwrite] private int Price() => 3;""");
        Reject("whole method wrapper", "AM333", "Box<int>",
            """[WrapMethod("Price")] public static int More(Box<int> box, Func<Box<int>,int> next) => 0;""");
        Reject("unqualified generic call", "AM131", "Pass",
            """[ModifyArg("Run",typeof(Pass),"Id",0)] public static int Add(int i) => i+1;""");
        Reject("wrong call arguments", "AM131", "Pass",
            """[ModifyArg("Run",typeof(Pass),"Id",0,CallGenericArguments=new[]{typeof(long)})] public static int Add(int i) => i+1;""");
        Reject("generic arguments on field", "AM334", "Box<int>",
            """[Inject("Raw",At.Field,Owner=typeof(Box<int>),Member="Field",CallGenericArguments=new[]{typeof(int)})] public static void Add() {}""", "ASA033");
        void Tamper(string label, Func<GenericBindingReport, GenericBindingReport?> change) => test("Closed baseline rejects " + label, () =>
        {
            var plan = PlanSnapshot.Parse(result.Value.Snapshot().ToJson());
            int i = Array.FindIndex(plan.Hooks, h => h.GenericBinding is { TypeArguments.Length: > 0, MethodArguments.Length: > 0 });
            var hook = plan.Hooks[i];
            plan.Hooks[i] = hook with { GenericBinding = change(hook.GenericBinding!) };
            try { PlanSnapshot.Parse(plan.ToJson()); }
            catch (MixinException e) when (e.Code == "AM160") { return; }
            throw new Exception("Expected invalid snapshot");
        });
        Tamper("missing binding", _ => null);
        Tamper("renamed helper", b => b with { Helper = "Other" });
        Tamper("changed owner", b => b with { TypeArguments = ["[Host]Other"] });
        Tamper("changed method", b => b with { MethodArguments = ["[Host]Other"] });
        Tamper("changed definition", b => b with { Definition = "fake" });
    }
}
