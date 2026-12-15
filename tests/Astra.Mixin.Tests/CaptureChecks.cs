using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using Mono.Cecil;
using Mono.Cecil.Cil;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class CaptureChecks
{
    private const string Host = """
        using System;
        public class Model
        {
            public int Offset = 7;
            public static int Count;
            private static int taps;
            public static int GetCount() => Count;
            public static int Taps() => taps;
            static int Tap(int n) { taps++; return n; }
            static void Keep(ref int n) { }
            static void KeepText(ref string s) { }
            public static int Scale(int n, int factor) => n * factor;
            public int Compute(int n)
            {
                int saved = n + 2;
                Keep(ref saved);
                string tag = "ok";
                KeepText(ref tag);
                return 1 + Scale(Tap(n), Tap(4)) + saved;
            }
            public int Other(int n)
            {
                int saved = n + 3;
                Keep(ref saved);
                return Scale(n, 4);
            }
            public int Instance(int n)
            {
                int saved = n + 1;
                Keep(ref saved);
                return Offset + n;
            }
            public static int Maybe(int n)
            {
                if (n > 0) { int saved = n; Keep(ref saved); }
                return Scale(n, 4);
            }
            public static int Grouped(int n)
            {
                int bonus = n + 1;
                Keep(ref bonus);
                return Scale(n, 1);
            }
            public static int Cases(int n)
            {
                int amount = n;
                switch (n)
                {
                    case 0: amount = 30; break;
                    case 1: amount = 15; break;
                    case 2: amount = 9; break;
                    case 3: amount = 81; break;
                    case 4: amount = 16; break;
                    case 5: amount = 5; break;
                    default: return -1;
                }
                Keep(ref amount);
                return Scale(n, 4);
            }
            public static int Early(int n)
            {
                if (n < 0) return -1;
                int saved = n + 2;
                Keep(ref saved);
                return saved;
            }
            public static int Either(int n)
            {
                int saved;
                if (n < 0) saved = -n;
                else saved = n + 5;
                Keep(ref saved);
                if (n < 0) return -1;
                return n + 1;
            }
            public static int Guarded(int n)
            {
                int saved = n;
                Keep(ref saved);
                try { return Scale(n, 4); }
                finally { saved += 5; Keep(ref saved); }
            }
            public static int Handler(int n)
            {
                try { throw new ArgumentException(); }
                catch (ArgumentException) { int x = n; Keep(ref x); return Scale(n, 4); }
            }
            public static int Loop(int n)
            {
                int result = 0;
                Keep(ref result);
                for (int i = 0; i < n; i++) result += Scale(i, 1);
                return result;
            }
            public static void Print(string s, int x) { Count = s.Length * 10 + x; }
            public static void Touch(int x) { Print("a", x); }
            public virtual int Pay(string s, int n) => s.Length + n + Offset;
            static Model Receiver(int n) { taps++; return n < 0 ? null : new Model(); }
            public static int Price(int n) => 2 * Receiver(n).Pay("a", Tap(n));
            public static int Bad(int n) { Keep(ref n); return n; }
        }
        """;
    private const string Chain = """
        [Inject("Compute", At.Invoke, Owner=typeof(Model), Member="Scale", CaptureInstance=true)]
        public static void Before(Model host, int n, [LocalCapture(1)] string tag, [LocalCapture(0)] int saved)
        {
            if (tag != "ok" || saved != n + 2 || host.Offset != 7) throw new Exception();
            Model.Count = 1;
        }
        [ModifyArgs("Compute", typeof(Model), "Scale", Order=-10)]
        public static void Both(ref int a, ref int b, [LocalCapture(0)] int saved)
        {
            Model.Count = Model.Count * 10 + 3;
            a += saved;
            b += a;
            saved = 0;
        }
        [ModifyArg("Compute", typeof(Model), "Scale", 1, Order=10)]
        public static int Last(int a, int b) { Model.Count = Model.Count * 10 + 4; return b + 1; }
        [WrapOperation("Compute", typeof(Model), "Scale")]
        public static int Around(int x, int y, Func<int,int,int> next)
        { Model.Count = Model.Count * 10 + 5; return next(x,y) + 10; }
        [Redirect("Compute", typeof(Model), "Scale")]
        public static int Call(int x, int y) { Model.Count = Model.Count * 10 + 6; return x * y + 2; }
        [ModifyExpressionValue("Compute", typeof(Model), "Scale")]
        public static int AfterValue(int x) { Model.Count = Model.Count * 10 + 7; return x + 1; }
        [Inject("Compute", At.Invoke, Owner=typeof(Model), Member="Scale", Shift=Shift.After)]
        public static void After([LocalCapture(0)] int saved) { Model.Count = Model.Count * 10 + 8; }
        [Inject("Compute", At.Return, CaptureInstance=true)]
        public static void End(Model host, int n, [LocalCapture(0)] int saved, CallbackInfo<int> ci)
        {
            if (saved != n + 2 || host.Offset != 7) throw new Exception();
            Model.Count = Model.Count * 10 + 9;
            ci.ReturnValue += saved;
        }
        """;
    private const string High = """
        [ModifyArg("Compute", typeof(Model), "Scale", 0, Order=100)]
        public static int First(int a) { Model.Count = Model.Count * 10 + 2; return a + 1; }
        """;
    private const string Virtual = """
        [ModifyArgs("Price", typeof(Model), "Pay", CaptureReceiver=true)]
        public static void Edit(Model self, ref string s, ref int n)
        { Model.Count++; s = "edit"; n += self.Offset; }
        [ModifyArgs("Touch", typeof(Model), "Print")]
        public static void Message(ref string s, ref int n) { s = "hello"; n *= 2; }
        """;
    private const string Observe = """
        [Inject("Instance", At.Field, Owner=typeof(Model), Member="Offset", CaptureInstance=true, Shift=Shift.After)]
        public static void Field(Model self, [LocalCapture(0)] int x) => Model.Count = self.Offset * x;
        [Inject("Either", At.Return)]
        [AlsoTarget("Guarded")]
        public static void Finish([LocalCapture(0)] int x, CallbackInfo<int> ci) => ci.ReturnValue += x;
        [ModifyArgs("Handler", typeof(Model), "Scale")]
        [AlsoTarget("Loop")]
        public static void Add(ref int a, ref int b, [LocalCapture(0)] int x) => a += x;
        """;
    private const string Merged = """
        using Astra.Mixin;
        [Mixin(typeof(Model))]
        public class Patch
        {
            [Shadow] private int Offset;
            [Inject("Other", At.Return)]
            void End([LocalCapture(0)] int saved, CallbackInfo<int> ci) => ci.ReturnValue += saved + Offset;
            [ModifyArgs("Other", typeof(Model), "Scale")]
            public static void Both(ref int a, ref int b, [LocalCapture(0)] int saved)
            { a = saved; b = 5; }
        }
        """;
    private const string Batch = """
        [ModifyArgs("Compute", typeof(Model), "Scale")]
        public static void Both(ref int a, ref int b, [LocalCapture(0)] int saved) { a += saved; b += 2; }
        """;
    private static void Equal(object expected, object? actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, received {actual}");
    }

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MixinException e) when (e.Code == code) { return; }
        throw new Exception($"Expected {code}");
    }

    private const string WriteBack = """
        [Inject("Compute", At.Invoke, Owner=typeof(Model), Member="Scale")]
        public static void Store([LocalCapture(typeof(int), Writable=true)] ref int saved,
            [Share("before")] ref int old)
        {
            old = saved;
            saved += 10;
        }
        [Inject("Compute", At.Invoke, Owner=typeof(Model), Member="Scale", Shift=Shift.After)]
        public static void Adjust([LocalCapture(0, Writable=true)] ref int saved) => saved += 2;
        [Inject("Compute", At.Return)]
        public static void Finish([LocalCapture(0)] int saved, [Share("before")] ref int old, CallbackRef<int> result)
        {
            if (saved != old + 12) throw new Exception();
            result.ReturnValue += old;
        }
        """;

    public static WeaveResult VerifyWriteBack(Fixture f) => MixinWeaver.Weave(f.Revision(Host), f.Plugin(WriteBack));

    public static WeaveResult ForVerification(Fixture f) => MixinWeaver.Weave(f.Revision(Host),
        f.Plugin(Chain, ", Id=\"chain\""), f.Plugin(High, ", Id=\"high\", Priority=10"),
        f.Plugin(Virtual, ", Id=\"receiver\""), f.Plugin(Observe, ", Id=\"observe\""), f.Build("MixedPatch", Merged));

    public static WeaveResult Hundred(Fixture f)
    {
        var handlers = string.Join("\n", Enumerable.Range(1, 100).Select(i => $$"""
            [ModifyArgs("Grouped", typeof(Model), "Scale", Order={{i}})]
            public static void Batch{{i}}(ref int a, ref int b, [LocalCapture(0)] int bonus)
            {
                if (b != {{i}}) throw new Exception("Incorrect dispatch order");
                a += bonus;
                b++;
            }
            """));
        return MixinWeaver.Weave(f.Revision(Host), f.Plugin(handlers));
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var host = f.Revision(Host);
        var batch = f.Plugin(Batch);
        test("Explicit writable captures update the original slot and coexist with private shares", () =>
        {
            f.Analyzer(null, WriteBack, hostPath: host);
            var result = VerifyWriteBack(f);
            using var runtime = new MixinRuntime(result);
            Equal(41, Call(runtime, "Compute", 4));
            Equal(2, Call(runtime, "Taps"));
            var plan = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal(2, plan.Hooks.Count(h => h.CapturedLocals[0].Writable));
            var hook = plan.Hooks.First(h => h.CapturedLocals[0].Writable);
            hook.CapturedLocals[0] = hook.CapturedLocals[0] with { Writable = false };
            Reject("AM160", () => PlanSnapshot.Parse(plan.ToJson()));
        });
        test("Writable local captures still require definite assignment", () =>
            Reject("AM213", () => MixinWeaver.Weave(host, f.Plugin("""
                [Inject("Maybe",At.Invoke,Owner=typeof(Model),Member="Scale")]
                public static void Try([LocalCapture(0,Writable=true)] ref int saved) => saved++;
                """))));
        foreach (var declaration in new[] { "int n", "in int n", "out int n" })
            test("Writable local rejects " + declaration, () =>
            {
                string code = $$"""
                    [Inject("Compute",At.Invoke,Owner=typeof(Model),Member="Scale")]
                    public static void Try([LocalCapture(0, Writable=true)] {{declaration}}) { throw new Exception(); }
                    """;
                f.Analyzer("ASA018", code, hostPath: host);
                Reject("AM210", () => MixinWeaver.Weave(host, f.Plugin(code)));
            });
        test("100 batch handlers reuse two argument slots and keep parallel calls isolated", () =>
        {
            var result = Hundred(f);
            var plan = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal(100, plan.Hooks.Length);
            Equal(1, plan.Targets.Single().CaptureStores.Length);
            using var assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(result.Host.Bytes.ToArray()));
            var body = assembly.MainModule.GetType("Model").Methods.Single(m => m.Name == "Grouped").Body;
            Equal(plan.Targets.Single().Locals.Length + 2, body.Variables.Count);
            using var r = new MixinRuntime(result);
            var invoke = r.Host.GetType("Model")!.GetMethod("Grouped")!.CreateDelegate<Func<int,int>>();
            Parallel.For(0, 10000, n => Equal((n + 100 * (n + 1)) * 101, invoke(n)));
        });
        test("Switch arms and the default exit use their own stored value", () =>
        {
            var mod = f.Plugin("""
                [Inject("Cases", At.Return)]
                public static void Exit([LocalCapture(0)] int amount, CallbackInfo<int> ci) => ci.ReturnValue += amount;
                """);
            using var r = MixinRuntime.Load(host, mod);
            Equal(30, Call(r, "Cases", 0));
            Equal(93, Call(r, "Cases", 3));
            Equal(9, Call(r, "Cases", 10));
        });
        test("Control flow proof follows switch targets that bypass a store", () =>
        {
            var partial = f.Revision(Host.Replace("int amount = n;", "int amount;")
                .Replace("case 3: amount = 81; break;", "case 3: goto use;")
                .Replace("Keep(ref amount);", "Keep(ref amount); use:"));
            using var assembly = AssemblyDefinition.ReadAssembly(partial);
            var method = assembly.MainModule.GetType("Model").Methods.Single(m => m.Name == "Cases");
            Equal(true, method.Body.Instructions.Any(i => i.OpCode.Code == Code.Switch));
            Reject("AM213", () => MixinWeaver.Weave(partial, f.Plugin(Batch.Replace("Compute", "Cases"))));
        });
        test("An empty optional site can skip capture, malformed declarations still fail", () =>
        {
            var missing = Batch.Replace("\"Scale\")", "\"Missing\", Require=0)").Replace("Capture(0)", "Capture(100)");
            var result = MixinWeaver.Weave(host, f.Plugin(missing));
            Equal(0, result.Hooks.Count);
            Equal(result.OriginalSha256, result.Host.Sha256);
            Reject("AM210", () => MixinWeaver.Weave(host, f.Plugin(missing.Replace("Capture(100)", "Capture(-1)"))));
        });
        test("Analyzer rejects an orphan capture even when the method has no attributes", () =>
            f.Analyzer("ASA018", "public static void NoPatch([LocalCapture(0)] int orphan) { }"));
        test("A byref-like capture is rejected before resolving optional targets", () =>
        {
            var code = Batch.Replace("int saved", "Span<int> saved").Replace("a += saved;", "");
            f.Analyzer("ASA018", code);
            Reject("AM210", () => MixinWeaver.Weave(host, f.Plugin(code)));
        });
        test("One evaluation and stable ordering across both modifiers, wrappers, redirect, expression and observers", () =>
        {
            var result = ForVerification(f);
            var plan = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal(AuditStatus.Ready, result.Snapshot().CompareTo(plan).Status);
            using var r = new MixinRuntime(result);
            Equal(150, Call(r, "Compute", 3));
            Equal(123456789, Call(r, "GetCount"));
            Equal(2, Call(r, "Taps"));
        });
        test("Typed ref arguments support strings, virtual instance receivers and pending stack expressions", () =>
        {
            using var r = MixinRuntime.Load(host, f.Plugin(Virtual));
            Equal(42, Call(r, "Price", 3));
            Equal(2, Call(r, "Taps"));
            Equal(1, Call(r, "GetCount"));
            Call(r, "Touch", 4);
            Equal(58, Call(r, "GetCount"));
        });
        test("Null receiver fails after argument evaluation and before any ModifyArgs dispatch", () =>
        {
            using var r = MixinRuntime.Load(host, f.Plugin(Virtual));
            try { Call(r, "Price", -1); throw new Exception("Missing null check"); }
            catch (NullReferenceException) { }
            Equal(2, Call(r, "Taps"));
            Equal(0, Call(r, "GetCount"));
        });
        test("Shadow, batch ref parameters and an implicit instance Return handler share a merged class", () =>
        {
            using var r = MixinRuntime.Load(host, f.Build("MergeLocal", Merged));
            Equal(43, Call(r, "Other", 3));
        });
        test("Local capture sees the stored value after a field read, on both exits and after finally", () =>
        {
            using var r = MixinRuntime.Load(host, f.Plugin(Observe));
            Equal(10, Call(r, "Instance", 3));
            Equal(28, Call(r, "GetCount"));
            Equal(2, Call(r, "Either", -3));
            Equal(12, Call(r, "Either", 3));
            Equal(20, Call(r, "Guarded", 3));
        });
        test("Each loop iteration and a catch-local assignment provide a fresh captured value", () =>
        {
            using var r = MixinRuntime.Load(host, f.Plugin(Observe));
            Equal(11, Call(r, "Loop", 4));
            Equal(24, Call(r, "Handler", 3));
        });
        test("ModifyVariable Store feeds LocalCapture, synthesized slots never re-enter the selector", () =>
        {
            var mod = f.Plugin("""
                [ModifyVariable("Other", 0, LocalAccess.Store)] public static int Edit(int x) => x + 2;
                [ModifyArgs("Other", typeof(Model), "Scale")]
                public static void Both(ref int a, ref int b, [LocalCapture(0)] int saved) { a = saved; b++; }
                """);
            using var r = MixinRuntime.Load(host, mod);
            Equal(40, Call(r, "Other", 3));
        });
        test("Group, AlsoTarget, Slice and Ordinal apply to a batch without editing the other site", () =>
        {
            var mod = f.Plugin("""
                [Group("calls", Min=1, Max=1)]
                [AlsoTarget("Gone")]
                [Slice(FromOwner=typeof(Model), From="Scale", FromOrdinal=0)]
                [ModifyArgs("Pair", typeof(Model), "Scale", Require=0, Allow=2, Ordinal=1)]
                public static void Both(ref int n, ref int factor) { n += 3; factor++; }
                """);
            using var r = MixinRuntime.Load(f.Host, mod);
            Equal(45, Call(r, "Pair", 2));
        });
        test("Batch and captures are validated once per active target, optional misses need no local layout", () =>
        {
            var mod = f.Plugin(Batch.Replace("[ModifyArgs(", "[AlsoTarget(\"Gone\")] [AlsoTarget(\"Other\")] [ModifyArgs(")
                .Replace("\"Scale\")", "\"Scale\", Require=0)"));
            using var r = MixinRuntime.Load(host, mod);
            Equal(54, Call(r, "Compute", 3));
            Equal(54, Call(r, "Other", 3));
        });
        test("ModifyArgs throws inside the original exception region, finally still runs and Return is skipped", () =>
        {
            string alternate = f.Revision(Host.Replace("saved += 5;", "Count++; saved += 5;"));
            var mod = f.Plugin("""
                [ModifyArgs("Guarded", typeof(Model), "Scale")]
                public static void Fail(ref int n, ref int b) => throw new ArgumentException();
                [Inject("Guarded", At.Return)] public static void Observe(CallbackInfo<int> ci) => Model.Count += 10;
                """);
            using var r = MixinRuntime.Load(alternate, mod);
            try { Call(r, "Guarded", 2); throw new Exception("Handler never ran"); }
            catch (ArgumentException) { }
            Equal(1, Call(r, "GetCount"));
        });
        test("The local inspector distinguishes a store on only one branch from a dominating assignment", () =>
        {
            var view = LocalInspection.Inspect(host, "Model", "Compute").Single();
            Equal(true, view.Locals[0].Type.EndsWith("System.Int32") && view.Locals[0].Stores.Length == 1);
            Equal(true, view.Sites.Single(s => s.Instruction.Contains("::Scale(")).Assigned.SequenceEqual([0,1]));
            var partial = LocalInspection.Inspect(host, "Model", "Maybe").Single();
            Equal(0, partial.Sites.Single(s => s.Instruction.Contains("::Scale(")).Assigned.Length);
            Equal(2, LocalInspection.Inspect(f.Host, "Model", "Pick").Length);
            Reject("AM112", () => LocalInspection.Inspect(host, "Other", "Compute"));
            Reject("AM120", () => LocalInspection.Inspect(host, "Model", "Gone"));
        });
        test("A captured local is read by value, batch slots are passed by address without boxing or arrays", () =>
        {
            var result = MixinWeaver.Weave(host, batch);
            using var assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(result.Host.Bytes.ToArray()));
            var body = assembly.MainModule.GetType("Model").Methods.Single(m => m.Name == "Compute").Body;
            Equal(2, body.Instructions.Count(i => i.OpCode.Code is Code.Ldloca or Code.Ldloca_S &&
                ((VariableDefinition)i.Operand).Index >= 2));
            Equal(false, body.Instructions.Any(i => i.OpCode.Code is Code.Newarr or Code.Box or Code.Unbox_Any));
            var file = f.TemporaryFile("already.dll", result.Host.Bytes.ToArray());
            Reject("AM105", () => LocalInspection.Inspect(file, "Model", "Compute"));
        });
        test("Hook report, local layout, audit chain and round-tripped baseline agree", () =>
        {
            var result = MixinWeaver.Weave(host, batch);
            var plan = PlanSnapshot.Parse(result.Snapshot().ToJson());
            var hook = plan.Hooks.Single();
            Equal(HookKind.ModifyArgs, hook.Point);
            Equal(2, hook.ModifiedArguments.Length);
            Equal(new CapturedLocal(0, plan.Targets.Single().Locals[0]), hook.CapturedLocals.Single());
            var audit = result.Snapshot().CompareTo(plan);
            Equal(AuditStatus.Ready, audit.Status);
            var link = audit.Sites.Single().Chain.Single();
            Equal(true, hook.CapturedLocals.SequenceEqual(link.CapturedLocals) &&
                hook.ModifiedArguments.SequenceEqual(link.ModifiedArguments));
            Equal(result.Host.Sha256, MixinWeaver.Weave(host, batch).Host.Sha256);
        });
        test("Plan rejects nonexistent, duplicate, mistyped, misplaced and null captures and altered argument lists", () =>
        {
            var plan = MixinWeaver.Weave(host, batch).Snapshot();
            var hook = plan.Hooks.Single();
            var local = hook.CapturedLocals.Single();
            foreach (var fake in new[]
            {
                hook with { CapturedLocals = [local with { Index = 40 }] },
                hook with { CapturedLocals = [local, local] },
                hook with { CapturedLocals = [local with { Type = "Bogus" }] },
                hook with { CapturedLocals = [null!] },
                hook with { ModifiedArguments = [] },
                hook with { ModifiedArguments = [hook.ModifiedArguments[0]] },
                hook with { ModifiedArguments = ["invalid", "invalid"] },
                hook with { Point = HookKind.Head, ModifiedArguments = [] }
            })
                Reject("AM160", () => PlanSnapshot.Parse((plan with { Hooks = [fake] }).ToJson()));
            var target = plan.Targets.Single();
            Reject("AM160", () => PlanSnapshot.Parse((plan with { Targets = [target with { CaptureStores = [] }] }).ToJson()));
            Reject("AM160", () => PlanSnapshot.Parse((plan with { SchemaVersion = 5 }).ToJson()));
        });
        test("A distant producer change with identical call offset, slot type and site window needs review", () =>
        {
            var plan = MixinWeaver.Weave(host, batch).Snapshot();
            var changed = f.Revision(Host.Replace("int saved = n + 2;", "int saved = n + 6;"));
            var current = MixinWeaver.Weave(changed, batch).Snapshot();
            Equal(plan.Targets.Single().Sites.Single(), current.Targets.Single().Sites.Single());
            var report = current.CompareTo(plan);
            Equal(AuditStatus.Review, report.Status);
            var change = report.Findings.Single(x => x.Code == "AM165");
            Equal(true, change.Before!.Contains("ldc.i4.2") && change.After!.Contains("ldc.i4.6"));
        });
        test("Captures on a later AlsoTarget cannot silently bind to uninitialized locals", () =>
            Reject("AM213", () => MixinWeaver.Weave(host, f.Plugin("[AlsoTarget(\"Maybe\")] " + Batch))));
        test("A single unassigned normal exit invalidates the shared Return capture", () =>
            Reject("AM213", () => MixinWeaver.Weave(host, f.Plugin("""
                [Inject("Early", At.Return)] public static void End([LocalCapture(0)] int n, CallbackInfo<int> ci) { }
                """))));
        test("Audit collects a missing slot, wrong type and missing path with the failing IL offset", () =>
        {
            var report = MixinWeaver.Audit(new(host, [f.Plugin(Batch.Replace("Compute", "Maybe")),
                f.Plugin(Batch.Replace("Capture(0)", "Capture(99)")), f.Plugin(Batch.Replace("int saved", "short saved"))], []));
            Equal(AuditStatus.Blocked, report.Status);
            Equal("AM211,AM212,AM213", string.Join(",", report.Findings.Select(x => x.Code).Order()));
            Equal(true, report.Findings.Single(x => x.Code == "AM213").Message.Contains("IL_"));
        });
        test("LocalCapture refuses a local assigned only via an address, including a zero-initialized method", () =>
        {
            var rewritten = f.Revision(Host.Replace("int saved = n + 3;", "int saved; Init(out saved);")
                .Replace("static void Keep(", "static void Init(out int n) { n = 42; } static void Keep("));
            Reject("AM213", () => MixinWeaver.Weave(rewritten, f.Plugin(Batch.Replace("Compute", "Other"))));
        });
        test("Valid analyzer declarations include optional captures, callbacks, receiver and batch parameters", () =>
        {
            f.Analyzer(null, Chain, hostPath: host);
            f.Analyzer(null, Observe, hostPath: host);
            f.Analyzer(null, Virtual, hostPath: host);
            f.Analyzer(null, Batch.Replace("[ModifyArgs(", "[Group(\"g\")] [ModifyArgs("));
        });
        const string head = """[Inject("Compute", At.Head)] public static void Head([LocalCapture(0)] int x, CallbackInfo<int> ci) { }""";
        const string single = """[ModifyArg("Cost", typeof(Model), "Scale", 1)] public static int Bad([LocalCapture(0)] int x) => x;""";
        const string gap = """[Inject("Compute", At.Return)] public static void Bad([LocalCapture(0)] int x, int n, CallbackInfo<int> ci) { }""";
        const string ctor = """[Inject(Constructors.Instance, At.Return)] public static void Bad([LocalCapture(0)] int x, CallbackInfo ci) { }""";
        const string wrongReceiver = """[ModifyArgs("Price", typeof(Model), "Pay", CaptureReceiver=true)] public static void Bad(string r, ref int a) { }""";
        foreach (var (label, code, analyzer, declaration) in new (string, string, string?, string)[]
        {
            ("head", "AM210", "ASA018", head),
            ("constructor", "AM210", "ASA018", ctor),
            ("other hook", "AM210", "ASA018", single),
            ("misplaced capture", "AM210", "ASA018", gap),
            ("negative slot", "AM210", "ASA018", Batch.Replace("Capture(0)", "Capture(-1)")),
            ("duplicate", "AM210", "ASA018", Batch.Replace("int saved", "int saved, [LocalCapture(0)] int extra")),
            ("ref local", "AM210", "ASA018", Batch.Replace("int saved", "ref int saved")),
            ("out of range", "AM211", null, Batch.Replace("Capture(0)", "Capture(11)")),
            ("local type", "AM212", null, Batch.Replace("int saved", "short saved")),
            ("control flow", "AM213", null, Batch.Replace("Compute", "Maybe")),
            ("missing ref", "AM214", "ASA019", Batch.Replace("ref int a", "int a")),
            ("in argument", "AM214", "ASA019", Batch.Replace("ref int b", "in int b").Replace("b += 2;", "")),
            ("ref readonly", "AM214", "ASA019", Batch.Replace("ref int b", "ref readonly int b").Replace("b += 2;", "")),
            ("out argument", "AM214", "ASA019", Batch.Replace("ref int b", "out int b").Replace("b += 2;", "b = 2;")),
            ("nonvoid", "AM214", "ASA019", Batch.Replace("void Both", "int Both").Replace("b += 2;", "return b;")),
            ("wrong receiver", "AM214", "ASA019", wrongReceiver),
            ("static receiver", "AM214", null, Batch.Replace("\"Scale\")", "\"Scale\", CaptureReceiver=true)").Replace("Both(", "Both(Model m, ")),
            ("wrong count", "AM214", null, Batch.Replace("ref int a,", "ref int a, ref int c,")),
            ("argument type", "AM214", null, Batch.Replace("ref int a", "ref long a")),
            ("no arguments", "AM214", "ASA019", """[ModifyArgs("Touch", typeof(Model), "Print")] public static void Bad() { }"""),
            ("optional miss", "AM214", "ASA019", Batch.Replace("\"Compute\"", "\"Gone\"").Replace("\"Scale\")", "\"Scale\", Require=0)").Replace("ref int a", "int a")),
            ("filter mismatch", "AM214", "ASA019", Batch.Replace("\"Scale\")", "\"Scale\", CallParameterTypes=new[] { typeof(int), typeof(long) })")),
            ("byref call", "AM132", null, """[ModifyArgs("Bad", typeof(Model), "Keep")] public static void Bad(ref int a) { }"""),
        })
        {
            test("Capture preflight rejects " + label, () =>
                Reject(code, () => MixinWeaver.Weave(host, f.Plugin(declaration))));
            if (analyzer != null) test("Analyzer catches " + label, () => f.Analyzer(analyzer, declaration));
        }
    }
}
