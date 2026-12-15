using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using Mono.Cecil;
using Mono.Cecil.Cil;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class AdvancedPointChecks
{
    private const string Extra = """
        public static int Count;
        public static int Source(int n) => n * 2;
        private static void Bump(ref int n) => n++;
        private static void Keep(ref long n) { }
        public static long Widen(int n) { long value = Source(n); Keep(ref value); return value; }
        public static long Combine(int n) { long value = Source(n) + 5; Keep(ref value); return value; }
        public static int Store(int n)
        {
            int value = Source(n);
            Bump(ref value);
            return value;
        }
        public static int Inline(int n) => 1 + Source(n);
        public static void Discard(int n) => Source(n);
        public static void VoidCall(int n) => Touch(n);
        public static int Branch(int n) => n == 0 ? 7 : 100;
        public static void Literals()
        {
            Sink(7, 1234567890123L, -0.0f, 3.25, "private phrase", null);
        }
        private static void Sink(int i, long l, float f, double d, string s, object o) {}
        public static int Loop(int n)
        {
            int sum = 0;
            while (n > 0) sum += n--;
            return sum;
        }
        """;

    private const string Returns = """
        [Inject("Many", At.Return, Ordinal = 0, Order = 0)]
        public static void First(CallbackInfo<int> info) => info.ReturnValue -= 10;
        [Inject("Many", At.Tail, Order = 0)]
        public static void Last(CallbackRef<int> info) => info.ReturnValue += 10;
        [ModifyReturnValue("Many", Order = 1)]
        public static int All(int n) => n * 2;
        """;

    private const string Stores = """
        [Inject("Store", At.InvokeAssign, Owner = typeof(Model), Member = "Source", CallParameterTypes = new[] {typeof(int)})]
        public static void Assigned([LocalCapture(0)] int value) => Model.Count = value;
        [ModifyVariable("Store", 0, LocalAccess.Store)]
        public static int Boost(int value) => value + 3;
        [Inject("Inline", At.InvokeAssign, Owner = typeof(Model), Member = "Source")]
        [AlsoTarget("Discard")]
        public static void Inline(int n) => Model.Count += n;
        """;

    private const string Converted = """
        [Inject("Widen", At.InvokeAssign, Owner=typeof(Model), Member="Source", AssignmentWindow=2, RequireStore=true)]
        public static void ObserveLong([LocalCapture(0, Writable=true)] ref long n) { Model.Count = (int)n; n += 4; }
        """;

    private const string Multi = """
        [Inject("Pair", At.Invoke, Owner = typeof(Model), Member = "Scale", Require = 3)]
        [AlsoAt(At.Constant, Constant = 10)]
        [AlsoAt(At.Invoke, Owner = typeof(Model), Member = "Scale")]
        public static void Union() => Model.Count++;
        """;

    private const string Points = """
        [Inject("Branch", At.Jump, Jump = JumpKind.Conditional)]
        public static void Test() => Model.Count++;
        [Inject("Branch", At.Constant, Constant = 7)]
        public static void Before() => Model.Count *= 10;
        [ModifyConstant("Branch", 7)]
        public static int Add(int n) { Model.Count++; return n + 4; }
        [Inject("Branch", At.Constant, Constant = 7, Shift = Shift.After)]
        public static void After() => Model.Count *= 2;
        [Inject("Loop", At.Jump, Jump = JumpKind.Unconditional)]
        public static void Once() => Model.Count++;
        [Inject("Loop", At.Jump, Jump = JumpKind.GreaterThan)]
        public static void Compare() => Model.Count += 10;
        [Inject("Literals", At.Constant, Require = 6)]
        public static void Every() => Model.Count++;
        """;

    private static string Host(Fixture f) => f.Revision(Sources.Host.Replace("public static int Count;", Extra));
    internal static WeaveResult ForVerification(Fixture f) =>
        MixinWeaver.Weave(Host(f), f.Plugin(string.Join("\n", Returns, Stores, Multi, Points, Converted)));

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

    private sealed class LastPoint() : InjectionPoint("test.last", "1")
    {
        public override IEnumerable<int> Find(InjectionPointContext context)
        {
            Equal(3, context.Candidates.Count);
            return [context.Candidates[^1].Offset];
        }
    }

    internal static void Register(Fixture f, Action<string, Action> test)
    {
        string host = Host(f);
        WeaveResult Apply(string methods) => MixinWeaver.Weave(host, f.Plugin(methods));
        static PlanSnapshot Read(WeaveResult image) => PlanSnapshot.Parse(image.Snapshot().ToJson());
        static int Count(MixinRuntime r) => (int)Call(r, "GetCount")!;
        foreach (var (input, expected) in new[] { (-1, -22), (0, 6), (1, 104) })
            test($"Tail and Return ordinal share only applicable callbacks for Many({input})", () =>
            {
                var result = Apply(Returns);
                var plan = Read(result);
                var all = plan.Hooks.Single(h => h.DirectResult).Offsets;
                Equal(3, all.Length);
                Equal(all[^1], plan.Hooks.Single(h => h.Point == HookKind.Tail).Offsets.Single());
                Equal(all[0], plan.Hooks.Single(h => !h.DirectResult && h.Point == HookKind.Return).Offsets.Single());
                Equal(3, plan.Selections.Single(s => s.Ordinal == 0).Candidates);
                using var runtime = new MixinRuntime(result);
                Equal(expected, Call(runtime, "Many", input));
            });
        test("Sliced returns keep a shared transform and apply Tail to the slice's last ret", () =>
        {
            var image = Apply("""
                [Slice(ToKind = At.Constant, ToConstant = 42, ToShift = Shift.Before)]
                [Inject("Many", At.Return, Order = 0, Require = 2)]
                public static void Early(CallbackInfo<int> info) => info.ReturnValue += 10;
                [Slice(FromKind = At.Jump, FromJump = JumpKind.Conditional, FromOrdinal = 0, FromShift = Shift.After,
                    ToKind = At.Constant, ToConstant = 42)]
                [Inject("Many", At.Tail, Order = 1)]
                public static void SliceTail(CallbackRef<int> info) => info.ReturnValue += 100;
                [ModifyReturnValue("Many", Order = 2)] public static int All(int value) => value * 2;
                """);
            var plan = Read(image);
            var early = plan.Hooks.Single(h => h.Slice != null && h.Point == HookKind.Return);
            Equal(2, early.Sites);
            Equal(early.Offsets.Last(), plan.Hooks.Single(h => h.Point == HookKind.Tail).Offsets.Single());
            using var r = new MixinRuntime(image);
            Equal(18, Call(r, "Many", -1));
            Equal(226, Call(r, "Many", 0));
            Equal(84, Call(r, "Many", 1));
        });
        test("A constant boundary limits selection to calls in the original window", () =>
        {
            var image = Apply("""
                [Slice(FromKind = At.Constant, FromConstant = 4)]
                [Inject("Pair", At.Invoke, Owner = typeof(Model), Member = "Scale")]
                public static void Last() => Model.Count++;
                """);
            using var r = new MixinRuntime(image);
            Equal(14, Call(r, "Pair", 1));
            Equal(1, Count(r));
        });
        test("Slicing at the call cannot shift InvokeAssign across the end boundary", () =>
            Reject("AM261", () => Apply("""
                [Slice(ToOwner = typeof(Model), To = "Source")]
                [Inject("Store", At.InvokeAssign, Owner = typeof(Model), Member = "Source")]
                public static void Out() {}
                """)));
        test("Invalid boundary filters are rejected even for optional absent methods", () =>
            Reject("AM137", () => Apply("""
                [Slice(FromKind = At.Jump, FromConstant = 4)]
                [Inject("Missing", At.Tail, Require = 0)] public static void Last(CallbackInfo<int> info) {}
                """)));
        test("Local inspection lists branch families, store destinations and redacted literals", () =>
        {
            var branch = LocalInspection.Inspect(host, "Model", "Branch").Single();
            Equal(1, branch.Sites.Count(s => s.Jump != null));
            var store = LocalInspection.Inspect(host, "Model", "Store").Single().Sites.Single(s => s.StoredLocal != null);
            Equal(0, store.StoredLocal);
            Equal(false, store.Assigned.Contains(0));
            var literal = LocalInspection.Inspect(host, "Model", "Literals").Single().Sites
                .Single(s => s.Instruction.StartsWith("ldstr "));
            Equal(true, literal.Instruction.Contains("sha256="));
            Equal(false, literal.Instruction.Contains("private phrase"));
        });
        test("Tail cancellation skips only the rest of that exit chain", () =>
        {
            using var r = new MixinRuntime(Apply(Returns.Replace("At.Tail,", "At.Tail, Cancellable = true,")
                .Replace("info.ReturnValue += 10", "info.CancelWith(99)")));
            Equal(99, Call(r, "Many", 1));
            Equal(6, Call(r, "Many", 0));
        });
        test("Tail accepts void callbacks and excludes throwing methods", () =>
        {
            var result = Apply("""
                [Inject("Touch", At.Tail)] public static void Hit(CallbackInfo info) => Model.Count++;
                [Inject("Fail", At.Tail, Require = 0)] public static void Skip(CallbackInfo<int> info) {}
                """);
            Equal(1, Read(result).Hooks.Length);
            using var r = new MixinRuntime(result);
            Call(r, "Touch", 4);
            Equal(5, Count(r));
        });
        test("A return ordinal selects the second real exit with no explicit Allow", () =>
        {
            using var r = new MixinRuntime(Apply(Returns.Replace("Ordinal = 0", "Ordinal = 1")));
            Equal(-2, Call(r, "Many", -1));
            Equal(-14, Call(r, "Many", 0));
        });
        test("Tail and Return through a finally observe its side effects", () =>
        {
            using var r = new MixinRuntime(Apply("""
                [Inject("Guarded", At.Tail)] public static void Last(CallbackInfo<int> ci) => Model.Count *= 10;
                """));
            Call(r, "Guarded", 2);
            Equal(10, Count(r));
        });

        foreach (var (input, value, seen) in new[] { (0, 11, 22), (2, 100, 1) })
            test($"Conditional branch preserves both successors, Constant surrounds ModifyConstant ({input})", () =>
            {
                var result = Apply(Points);
                _ = Read(result);
                using var r = new MixinRuntime(result);
                Equal(value, Call(r, "Branch", input));
                Equal(seen, Count(r));
            });
        test("Forward br and backward comparison dispatch each time through the loop", () =>
        {
            using var r = new MixinRuntime(Apply(Points));
            Equal(6, Call(r, "Loop", 3));
            Equal(41, Count(r));
        });
        test("Unfiltered Constant preserves a mixed evaluation stack", () =>
        {
            using var r = new MixinRuntime(Apply(Points));
            Call(r, "Literals");
            Equal(6, Count(r));
        });
        foreach (string value in new[] { "7", "1234567890123L", "-0.0f", "3.25", "\"private phrase\"", "null" })
            test($"Typed Constant matches exactly one IL literal ({value})", () =>
            {
                var image = Apply($$"""
                    [Inject("Literals", At.Constant, Constant = {{value}}, Shift = Shift.After)]
                    public static void Read() => Model.Count++;
                    """);
                var plan = Read(image);
                Equal(false, plan.ToJson().Contains("private phrase"));
                if (value.Contains("phrase")) Equal(true, plan.Selections[0].PointSpec!.Contains("sha256="));
                using var r = new MixinRuntime(image);
                Call(r, "Literals");
                Equal(1, Count(r));
            });
        test("Constant distinguishes signed zero, long versus int and explicit null versus omitted", () =>
        {
            foreach (string value in new[] { "0.0f", "7L", "0" })
                Reject("AM131", () => Apply($"[Inject(\"Literals\", At.Constant, Constant = {value})] public static void Hit() {{}}"));
        });
        test("AlsoAt unions in original IL order before Require and Ordinal", () =>
        {
            var image = Apply(Multi);
            var plan = Read(image);
            Equal(3, plan.Selections.Single().Candidates);
            Equal(HookKind.Multi, plan.Hooks.Single().Point);
            using var r = new MixinRuntime(image);
            Equal(28, Call(r, "Pair", 2));
            Equal(3, Count(r));
            var chosen = Apply(Multi.Replace("Require = 3", "Require = 3, Ordinal = 0"));
            Equal(plan.Hooks[0].Offsets[0], Read(chosen).Hooks[0].Offsets.Single());
            Equal(true, Read(chosen).Targets[0].Sites[0].Instruction.StartsWith("ldc.i4"));
        });
        test("A registered point sees the de-duplicated union before count limits", () =>
        {
            var plugin = f.Plugin(Multi.Replace("Require = 3", "Point = \"test.last\""));
            var image = MixinWeaver.Weave(new WeaveRequest(host, [plugin], []) { InjectionPoints = [new LastPoint()] });
            Equal(1, Read(image).Selections[0].Candidates);
            using var r = new MixinRuntime(image);
            Call(r, "Pair", 1);
            Equal(1, Count(r));
        });
        test("Multi supports slices that exclude the first call and observers that follow a constant", () =>
        {
            var image = Apply("""
                [Slice(FromOwner = typeof(Model), From = "Scale", FromOrdinal = 0, FromShift = Shift.After)]
                [Inject("Pair", At.Constant, Constant = 4, Shift = Shift.After, Require = 2)]
                [AlsoAt(At.Invoke, Owner = typeof(Model), Member = "Scale")]
                public static void See() => Model.Count++;
                """);
            Equal(2, Read(image).Hooks[0].Sites);
            using var r = new MixinRuntime(image);
            Equal(14, Call(r, "Pair", 1));
            Equal(2, Count(r));
        });
        test("The public Inject attribute and the compiled plan agree on default observer phases", () =>
        {
            var plan = Read(Apply(Stores + "\n" + Points));
            foreach (var at in new[] { At.InvokeAssign, At.Jump, At.Constant })
            {
                var declared = new InjectAttribute("Read", at);
                Equal(at == At.InvokeAssign ? Shift.After : Shift.Before, declared.Shift);
                Equal(declared.Shift, plan.Hooks.First(h => h.Operation == at).Shift);
            }
            Equal(Shift.Before, new InjectAttribute("Read", At.Invoke).Shift);
        });
        test("InvokeAssign captures the effective value after ModifyVariable and before the next call", () =>
        {
            var image = Apply(Stores);
            var plan = Read(image);
            var hook = plan.Hooks.Single(h => h.Point == HookKind.InvokeAssign && h.Target.Contains("::Store("));
            Equal(0, hook.Assignments.Single().LocalIndex);
            Equal(hook.Offsets.Single() - 5, hook.Assignments.Single().CallOffset);
            Equal(true, hook.Members[0].Contains("::Source("));
            Equal(AuditStatus.Ready, plan.CompareTo(Read(image)).Status);
            using var r = new MixinRuntime(image);
            Equal(12, Call(r, "Store", 4));
            Equal(11, Count(r));
        });
        test("InvokeAssign falls back after an inline or discarded non-void call", () =>
        {
            var image = Apply(Stores);
            Equal(2, Read(image).Hooks.Count(h => h.Assignments is [{ LocalIndex: null }]));
            using var r = new MixinRuntime(image);
            Equal(9, Call(r, "Inline", 4));
            Call(r, "Discard", 2);
            Equal(6, Count(r));
        });
        test("InvokeAssign skips void calls and permits an optional miss", () =>
        {
            var image = Apply("""
                [Inject("VoidCall", At.InvokeAssign, Owner = typeof(Model), Member = "Touch", Require = 0)]
                public static void Never() => Model.Count++;
                """);
            Equal(0, Read(image).Selections.Single().Candidates);
        });
        test("InvokeAssign unions only compatible calls and deduplicates matching overload selectors", () =>
        {
            var image = Apply("""
                [Inject("Use", At.InvokeAssign, Owner = typeof(Model), Member = "Pick", Require = 2)]
                [AlsoAt(At.InvokeAssign, Owner = typeof(Model), Member = "Pick", CallParameterTypes = new[] { typeof(int) })]
                public static void Done() => Model.Count++;
                """);
            Equal(2, Read(image).Hooks[0].Assignments.Length);
            using var r = new MixinRuntime(image);
            Equal(4, Call(r, "Use", 2));
            Equal(2, Count(r));
        });
        test("InvokeAssign rejects another branch into the same store", () =>
        {
            string path = Host(f);
            using var assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(path)));
            var body = assembly.MainModule.GetType("Model").Methods.Single(m => m.Name == "Store").Body;
            var call = body.Instructions.First(i => i.OpCode == OpCodes.Call);
            var il = body.GetILProcessor();
            il.InsertBefore(call, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(call, il.Create(OpCodes.Brfalse, call.Next));
            assembly.Write(path);
            Reject("AM261", () => MixinWeaver.Weave(path, f.Plugin(Stores)));
        });
        test("InvokeAssign follows a conversion and permits explicit write-back after the store", () =>
        {
            f.Analyzer(null, Converted, hostPath: host);
            var result = Apply(Converted);
            var plan = Read(result);
            var hook = plan.Hooks.Single();
            Equal("conv.i8", hook.Assignments.Single().Through);
            Equal(hook.Assignments[0].CallOffset + 6, hook.Offsets.Single());
            Equal(AuditStatus.Ready, plan.CompareTo(Read(result)).Status);
            using var runtime = new MixinRuntime(result);
            Equal(10L, Call(runtime, "Widen", 3));
            Equal(6, Count(runtime));
            var original = plan.Selections[0];
            plan.Selections[0] = original with { PointSpec = original.PointSpec!.Replace("Window=2", "Window=1") };
            Reject("AM160", () => PlanSnapshot.Parse(plan.ToJson()));
            plan.Selections[0] = original;
            Reject("AM160", () => PlanSnapshot.Parse((plan with { SchemaVersion = 17 }).ToJson()));
            hook.Assignments[0] = hook.Assignments[0] with { Through = "add" };
            Reject("AM160", () => PlanSnapshot.Parse(plan.ToJson()));
        });
        test("InvokeAssign never follows arithmetic or jumps beyond its window", () =>
        {
            Reject("AM261", () => Apply(Converted.Replace("Widen", "Combine").Replace("Window=2", "Window=10")));
            Reject("AM261", () => Apply(Converted.Replace("Window=2", "Window=1")));
            string plain = Converted.Replace(", Writable=true", "").Replace("ref long n", "long n")
                .Replace("[LocalCapture(0)] long n", "").Replace("Model.Count = (int)n; n += 4;", "Model.Count++;")
                .Replace(", AssignmentWindow=2, RequireStore=true", "");
            var fallback = Read(Apply(plain));
            Equal(true, fallback.Hooks.Single().Assignments.Single().LocalIndex == null);
            fallback.Selections[0] = fallback.Selections[0] with
            {
                PointSpec = "Window=1 RequireStore=True " + fallback.Selections[0].PointSpec
            };
            Reject("AM160", () => PlanSnapshot.Parse(fallback.ToJson()));
            Equal(true, Read(Apply(Converted.Replace("Window=2", "Window=3"))).CompareTo(Read(Apply(Converted)))
                .Findings.Any(f => f.Code == "AM198"));
        });
        test("InvokeAssign rejects another entry into an intermediate conversion", () =>
        {
            var path = Host(f);
            using var assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(path)));
            var body = assembly.MainModule.GetType("Model").Methods.Single(m => m.Name == "Widen").Body;
            var call = body.Instructions.First(i => i.OpCode == OpCodes.Call);
            var il = body.GetILProcessor();
            il.InsertBefore(call, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(call, il.Create(OpCodes.Brfalse, call.Next));
            assembly.Write(path);
            Reject("AM261", () => MixinWeaver.Weave(path, f.Plugin(Converted)));
        });
        test("Assignment options are restricted to positive InvokeAssign windows", () =>
        {
            foreach (var rule in new[] { Converted.Replace("Window=2", "Window=0"), Converted.Replace("At.InvokeAssign", "At.Invoke") })
            {
                f.Analyzer("ASA005", rule, hostPath: host);
                Reject("AM261", () => Apply(rule));
            }
        });
        test("The same selected IL still reports changed filter semantics", () =>
        {
            var plan = Read(Apply(Points));
            var revised = plan with
            {
                Selections = plan.Selections.Select(s => s.PointSpec == "Jump(Conditional)"
                ? s with { PointSpec = "Jump(Any)" } : s).ToArray()
            };
            Equal(true, revised.CompareTo(plan).Findings.Any(f => f.Code == "AM198"));
        });
        test("Tampered InvokeAssign call offsets fail snapshot validation", () =>
        {
            var plan = Read(Apply(Stores));
            var hook = plan.Hooks.Single(h => h.Assignments is [{ LocalIndex: 0 }]);
            hook.Assignments[0] = new(hook.Offsets[0], 0);
            Reject("AM160", () => PlanSnapshot.Parse(plan.ToJson()));
        });
        test("Original stloc cannot justify captures before the call", () =>
            Reject("AM213", () => Apply(Stores.Replace("At.InvokeAssign", "At.Invoke"))));

        foreach (var (declaration, code) in new[]
        {
            ("[Inject(\"Branch\", At.Jump, Shift = Shift.After)]", "AM260"),
            ("[Inject(\"Branch\", At.Jump, Jump = (JumpKind)99)]", "AM260"),
            ("[Inject(\"Branch\", At.Constant, Constant = true)]", "AM260"),
            ("[Inject(\"Branch\", At.Constant, Constant = typeof(int))]", "AM260"),
            ("[Inject(\"Gone\", At.Constant, Require = 0, Member = \"x\")]", "AM260"),
            ("[Inject(\"Store\", At.InvokeAssign, Owner = typeof(Model), Member = \"Source\", Shift = Shift.Before)]", "AM135"),
            ("[Inject(\"Pair\", At.Invoke, Owner = typeof(Model), Member = \"Scale\", Constant = 4)]", "AM260"),
            ("[Inject(\"Branch\", At.Constant, Shift = Shift.After), AlsoAt(At.Jump)]", "AM260"),
            ("[Inject(\"Branch\", At.Constant), AlsoAt(At.Head)]", "AM260"),
            ("[Inject(\"Branch\", At.Constant), AlsoAt(At.InvokeAssign)]", "AM260"),
            ("[Inject(\"Branch\", At.Tail, Ordinal = 0)]", "AM135"),
            ("[Inject(\"Branch\", At.Tail), AlsoAt(At.Constant)]", "AM260"),
            ("[Slice(FromKind = At.Jump, FromConstant = 7), Inject(\"Branch\", At.Constant)]", "AM137"),
            ("[AlsoAt(At.Constant)]", "AM115")
        })
            test($"Analyzer and weaver reject invalid point {declaration}", () =>
            {
                string codeText = declaration + " public static void Bad() {}";
                Reject(code, () => Apply(codeText));
                f.Analyzer("ASA005", codeText, hostPath: host);
            });
        test("Roslyn accepts Tail, ordinary and multiple observers, typed literals and post-store captures", () =>
            f.Analyzer(null, string.Join("\n", Returns, Stores, Multi, Points), hostPath: host));
        test("Roslyn accepts non-zero Return ordinals and boxed null", () =>
            f.Analyzer(null, """
                [Inject("Many", At.Return, Ordinal = 1)] public static void Last(CallbackInfo<int> ci) {}
                [Inject("Literals", At.Constant, Constant = null)] public static void Null() {}
                """, hostPath: host));
    }
}
