using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using Mono.Cecil;
using Mono.Cecil.Cil;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class CallbackRefChecks
{
    private const string Mixed = """
        [Inject("Compute", At.Head, Cancellable = true)]
        public static void Enter(ref int n, CallbackRef<int> view)
        {
            if (!view.Cancellable || view.IsCancelled || view.ReturnValue != 0) throw new Exception("stale");
            if (n == -1) { view.Cancel(); return; }
            var copy = view;
            if (n < 0)
            {
                copy.CancelWith(19);
                if (!view.IsCancelled || view.ReturnValue != 19) throw new Exception("lost copy");
                return;
            }
            n++;
        }
        [Inject("Compute", At.Return, Order = 0)]
        public static void ObjectFirst(CallbackInfo<int> info) => info.ReturnValue *= 2;
        [Inject("Compute", At.Return, Order = 1, Cancellable = true)]
        public static void Exit(int n, CallbackRef<int> view)
        {
            if (view.IsCancelled || !view.Cancellable) throw new Exception("stale");
            var copy = view;
            copy.ReturnValue += n;
            if (n == 4) copy.Cancel();
        }
        [ModifyReturnValue("Compute", Order = 2)] public static int Direct(int n) => n + 5;
        [Inject("Compute", At.Return, Order = 3)]
        public static void ObjectLast(CallbackInfo<int> info) => info.ReturnValue *= 3;
        [WrapMethod("Compute")]
        public static int Outside(int n, Func<int,int> next) => next(n) + 100;
        """;

    private const string Merged = """
        using Astra.Mixin;
        [Mixin(typeof(Model))]
        public class Merged {
            [Unique] private int hits;
            [Inject("Instance", At.Return)]
            private void Add(CallbackRef<int> result) => result.ReturnValue += ++hits;
        }
        """;

    private const string Capturing = """
        [Inject("Sum", At.Return)]
        public static void After(int n, [LocalCapture(0)] int due, CallbackRef<int> result)
            => result.ReturnValue += n + due;
        """;

    private const string Host = """
        public class Model
        {
            public static int Count;
            public static int Sum(int n)
            {
                int due = n * 3;
                try { return due + 1; }
                finally { Count = due; }
            }
        }
        """;

    private static WeaveResult ValueTypes(Fixture f)
    {
        string host = f.Component("value/app", "StructHost", """
            public readonly struct Stamp(int a, decimal amount)
            {
                public readonly int Index = a;
                public readonly decimal Amount = amount;
            }
            public class Model
            {
                public static Stamp Read(int n) => new Stamp(n, 3.25m);
                public static int? Maybe(int n) => n;
                public static decimal Price(int n) => n * 0.5m;
            }
            """);
        string mod = f.Component("value/mod", "StructRules", """
            using Astra.Mixin;
            [Mixin(typeof(Model))]
            public static class Sample
            {
                [Inject("Read", At.Head, Cancellable = true)]
                public static void Before(int n, CallbackRef<Stamp> result)
                {
                    if (result.ReturnValue.Index != 0 || result.ReturnValue.Amount != 0m)
                        throw new System.Exception("stale value");
                    if (n == 0) result.Cancel();
                }
                [Inject("Read", At.Return)]
                public static void After(CallbackRef<Stamp> result)
                {
                    var old = result.ReturnValue;
                    result.ReturnValue = new Stamp(old.Index + 4, old.Amount * 2);
                }
                [Inject("Maybe", At.Head, Cancellable = true)]
                public static void Check(int n, CallbackRef<int?> result)
                {
                    if (n == 0) result.CancelWith(null);
                }
                [Inject("Price", At.Return)]
                public static void Price(CallbackRef<decimal> result) => result.ReturnValue += 0.25m;
            }
            """, host);
        return MixinWeaver.Weave(host, mod);
    }

    private static void Equal(object expected, object? actual)
    {
        if (!expected.Equals(actual)) throw new Exception($"Expected {expected}, got {actual}");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    public static WeaveResult[] ForVerification(Fixture f) =>
    [
        MixinWeaver.Weave(f.Host, f.Plugin(Sources.Hooks.Replace("CallbackInfo", "CallbackRef"))),
        MixinWeaver.Weave(f.Host, f.Plugin(Mixed), f.Build("MergedRefVerify", Merged)),
        MixinWeaver.Weave(f.Revision(Host), f.Plugin(Capturing)),
        ValueTypes(f)
    ];

    public static void Register(Fixture f, Action<string, Action> test)
    {
        string source = Sources.Hooks.Replace("CallbackInfo", "CallbackRef");
        var path = f.Plugin(source);
        var plan = MixinWeaver.Weave(f.Host, path);
        void Run(string name, Action<MixinRuntime> action) => test("Stack callbacks: " + name, () =>
        {
            using var context = new MixinRuntime(plan);
            action(context);
        });

        test("Stack callbacks pass analysis with host snapshots and closed return types", () => f.Analyzer(null, source));
        Run("Head return assignment cancels", r => Equal(123, Call(r, "Compute", -2)));
        Run("Head CancelWith returns the requested value", r => Equal(77, Call(r, "Compute", -1)));
        Run("Return cancels the remaining chain", r => Equal(-10, Call(r, "Compute", 1)));
        Run("Head ref and ordered Return", r => Equal(42, Call(r, "Compute", 2)));
        Run("Void cancellation and reuse of a host", r =>
        {
            Call(r, "Touch", -4);
            Equal(0, Call(r, "GetCount"));
            Call(r, "Touch", 9);
            Equal(10, Call(r, "GetCount"));
        });
        Run("Receiver and arguments", r => Equal(28, Call(r, "Instance", 2)));
        Run("Overload and zero inputs", r =>
        {
            Equal(99, Call(r, "Pick", 0));
            Equal("x", Call(r, "Pick", "x"));
            Equal(9, Call(r, "Zero"));
        });
        Run("Distinct returns converge", r =>
        {
            Equal(-2, Call(r, "Many", -2));
            Equal(6, Call(r, "Many", 0));
            Equal(84, Call(r, "Many", 2));
        });
        Run("Normal path runs after finally", r => Equal(9, Call(r, "Guarded", 2)));
        Run("Caught exception runs after finally", r => Equal(3, Call(r, "Guarded", 0)));
        Run("Unhandled exception skips Return", r =>
        {
            Throws<ArgumentException>(() => Call(r, "Guarded", 1));
            Equal(1, Call(r, "GetCount"));
        });
        Run("Each recursive invocation owns its result", r => Equal(41, Call(r, "Nested", 20)));
        Run("Return uses the snapshot after Head", r => Equal(20, Call(r, "Args", 3)));
        Run("Reference return", r => Equal("ABC!", Call(r, "Text", "abc")));
        Run("Constructed return", r => Equal("3,7", string.Join(',', (List<int>)Call(r, "Values")!)));

        test("CallbackRef helpers never box a callback and need no object callback slot", () =>
        {
            using var asm = AssemblyDefinition.ReadAssembly(new MemoryStream(plan.Host.Bytes.ToArray()));
            var body = asm.MainModule.GetType("Model").Methods.Single(m => m.Name == "Compute").Body;
            Equal(3, body.Instructions.Count(i => i.OpCode == OpCodes.Newobj && i.Operand is MethodReference ctor &&
                ctor.DeclaringType is GenericInstanceType t && t.ElementType.FullName == typeof(CallbackRef<>).FullName));
            Equal(0, body.Instructions.Count(i => i.OpCode == OpCodes.Box));
            Equal(0, body.Variables.Count(v => v.VariableType.FullName.Contains("Callback")));
            Equal(1, body.Variables.Count(v => v.VariableType.MetadataType == MetadataType.Boolean));
        });
        test("CallbackRef is byref-like and a default value has no writable result", () =>
        {
            Equal(true, typeof(CallbackRef).IsByRefLike && typeof(CallbackRef<int>).IsByRefLike);
            Throws<InvalidOperationException>(() => default(CallbackRef).Cancel());
            Throws<InvalidOperationException>(() => { _ = default(CallbackRef<int>).ReturnValue; });
            Throws<InvalidOperationException>(() => { CallbackRef<int> value = default; value.ReturnValue = 1; });
        });

        var values = ValueTypes(f);
        test("Stack callback can replace a struct result containing a decimal", () =>
        {
            using var r = new MixinRuntime(values);
            var item = Call(r, "Read", 3)!;
            Equal(7, item.GetType().GetField("Index")!.GetValue(item));
            Equal(6.5m, item.GetType().GetField("Amount")!.GetValue(item));
            var empty = Call(r, "Read", 0)!;
            Equal(0m, empty.GetType().GetField("Amount")!.GetValue(empty));
        });
        test("Stack callback can cancel with a null Nullable result", () =>
        {
            using var r = new MixinRuntime(values);
            Equal(true, Call(r, "Maybe", 0) == null);
            Equal(7, Call(r, "Maybe", 7));
        });
        test("Decimal result, Nullable and custom struct round-trip in schema 17", () =>
        {
            using var r = new MixinRuntime(values);
            Equal(1.75m, Call(r, "Price", 3));
            var snapshot = PlanSnapshot.Parse(values.Snapshot().ToJson());
            Equal(AuditStatus.Ready, values.Snapshot().CompareTo(snapshot).Status);
        });
        var mixed = f.Plugin(Mixed);
        foreach (var (n, expected) in new[] { (-1, 100), (-2, 119), (3, 114), (4, 166) })
            test($"Mixed callback, direct transform and outer wrapper for input {n}", () =>
            {
                using var r = MixinRuntime.Load(f.Host, mixed);
                Equal(expected, Call(r, "Compute", n));
            });
        test("Mixed callback flag and result survive concurrent cancellation", () =>
        {
            using var r = MixinRuntime.Load(f.Host, mixed);
            var run = r.Host.GetType("Model")!.GetMethod("Compute")!.CreateDelegate<Func<int, int>>();
            Parallel.For(0, 10000, i =>
            {
                int n = i % 103 - 2;
                int expected = n switch { -2 => 119, -1 => 100, 3 => 114, _ => 100 + 3 * (3 * n + 10) };
                Equal(expected, run(n));
            });
        });
        test("Flag and value are initialized even for a body without initlocals", () =>
        {
            using var original = AssemblyDefinition.ReadAssembly(f.Host);
            var body = original.MainModule.GetType("Model").Methods.Single(m => m.Name == "Compute").Body;
            body.Variables.Add(new VariableDefinition(original.MainModule.TypeSystem.Int32));
            body.InitLocals = false;
            using var bytes = new MemoryStream();
            original.Write(bytes);
            var host = f.Component("cold", "TestHost", Sources.Host);
            File.WriteAllBytes(host, bytes.ToArray());
            var result = MixinWeaver.Weave(host, mixed);
            using var emitted = AssemblyDefinition.ReadAssembly(new MemoryStream(result.Host.Bytes.ToArray()));
            var inner = emitted.MainModule.GetType("Model").Methods.Single(m => m.Name.StartsWith("<>AstraBody_"));
            Equal(false, inner.Body.InitLocals);
            Equal(true, inner.Body.Instructions.Any(i => i.OpCode == OpCodes.Initobj));
            using var r = new MixinRuntime(result);
            Equal(119, Call(r, "Compute", -2));
            Equal(100, Call(r, "Compute", -1));
        });
        test("Stack and heap variants differ in baseline even with equal IDs", () =>
        {
            string Rule(string kind) => f.Component(kind, "Stable", $$"""
                using Astra.Mixin;
                [Mixin(typeof(Model), Id="result")] public static class Same
                {
                    [Inject("Compute", At.Return)] public static void Apply({{kind}}<int> ci) => ci.ReturnValue *= 2;
                }
                """, f.Host);
            var a = Rule("CallbackInfo");
            var b = Rule("CallbackRef");
            var baseline = MixinWeaver.Weave(f.Host, a).Snapshot();
            var audit = MixinWeaver.Audit(new(f.Host, [b], []), baseline);
            Equal(AuditStatus.Review, audit.Status);
            Equal(true, audit.Findings.Any(e => e.Code == "AM163"));
        });
        test("Merged instance handler receives a by-value stack callback", () =>
        {
            f.AnalyzeSource(null, Merged);
            var mod = f.Build("MergedRef", Merged);
            using var r = MixinRuntime.Load(f.Host, mod);
            var type = r.Host.GetType("Model")!;
            var model = Activator.CreateInstance(type)!;
            Equal(13, type.GetMethod("Instance")!.Invoke(model, [5]));
            Equal(14, type.GetMethod("Instance")!.Invoke(model, [5]));
        });
        test("Return can capture an assigned local before CallbackRef", () =>
        {
            string host = f.Revision(Host);
            f.Analyzer(null, Capturing, hostPath: host);
            using var r = MixinRuntime.Load(host, f.Plugin(Capturing));
            Equal(29, Call(r, "Sum", 4));
        });
        test("Constructor callbacks accept a non-cancellable void view", () =>
        {
            const string ctor = """
                [Inject(Constructors.Static, At.Return)]
                public static void First(CallbackRef view) { if (!view.Cancellable) Model.Count += 10; }
                [Inject(Constructors.Instance, At.Return, CaptureInstance=true)]
                public static void Second(Model self, CallbackRef view) { if (!view.IsCancelled) self.Offset++; }
                """;
            f.Analyzer(null, ctor);
            using var r = MixinRuntime.Load(f.Host, f.Plugin(ctor));
            Equal(11, Call(r, "Instance", 3));
            Equal(10, Call(r, "GetCount"));
        });
        test("An optional missing target validates the stack callback without emitting a method", () =>
        {
            string optional = f.Plugin("""[Inject("Absent", At.Head, Require = 0)] public static void F(CallbackRef<int> ci) {}""");
            var result = MixinWeaver.Weave(f.Host, optional);
            Equal(0, result.Hooks.Count);
            Equal(0, result.Selections.Single().Selected);
        });
        foreach (string category in new[] { "wrong result", "head direct", "head range", "extra receiver",
                     "non-ret exit", "cancel direct", "non-callback flags" })
            test("Plan rejects " + category, () =>
            {
                var snapshot = MixinWeaver.Weave(f.Host, mixed).Snapshot();
                var head = snapshot.Hooks.Single(h => h.Point == HookKind.Head);
                var direct = snapshot.Hooks.Single(h => h.DirectResult);
                var wrapped = snapshot.Hooks.Single(h => h.Point == HookKind.WrapMethod);
                void Replace(HookReport from, HookReport to) => snapshot.Hooks[Array.IndexOf(snapshot.Hooks, from)] = to;
                switch (category)
                {
                    case "wrong result":
                        string invalid = head.Handler.Replace("<System.Int32>", "<System.Int64>");
                        Replace(head, head with { Handler = invalid });
                        for (int i = 0; i < snapshot.Selections.Length; i++)
                            if (snapshot.Selections[i].Handler == head.Handler)
                                snapshot.Selections[i] = snapshot.Selections[i] with { Handler = invalid };
                        break;
                    case "head direct": Replace(head, head with { DirectResult = true }); break;
                    case "head range": Replace(head, head with { Slice = new(0, 0) }); break;
                    case "extra receiver": Replace(head, head with { CaptureReceiver = true }); break;
                    case "non-ret exit":
                        var target = snapshot.Targets.Single();
                        int index = Array.FindIndex(target.Sites, s => s.Instruction == "ret");
                        target.Sites[index] = target.Sites[index] with { Instruction = "nop" };
                        break;
                    case "cancel direct": Replace(direct, direct with { Cancellable = true }); break;
                    case "non-callback flags": Replace(wrapped, wrapped with { DirectResult = true }); break;
                }
                try { PlanSnapshot.Parse(snapshot.ToJson()); }
                catch (MixinException e) when (e.Code == "AM160") { return; }
                throw new Exception("Inconsistent callback plan accepted");
            });
        foreach (string statement in new[] { "view.ReturnValue = 8", "view.CancelWith(8)", "view.Cancel()" })
            test("Non-cancellable Head cannot perform " + statement, () =>
            {
                var mod = f.Plugin($$"""
                    [Inject("Compute", At.Head)]
                    public static void Start(int n, CallbackRef<int> view)
                    {
                        if (n < 0) { {{statement}}; }
                    }
                    """);
                using var r = MixinRuntime.Load(f.Host, mod);
                Throws<InvalidOperationException>(() => Call(r, "Compute", -1));
                Equal(5, Call(r, "Compute", 4));
            });
        foreach (var (method, signature) in new[]
                 {
                     ("Compute", "CallbackRef"), ("Touch", "CallbackRef<int>"),
                     ("Compute", "CallbackRef<long>"), ("Compute", "ref CallbackRef<int>"),
                     ("Compute", "in CallbackRef<int>"), ("Compute", "CallbackRef<int>[]")
                 })
        {
            string invalid = $$"""[Inject("{{method}}", At.Head)] public static void Test({{signature}} ci) {}""";
            test($"Analyzer rejects {method} with {signature}", () => f.Analyzer("ASA002", invalid));
            if (signature.EndsWith("[]")) continue; // C# already prohibits arrays of ref structs.
            test($"Weaver rejects {method} with {signature}", () =>
            {
                var mod = f.Plugin(invalid);
                try { MixinWeaver.Weave(f.Host, mod); }
                catch (MixinException e) when (e.Code == "AM125") { return; }
                throw new Exception("Incorrect callback accepted");
            });
        }
    }
}
