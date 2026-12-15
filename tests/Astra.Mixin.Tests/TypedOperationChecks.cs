using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class TypedOperationChecks
{
    private const string Source = """
        using System;
        public class Model
        {
            public int Rate = 7;
            public static int Count;
            public static int Global;
            public static int Calls() => Count;
            static int Produce(int value) { Count++; return value; }
            static int Twice(int value) => value * 2;
            static void Keep(ref int value) {}
            static void Mark() {}
            public static int Scoped(int n)
            {
                int left = Twice(n);
                int right = Twice(n+1);
                Mark();
                Keep(ref left);
                Keep(ref right);
                return left + right;
            }
            public static int Reuse(int n)
            {
                int a = Twice(n);
                Mark();
                Keep(ref a);
                int b = Twice(a);
                Mark();
                Keep(ref b);
                return b;
            }
            public static int Both(int n)
            {
                int x = Twice(n);
                Keep(ref x);
                x = Twice(x);
                Keep(ref x);
                return x;
            }
            public static int Loop(int n)
            {
                int local = n;
                while (n-- > 0) { Mark(); local++; }
                return local;
            }
            public static int LoadField(bool missing) => 1 + (missing ? null : new Model()).Rate;
            public static int StoreField(bool missing)
            {
                var model = missing ? null : new Model();
                model.Rate = Produce(8);
                return model.Rate;
            }
            public static int ReadGlobal() => Global;
            public static int WriteGlobal(int x) { Global = x; return Global; }
            public static int Init() => Initial.Value;
            public static int Read(int index) => 10 + new int[] { 6 }[Produce(index)];
            public static int Write(int index)
            {
                var a = new int[1];
                a[Produce(index)] = Produce(5);
                return a[0];
            }
            public static int Missing(int[] data, int i) => data[i];
            public static int NullRead() => Missing(null, 0);
            public static void NullWrite(int[] data) => data[0] = Produce(1);
            public static void Trigger() => NullWrite(null);
            public static int Wide(int[] data, nint index) => data[index];
            public static string Label(string[] data) => data[0];
            public static long Large() => 1234567890123L;
            public static double Real() => 3.25d;
            public static float Minus() => -0.0f;
            public static float Plus() => 0.0f;
            public static string Caption() => "private-text";
            public static int Small() => -101;
            public static int Fallback() => -1;
        }
        public static class Initial
        {
            public static int Value;
            static Initial() { Model.Count = 42; Value = 9; }
        }
        """;

    private const string Locals = """
        [ModifyVariable("Scoped", typeof(int), LocalAccess.Store, TypeOrdinal = 1)]
        public static int Add(int n) => n + 10;
        [Inject("Scoped", At.Invoke, Owner = typeof(Model), Member = "Mark")]
        public static void Observe([LocalCapture(typeof(int), TypeOrdinal = 0)] int a,
            [LocalCapture(typeof(int), TypeOrdinal = 1)] int b) => Model.Count = a * 100 + b;
        """;
    private const string Values = """
        [ModifyConstant("Large", 1234567890123L)] public static long A(long x) => x + 1;
        [ModifyConstant("Real", 3.25d)] public static double B(double x) => x * 2;
        [ModifyConstant("Minus", -0.0f)] public static float C(float x) => 9.5f;
        [ModifyConstant("Caption", "private-text")] public static string D(string x) => x + "!";
        [ModifyConstant("Small", -101)] public static int E(int x) => -x;
        [ModifyConstant("Fallback", -1)] public static int F(int x) => x * 10;
        """;
    private const string Fields = """
        [Redirect("LoadField", typeof(Model), "Rate", FieldAccess.Read)]
        public static int Read(Model m) { Model.Count += 10; return m.Rate + 2; }
        [ModifyExpressionValue("LoadField", typeof(Model), "Rate", Kind = At.Field)]
        public static int AfterRead(int value) => value * 2;
        [Redirect("StoreField", typeof(Model), "Rate", FieldAccess.Write)]
        public static void Write(Model m, int value) { Model.Count += 10; m.Rate = value * 2; }
        [Redirect("ReadGlobal", typeof(Model), "Global", FieldAccess.Read)]
        public static int ReadGlobal() => 13;
        [Redirect("WriteGlobal", typeof(Model), "Global", FieldAccess.Write)]
        public static void WriteGlobal(int n) => Model.Global = n + 5;
        [Redirect("Init", typeof(Initial), "Value", FieldAccess.Read)]
        public static int ReadInitial() => Model.Count;
        """;
    private const string Arrays = """
        [Redirect("Read", typeof(int[]), ArrayAccess.Read)]
        public static int Get(int[] array, int index) { Model.Count += 10; return array[index] + 2; }
        [ModifyArray("Read", typeof(int[]), ArrayAccess.Read)]
        public static int After(int[] array, int index, int n) => n * 3 + array[index];
        [ModifyArray("Write", typeof(int[]), ArrayAccess.Write)]
        public static int Before(int n) => n + 1;
        [Redirect("Write", typeof(int[]), ArrayAccess.Write)]
        public static void Put(int[] array, int index, int n) { Model.Count += 10; array[index] = n * 2; }
        [Redirect("Missing", typeof(int[]), ArrayAccess.Read)]
        [AlsoTarget("Wide")]
        public static int Replacement(int[] array, int index) { Model.Count += 20; return 5; }
        [Redirect("NullWrite", typeof(int[]), ArrayAccess.Write)]
        public static void NoStore(int[] array, int index, int n) => Model.Count += 20;
        [Redirect("Label", typeof(string[]), ArrayAccess.Read)]
        public static string Replace(string[] array, int index) => array[index] + "!";
        """;

    private sealed class World(Fixture f, string directory)
    {
        public string Host { get; } = f.Component(directory, "TypedHost", Source);
        private int _counter;
        public string Mod(string body) => f.Component(directory, "TypedMod" + _counter++, $$"""
            using Astra.Mixin;
            [Mixin(typeof(Model))]
            public static class Patch { {{body}} }
            """, Host);
        public WeaveResult Apply(string body) => MixinWeaver.Weave(Host, Mod(body));
    }

    internal static WeaveResult ForVerification(Fixture f) =>
        new World(f, "typed-il").Apply(string.Join("\n", Locals, Values, Fields, Arrays));

    private static void Equal(object expected, object? actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}.");
    }
    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MixinException e) when (e.Code == code) { return; }
        throw new Exception($"Expected {code}.");
    }

    internal static void Register(Fixture f, Action<string, Action> test)
    {
        var w = new World(f, "typed-ops");
        static PlanSnapshot Parse(WeaveResult image) => PlanSnapshot.Parse(image.Snapshot().ToJson());
        static int Count(MixinRuntime r) => (int)Call(r, "Calls")!;

        foreach (var (name, value) in new (string, object)[]
        {
            ("Large", 1234567890124L), ("Real", 6.5d), ("Minus", 9.5f),
            ("Caption", "private-text!"), ("Small", 101), ("Fallback", -10)
        })
            test($"Typed constant transform {name}", () =>
            {
                var image = w.Apply(Values);
                var plan = Parse(image);
                Equal(false, plan.ToJson().Contains("private-text"));
                using var r = new MixinRuntime(image);
                Equal(value, Call(r, name));
            });

        test("Float sign bit preserves positive zero", () =>
            Reject("AM131", () => w.Apply(Values.Replace("Minus", "Plus"))));
        test("Exact literal matching does not coerce between double and float", () =>
            Reject("AM131", () => w.Apply("""[ModifyConstant("Real", 3.25f)] public static float F(float x) => x;""")));
        test("String matching remains ordinal", () => Reject("AM131", () => w.Apply(Values.Replace("private-text", "Private-text"))));
        test("Typed constants compose before the caller consumes a result", () =>
        {
            using var r = new MixinRuntime(w.Apply(Values + """

                [ModifyConstant("Real", 3.25d, Order=1)] public static double More(double x) => x + 1;
                """));
            Equal(7.5d, Call(r, "Real"));
        });

        test("Two simultaneous slots have independent type ordinals for capture and transformation", () =>
        {
            var image = w.Apply(Locals);
            var plan = Parse(image);
            var stores = plan.Hooks.Single(h => h.LocalIndex != null);
            Equal(1, stores.LocalIndex);
            Equal(1, stores.LocalTypeOrdinal);
            var captures = plan.Hooks.Single(h => h.Point == HookKind.Invoke).CapturedLocals;
            Equal(true, captures.Select(c => c.TypeOrdinal).SequenceEqual(new int?[] { 0, 1 }));
            using var r = new MixinRuntime(image);
            Equal(20, Call(r, "Scoped", 2));
            Equal(416, Count(r));
        });
        test("Local inspection shows load, store and liveness before and after a store", () =>
        {
            var view = LocalInspection.Inspect(w.Host, "Model", "Scoped").Single();
            var store = view.Sites.Single(i => i.StoredLocal == 1);
            Equal(true, store.Live.SequenceEqual([0]));
            Equal(true, store.LiveAfter.SequenceEqual([0, 1]));
            Equal(true, view.Sites.Any(i => i.LoadedLocal == 1));
            Equal(0, view.Sites.Last().Live.Length);
        });
        test("TypeOrdinal selects a slot before Ordinal selects its second store", () =>
        {
            using var r = new MixinRuntime(w.Apply("""
                [ModifyVariable("Both", typeof(int), LocalAccess.Store, TypeOrdinal = 0, Require = 2, Ordinal = 1)]
                public static int Add(int x) => x + 1;
                """));
            Equal(9, Call(r, "Both", 2));
        });
        test("A slice can resolve a unique type despite two original slots", () =>
        {
            var plan = Parse(w.Apply("""
                [Slice(FromOwner=typeof(Model), From="Twice", FromOrdinal=1)]
                [ModifyVariable("Scoped", typeof(int), LocalAccess.Store)]
                public static int Change(int x) => x + 1;
                """));
            Equal(1, plan.Hooks.Single().LocalIndex);
            Equal(-1, plan.Hooks.Single().LocalTypeOrdinal);
        });
        test("Unique typed loads are transformed at the selected read", () =>
        {
            using var r = new MixinRuntime(w.Apply("""
                [ModifyVariable("Scoped", typeof(int), LocalAccess.Load, TypeOrdinal=0)]
                public static int Add(int x) => x + 100;
                """));
            Equal(110, Call(r, "Scoped", 2));
        });
        test("InvokeAssign captures the selected live local after the transformed store", () =>
        {
            var image = w.Apply("""
                [ModifyVariable("Both", typeof(int), LocalAccess.Store, Require=2)]
                public static int Change(int n) => n + 1;
                [Inject("Both", At.InvokeAssign, Owner=typeof(Model), Member="Twice", Require=2)]
                public static void Save([LocalCapture(typeof(int))] int n) => Model.Count += n;
                """);
            Equal(-1, Parse(image).Hooks.Single(h => h.Point == HookKind.InvokeAssign).CapturedLocals[0].TypeOrdinal);
            using var r = new MixinRuntime(image);
            Equal(11, Call(r, "Both", 2));
            Equal(16, Count(r));
        });
        const string Live = """
            [Inject("Reuse", At.Invoke, Owner=typeof(Model), Member="Mark", Require=2)]
            public static void Save([LocalCapture(typeof(int))] int n) => Model.Count = n;
            """;
        test("A dead assigned value does not compete with a live slot", () =>
        {
            var image = w.Apply(Live.Replace("Require=2", "Require=2, Ordinal=1"));
            Equal(1, Parse(image).Hooks.Single().CapturedLocals[0].Index);
            using var r = new MixinRuntime(image);
            Equal(12, Call(r, "Reuse", 3));
            Equal(12, Count(r));
        });
        test("Typed capture refuses silent changes of slot across sites", () => Reject("AM281", () => w.Apply(Live)));
        test("Typed capture respects backward edges", () =>
        {
            using var r = new MixinRuntime(w.Apply(Live.Replace("Reuse", "Loop").Replace("Require=2", "Require=1")));
            Equal(6, Call(r, "Loop", 3));
            Equal(5, Count(r));
        });
        test("An optional typed access can have no candidates", () =>
        {
            var image = w.Apply(Values + """

                [ModifyVariable("Scoped", typeof(string), LocalAccess.Load, Require=0)]
                public static string Missing(string s) => s;
                """);
            Equal(0, Parse(image).Selections.Single(s => s.Method == "Scoped").Selected);
        });

        foreach (var (name, input, expected, calls) in new (string, object[], object, int)[]
        {
            ("LoadField", [false], 19, 10), ("StoreField", [false], 16, 11),
            ("ReadGlobal", [], 13, 0), ("WriteGlobal", [2], 7, 0), ("Init", [], 42, 42),
            ("Read", [0], 40, 11), ("Write", [0], 12, 12), ("Label", [new[] {"text"}], "text!", 0),
            ("Wide", [new int[1], (nint)0], 5, 20)
        })
            test($"Redirect {name} preserves evaluation and dispatches exactly once", () =>
            {
                var result = w.Apply(Fields + "\n" + Arrays);
                var plan = Parse(result);
                Equal(11, plan.Hooks.Count(h => h.Point == HookKind.Redirect)); // Five fields, six array sites including AlsoTarget.
                using var r = new MixinRuntime(result);
                Equal(expected, Call(r, name, input));
                Equal(calls, Count(r));
            });

        foreach (var (name, input, calls) in new (string, object[], int)[]
        {
            ("LoadField", [true], 0), ("StoreField", [true], 1),
            ("NullRead", [], 0), ("Trigger", [], 1)
        })
            test($"Redirect {name} preserves null failure after argument evaluation", () =>
            {
                using var r = new MixinRuntime(w.Apply(Fields + "\n" + Arrays));
                try { Call(r, name, input); }
                catch (NullReferenceException) { Equal(calls, Count(r)); return; }
                throw new Exception("Missing null check.");
            });
        foreach (var name in new[] { "Read", "Write", "Wide" })
            foreach (var index in new long[] { -1, 1, int.MaxValue, 1L << 32 })
            {
                if (index > int.MaxValue && (name != "Wide" || IntPtr.Size != 8)) continue;
                test($"Redirect {name} rejects out-of-range index {index} before dispatch", () =>
                {
                    using var r = new MixinRuntime(w.Apply(Arrays));
                    object[] args = name == "Wide" ? [new int[1], (nint)index] : [(int)index];
                    try { Call(r, name, args); }
                    catch (IndexOutOfRangeException) { Equal(name == "Read" ? 1 : name == "Write" ? 2 : 0, Count(r)); return; }
                    throw new Exception("Missing bounds check.");
                });
            }

        foreach (var (code, body) in new (string, string)[]
        {
            ("AM130", """[ModifyConstant("Large", 1234567890123L)] public static double X(double n) => n;"""),
            ("AM130", """[ModifyConstant("MissingMethod", null, Require=0)] public static string X(string n) => n;"""),
            ("AM139", """[ModifyVariable("Scoped", typeof(long), LocalAccess.Load)] public static int X(int n) => n;"""),
            ("AM139", """[ModifyVariable("Scoped", 0, LocalAccess.Load, TypeOrdinal=0)] public static int X(int n) => n;"""),
            ("AM280", """[ModifyVariable("Scoped", typeof(int), LocalAccess.Load, Require=0)] public static int X(int n) => n;"""),
            ("AM280", Locals.Replace("TypeOrdinal = 1)]", "TypeOrdinal = 3)]")),
            ("AM280", Live.Replace("Reuse", "Scoped").Replace("Require=2", "Require=1")),
            ("AM210", Locals.Replace("typeof(int), TypeOrdinal = 0", "1")),
            ("AM210", Live.Replace("typeof(int)", "typeof(long)")),
            ("AM282", Fields.Replace("int Read(Model m)", "int Read()").Replace("m.Rate + 2", "9")),
            ("AM282", Fields.Replace("int ReadGlobal()", "long ReadGlobal()")),
            ("AM282", Fields.Replace("WriteGlobal(int n) => Model.Global = n", "WriteGlobal(long n) => Model.Global = (int)n")),
            ("AM282", Fields.Replace("FieldAccess.Read", "(FieldAccess)33")),
            ("AM282", """[Redirect("Read", typeof(int[]), ArrayAccess.Read, CallParameterTypes=new[]{typeof(int)})] public static int X(int[] a, int i) => i;"""),
            ("AM282", """[Redirect("Write", typeof(int[]), (ArrayAccess)3)] public static void X(int[] a, int i, int n) {}"""),
            ("AM282", """[Redirect("Read", typeof(int[,]), ArrayAccess.Read)] public static int X(int[,] a, int i) => i;"""),
            ("AM282", """[Redirect("Read", typeof(int[]), ArrayAccess.Read)] public static int X(int[] a, long i) => 0;"""),
            ("AM282", """[Redirect("Write", typeof(int[]), ArrayAccess.Write)] public static int X(int[] a, int i, int n) => n;"""),
            ("AM282", """[Redirect("NotHere", typeof(int[]), ArrayAccess.Write, Require=0)] public static void X(int n) {}""")
        })
            test($"Reject {code} for {body.Split('\n')[0]}", () => Reject(code, () => w.Apply(body)));

        foreach (var body in new[] { Arrays, Fields })
            test($"Competing redirects block all matching sites in {body.Split('\n')[0]}", () =>
            {
                var a = w.Mod(body);
                var b = w.Mod(body);
                Reject("AM134", () => MixinWeaver.Weave(w.Host, a, b));
                var report = MixinWeaver.Audit(new(w.Host, [b, a], []));
                Equal(body == Arrays ? 6 : 5, report.Findings.Count(x => x.Code == "AM134" && x.Participants.Length == 2));
            });
        foreach (string change in new[] { "type", "index", "access", "operation", "literal", "capture", "array" })
            test($"schema 17 rejects inconsistent {change} metadata", () =>
            {
                var plan = Parse(w.Apply(string.Join("\n", Values, Fields, Locals, Arrays)));
                int n = Array.FindIndex(plan.Hooks, h => h.Point == HookKind.ModifyVariable);
                var row = plan.Hooks[n];
                switch (change)
                {
                    case "type": plan.Hooks[n] = row with { LocalTypeOrdinal = -2 }; break;
                    case "index": plan.Hooks[n] = row with { LocalIndex = 0 }; break;
                    case "access":
                        n = Array.FindIndex(plan.Hooks, h => h.Access == FieldAccess.Write);
                        plan.Hooks[n] = plan.Hooks[n] with { Access = FieldAccess.Read }; break;
                    case "operation":
                        n = Array.FindIndex(plan.Hooks, h => h.Operation == At.ArrayWrite);
                        plan.Hooks[n] = plan.Hooks[n] with { Operation = At.ArrayRead }; break;
                    case "capture":
                        var captures = plan.Hooks.Single(h => h.CapturedLocals.Length > 0).CapturedLocals;
                        captures[0] = captures[0] with { TypeOrdinal = 888 }; break;
                    case "literal":
                        n = Array.FindIndex(plan.Selections, s => s.Method == "Large");
                        plan.Selections[n] = plan.Selections[n] with { PointSpec = "long 0" }; break;
                    case "array":
                        n = Array.FindIndex(plan.Hooks, h => h.Operation == At.ArrayRead && h.Point == HookKind.Redirect);
                        plan.Hooks[n] = plan.Hooks[n] with { ArrayType = "[System.Runtime]System.Int64[]" }; break;
                }
                Reject("AM160", () => PlanSnapshot.Parse(plan.ToJson()));
            });

        foreach (var (expected, body) in new (string?, string)[]
        {
            (null, Locals), (null, Arrays), (null, Fields), (null, Values),
            ("ASA027", """[ModifyConstant("Real", 1f)] public static double Wrong(double n) => n;"""),
            ("ASA027", """[ModifyConstant("Caption", null)] public static string Wrong(string n) => n;"""),
            ("ASA028", """[Redirect("Read", typeof(int[]), ArrayAccess.Read)] public static int Wrong(int[] a) => 1;"""),
            ("ASA028", """[Redirect("ReadGlobal", typeof(Model), "Global", FieldAccess.Read)] public static int Wrong(Model m) => 1;"""),
            ("ASA005", """[ModifyVariable("Scoped", typeof(int), LocalAccess.Load, TypeOrdinal=-2)] public static int Wrong(int n) => n;"""),
            ("ASA018", Live.Replace("typeof(int)", "typeof(long)"))
        })
            test($"Analyzer validates {expected ?? "valid"} typed declarations {body.Split('\n')[0]}", () =>
                f.Analyzer(expected, body, hostPath: w.Host));
    }
}
