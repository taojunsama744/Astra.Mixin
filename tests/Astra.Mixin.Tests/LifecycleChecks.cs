using System.Reflection;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Tests;

internal static class LifecycleChecks
{
    private const string Host = """
        using System;
        public static class Log
        {
            public static string Trace = "";
            public static string Add(string value) { Trace += value; return value; }
        }
        public abstract class Parent
        {
            protected Parent() { Log.Add("B"); Probe(); }
            protected abstract void Probe();
        }
        public sealed class Page : Parent
        {
            private readonly string label = Log.Add("F");
            static Page() { Log.Add("S"); }
            public Page() : this("guest") { Log.Add("0"); }
            public Page(string text) : this(text.Length) { Log.Add("1"); }
            public Page(int n)
            {
                try
                {
                    if (n < 0) throw new ArgumentException();
                    Log.Add("2");
                    if (n == 0) return;
                    n = 900;
                }
                finally { Log.Add("!"); }
            }
            public Page(bool other) { Log.Add("3"); if (other) _ = new Page(false); }
            protected override void Probe() {}
            public string Read() => label;
            public static void Ping() => Log.Add("P");
        }
        public class Box
        {
            public static int Count;
            public static int Get() => Count;
            public int Value() => 0;
        }
        """;
    private const string Patch = """
        using System.Collections.Generic;
        using Astra.Mixin;
        [Mixin(typeof(Page), Id = "journal", Priority = 10)]
        public class Journal
        {
            [Unique] private readonly List<string> history = new() { Log.Add("H") };
            [Unique] private readonly int start = 7;
            [Unique] private static readonly List<string> cache = Create();
            [Unique] private static List<string> Create()
            {
                try { return new List<string> { Log.Add("C") }; }
                finally { Log.Add("D"); }
            }
            [Inject(Constructors.Static, At.Return)]
            public static void Loaded(CallbackInfo ci) => Log.Add(cache[0].ToLowerInvariant());
            [Inject("Probe", At.Head)]
            private void DuringBase(CallbackInfo ci) { Log.Add(history[0].ToLowerInvariant()); history.Add("b"); }
            [Inject(Constructors.Instance, At.Return, ParameterTypes = new[] { typeof(int) })]
            private void Inner(int n, CallbackInfo ci) { history.Add(n.ToString()); Log.Add("i"); }
            [Inject(".ctor", At.Return, ParameterTypes = new[] { typeof(string) })]
            private void Middle(CallbackInfo ci) { history.Add("m"); Log.Add("m"); }
            [Inject(".ctor", At.Return, ParameterTypes = new System.Type[0])]
            private void Outer(CallbackInfo ci) { history.Add("o"); Log.Add("o"); }
            [ModifyReturnValue("Read")]
            private string Show(string label) => label + start + string.Join("", history);
        }
        [Mixin(typeof(Box))]
        public class Counting
        {
            [Shadow] private static int Count;
            [Unique] private static readonly int Seed = 40;
            [Unique] private readonly int[] numbers = new int[] { 1, 2 };
            [Inject(".cctor", At.Return)]
            public static void Boot(CallbackInfo ci) => Count += Seed;
            [ModifyReturnValue("Value")] private int Read(int n) => numbers[1] + n;
        }
        """;

    private static (string Host, string Mod) Build(Fixture f)
    {
        var host = f.Component("life", "Life", Host);
        return (host, f.Component("life", "History", Patch, host));
    }

    public static WeaveResult ForVerification(Fixture f)
    {
        var (host, mod) = Build(f);
        return MixinWeaver.Weave(host, mod);
    }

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
    private static string Trace(MixinRuntime runtime) =>
        (string)runtime.Host.GetType("Log")!.GetField("Trace")!.GetValue(null)!;
    private static string Read(object instance) => (string)instance.GetType().GetMethod("Read")!.Invoke(instance, null)!;

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var (host, mod) = Build(f);
        var request = new WeaveRequest(host, [mod], []);
        string Extra(string name, string text) => f.Component("life", name, "using Astra.Mixin; " + text, host);
        const string boot = "CDSc";
        const string root = "HFBh";

        test("Three-deep delegation shares one readonly list and runs each matching Return inside-out", () =>
        {
            using var runtime = MixinRuntime.Load(host, mod);
            var page = runtime.Host.GetType("Page")!;
            Equal("", Trace(runtime));
            var first = Activator.CreateInstance(page)!;
            Equal("F7Hb5mo", Read(first));
            Equal(boot + root + "2!i1m0o", Trace(runtime));
            var second = Activator.CreateInstance(page, [0])!;
            Equal("F7Hb0", Read(second));
            Equal("F7Hb5mo", Read(first));
            Equal(boot + root + "2!i1m0o" + root + "2!i", Trace(runtime));
        });
        test("A second root containing newobj initializes itself and each nested object", () =>
        {
            using var runtime = MixinRuntime.Load(host, mod);
            var another = Activator.CreateInstance(runtime.Host.GetType("Page")!, [true])!;
            Equal("F7Hb", Read(another));
            Equal(boot + root + "3" + root + "3", Trace(runtime));
        });
        test("Throwing constructor runs finally and skips its Return", () =>
        {
            using var runtime = MixinRuntime.Load(host, mod);
            try { Activator.CreateInstance(runtime.Host.GetType("Page")!, [-1]); throw new Exception("No error"); }
            catch (TargetInvocationException e) when (e.InnerException is ArgumentException) { }
            Equal(boot + root + "!", Trace(runtime));
        });
        test("Unique fields keep actual CLR initonly metadata and per-object identity", () =>
        {
            using var runtime = MixinRuntime.Load(host, mod);
            var type = runtime.Host.GetType("Page")!;
            var fields = type.GetFields(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .Where(field => field.Name.StartsWith("<>Astra_", StringComparison.Ordinal)).ToArray();
            Equal(3, fields.Length);
            Equal(true, fields.All(field => field.IsPrivate && field.IsInitOnly));
            var list = fields.Single(field => field.Name.EndsWith("_history", StringComparison.Ordinal));
            Equal(false, ReferenceEquals(list.GetValue(Activator.CreateInstance(type)), list.GetValue(Activator.CreateInstance(type))));
        });
        test("Generated cctor runs once on concurrent first use, statics remain context-local", () =>
        {
            var woven = MixinWeaver.Weave(request);
            for (int i = 0; i < 2; i++)
            {
                using var runtime = new MixinRuntime(woven);
                var type = runtime.Host.GetType("Box")!;
                Equal(false, type.Attributes.HasFlag(System.Reflection.TypeAttributes.BeforeFieldInit));
                Parallel.For(0, 24, _ => Equal(40, type.GetMethod("Get")!.Invoke(null, null)));
                Equal(2, type.GetMethod("Value")!.Invoke(Activator.CreateInstance(type), null));
                type.GetField("Count")!.SetValue(null, 500);
                Equal(500, type.GetMethod("Get")!.Invoke(null, null));
            }
        });
        test("Static and instance hooks work on their own including explicit receiver and normal argument snapshot", () =>
        {
            var observer = Extra("Observer", """
                [Mixin(typeof(Page))] public static class End
                {
                    [Inject(".ctor", At.Return, ParameterTypes = new[] { typeof(int) }, CaptureInstance = true)]
                    public static void After(Page page, int n, CallbackInfo ci) => Log.Add(page.Read() + n);
                }
                [Mixin(typeof(Box))] public static class Start
                {
                    [Inject(Constructors.Static, At.Return)]
                    public static void Boot(CallbackInfo ci) => Box.Count++;
                }
                """);
            using var runtime = MixinRuntime.Load(host, observer);
            _ = Activator.CreateInstance(runtime.Host.GetType("Page")!, [42]);
            Equal("SFB2!F42", Trace(runtime));
            Equal(1, runtime.Host.GetType("Box")!.GetMethod("Get")!.Invoke(null, null));
        });
        test("Priorities then ordinal IDs order initializer blocks independently of DLL order", () =>
        {
            string Step(string assembly, string id, int priority) => Extra(assembly, $$"""
                [Mixin(typeof(Page), Id="{{id}}", Priority={{priority}})]
                public class Mod
                {
                    [Unique] readonly string a = Log.Add("{{id}}");
                    [Unique] readonly string b = Log.Add("-");
                    [Unique] static readonly string c = Log.Add("{{id}}");
                    [ModifyReturnValue("Read")] string Show(string s) => s + a + b + c;
                }
                """);
            var a = Step("Alpha", "Z", 2);
            var b = Step("Beta", "B", 1);
            var c = Step("Charlie", "A", 1);
            var woven = MixinWeaver.Weave(host, a, b, c);
            Equal(woven.Host.Sha256, MixinWeaver.Weave(host, c, a, b).Host.Sha256);
            using var runtime = new MixinRuntime(woven);
            var page = Activator.CreateInstance(runtime.Host.GetType("Page")!, [false])!;
            Equal("FZ-ZA-AB-B", Read(page));
            Equal("ZABSZ-A-B-FB3", Trace(runtime));
        });
        test("Initialization alone works with Overwrite and leaves unrelated BeforeFieldInit intact", () =>
        {
            var noHooks = Extra("FieldOnly", """
                [Mixin(typeof(Box))] public class Numbers
                {
                    [Unique] private readonly int n = Create();
                    [Unique] private static int Create() => System.DateTime.Today.Year > 0 ? 8 : 10;
                    [Overwrite] private int Value() => n;
                }
                """);
            var result = MixinWeaver.Weave(host, noHooks);
            Equal(0, result.Hooks.Count);
            Equal(ConstructorKind.Root, PlanSnapshot.Parse(result.Snapshot().ToJson()).Constructors.Single().Kind);
            using var runtime = new MixinRuntime(result);
            var box = runtime.Host.GetType("Box")!;
            Equal(true, box.Attributes.HasFlag(System.Reflection.TypeAttributes.BeforeFieldInit));
            Equal(8, box.GetMethod("Value")!.Invoke(Activator.CreateInstance(box), null));
        });
        test("Static initializer alone synthesizes a type constructor without an extra callback", () =>
        {
            var plugin = Extra("OnlyStatic", """
                [Mixin(typeof(Box))] public static class Seed
                {
                    [Unique] static readonly string prefix = Log.Add("Z");
                    [Overwrite] static int Get() => prefix.Length;
                }
                """);
            var result = MixinWeaver.Weave(host, plugin);
            Equal(true, PlanSnapshot.Parse(result.Snapshot().ToJson()).Constructors.Single().Synthesized);
            using var runtime = new MixinRuntime(result);
            Equal(1, runtime.Host.GetType("Box")!.GetMethod("Get")!.Invoke(null, null));
            Equal("Z", Trace(runtime));
        });
        test("Two Static callbacks share one synthesized cctor and honor Order", () =>
        {
            var both = Extra("Callbacks", """
                [Mixin(typeof(Box))] public static class Boot
                {
                    [Inject(".cctor", At.Return, Order = 9)] public static void A(CallbackInfo ci) => Log.Add("A");
                    [Inject(".cctor", At.Return, Order = -9)] public static void B(CallbackInfo ci) => Log.Add("B");
                }
                """);
            var result = MixinWeaver.Weave(host, both);
            Equal(true, result.Constructors.Single().Synthesized);
            Equal(2, result.Hooks.Count);
            using var runtime = new MixinRuntime(result);
            var box = runtime.Host.GetType("Box")!;
            _ = Activator.CreateInstance(box);
            _ = Activator.CreateInstance(box);
            Equal("BA", Trace(runtime));
        });
        test("Failed static constructor skips Return and the CLR caches failure per type", () =>
        {
            var next = f.Component("throwing", "Life", Host.Replace("Log.Add(\"S\");",
                "Log.Add(\"S\"); if (Log.Trace.Length > 0) throw new Exception();"));
            using var runtime = MixinRuntime.Load(next, mod);
            for (int i = 0; i < 2; i++)
            {
                try { runtime.Host.GetType("Page")!.GetMethod("Ping")!.Invoke(null, null); throw new Exception("No error"); }
                catch (TargetInvocationException e) when (e.InnerException is TypeInitializationException) { }
            }
            Equal("CDS", Trace(runtime));
        });
        test("Initializer exceptions never enter host try blocks or callbacks", () =>
        {
            var fault = Extra("Fault", """
                [Mixin(typeof(Page))] public class Bad
                {
                    [Unique] readonly int fail = Fail();
                    [Unique] static int Fail() => throw new System.InvalidOperationException("boom");
                    [Inject(".ctor", At.Return, ParameterTypes = new[]{typeof(int)})]
                    void Done(CallbackInfo ci) => Log.Add("called");
                }
                """);
            using var runtime = MixinRuntime.Load(host, fault);
            try { Activator.CreateInstance(runtime.Host.GetType("Page")!, [42]); throw new Exception("No error"); }
            catch (TargetInvocationException e) when (e.InnerException?.Message == "boom") { }
            Equal("S", Trace(runtime));
        });
        test("Schema 4 preserves chain, original bodies and declared initializer order", () =>
        {
            var original = MixinWeaver.Weave(request).Snapshot();
            var parsed = PlanSnapshot.Parse(original.ToJson());
            Equal(7, parsed.Constructors.Length);
            Equal(2, parsed.Constructors.Count(c => c.Kind == ConstructorKind.Delegating && c.Initializers.Length == 0));
            Equal(2, parsed.Constructors.Count(c => c.Kind == ConstructorKind.Root && c.Initializers.Length == 2));
            Equal(1, parsed.Constructors.Count(c => c.Synthesized && c.BeforeFieldInit));
            Equal(5, parsed.Members.Count(m => m.IsReadOnly && m.HasInitializer));
            Equal(0, parsed.CompareTo(original).Findings.Length);
            Equal(0, MixinWeaver.Audit(request, parsed).Findings.Length);
            Equal(7, MixinWeaver.Audit(request).Constructors.Length);
        });
        test("A changed unhooked constructor and generated-to-existing cctor both require review", () =>
        {
            var baseline = MixinWeaver.Weave(request).Snapshot();
            var next = f.Component("life2", "Life", Host.Replace("Log.Add(\"3\")", "Log.Add(\"4\")")
                .Replace("public static int Count;", "public static int Count = 3;"));
            var audit = MixinWeaver.Audit(request with { HostPath = next }, baseline);
            Equal(AuditStatus.Review, audit.Status);
            Equal(2, audit.Findings.Count(x => x.Code == "AM193"));
        });
        test("Template expression drift identifies affected roots without exposing string literals", () =>
        {
            var before = MixinWeaver.Weave(request).Snapshot();
            var next = f.Component("life3", "History", Patch.Replace("Log.Add(\"H\")", "Log.Add(\"PRIVATE_STRING\")"), host);
            var after = MixinWeaver.Weave(host, next).Snapshot();
            var audit = after.CompareTo(before);
            Equal(2, audit.Findings.Count(d => d.Code == "AM193"));
            Equal(false, after.ToJson().Contains("PRIVATE_STRING") || audit.ToJson().Contains("PRIVATE_STRING"));
        });
        test("Reject missing, duplicated, mistyped and cyclic lifecycle bindings in baselines", () =>
        {
            var plan = MixinWeaver.Weave(request).Snapshot();
            void Invalid(PlanSnapshot bad) => Reject("AM160", () => PlanSnapshot.Parse(bad.ToJson()));
            Invalid(plan with { SchemaVersion = 3 });
            Invalid(plan with { Constructors = [] });
            var root = plan.Constructors.First(c => c.Kind == ConstructorKind.Root);
            var chain = plan.Constructors.First(c => c.Kind == ConstructorKind.Delegating);
            var stat = plan.Constructors.First(c => c.Synthesized);
            Invalid(plan with { Constructors = [.. plan.Constructors, root] });
            void Modify(ConstructorReport c, ConstructorReport bad) =>
                Invalid(plan with { Constructors = plan.Constructors.Select(x => x == c ? bad : x).ToArray() });
            Modify(root, root with { Initializers = [] });
            Modify(root, root with { Initializers = [root.Initializers[0], root.Initializers[0]] });
            Modify(root, root with { Initializers = stat.Initializers });
            Modify(root, root with { Initializers = [null!] });
            Modify(root, root with { Synthesized = true });
            Modify(chain, chain with { Calls = chain.Method });
            Modify(chain, chain with { Initializers = root.Initializers });
            Modify(stat, stat with { BodySha256 = new string('0', 64) });
            Modify(stat, stat with { Calls = root.Method });
            Invalid(plan with { Hooks = plan.Hooks.Select(h => h.Target == chain.Method ? h with { Cancellable = true } : h).ToArray() });
        });

        void InvalidHandler(string title, string code, string declaration) =>
            test(title, () => Reject(code, () => MixinWeaver.Weave(host,
                Extra("BadHook", "[Mixin(typeof(Page))] public static class Bad { " + declaration + " }"))));
        const string cb = " public static void End(CallbackInfo ci) {}";
        InvalidHandler("Reject Head before base construction", "AM190", "[Inject(Constructors.Instance, At.Head)]" + cb);
        InvalidHandler("Reject cancellable static constructor", "AM190", "[Inject(\".cctor\", At.Return, Cancellable=true)]" + cb);
        InvalidHandler("Reject instance constructor overload ambiguity", "AM120", "[Inject(\".ctor\", At.Return)]" + cb);
        InvalidHandler("Reject constructor transform", "AM190", "[ModifyReturnValue(\".ctor\")] public static int R(int n) => n;");
        InvalidHandler("Reject constructor instruction patch", "AM190", "[ModifyConstant(\".ctor\", 1)] public static int R(int n) => n;");
        InvalidHandler("Reject static constructor capture", "AM123", "[Inject(\".cctor\", At.Return, CaptureInstance=true)]" + cb);
        InvalidHandler("Reject invalid static constructor signature", "AM120", "[Inject(\".cctor\", At.Return, ParameterTypes=new[]{typeof(int)})]" + cb);
        InvalidHandler("A valid callback cannot authorize later Head through the same target cache",
            "AM190", "[Inject(\".cctor\", At.Return)]" + cb + "[Inject(\".cctor\", At.Head)]" + cb.Replace("End", "Start"));
        void InvalidMember(string title, string code, string members) =>
            test(title, () => Reject(code, () => MixinWeaver.Weave(host, Extra("InvalidSeed",
                "[Mixin(typeof(Box))] public class Bad { " + members + " [Overwrite] int Value() => 1; }"))));
        InvalidMember("Reject a conditional initializer writing foreign static storage", "AM191",
            "[Unique] int n = Box.Count == 0 ? (Box.Count = 100) : Box.Get();");
        InvalidMember("Reject static shadow store from initializer", "AM191", "[Shadow] static int Count = 9;");
        InvalidMember("Reject parameterized template constructor", "AM170", "[Unique] int n = 3; public Bad(int x) {}");
        test("Reject inaccessible type used only by an initializer", () =>
        {
            var hidden = Extra("Hidden", """
                internal static class Factory { public static int Next() => 3; }
                [Mixin(typeof(Box))] public class Bad
                {
                    [Unique] int n = Factory.Next();
                    [Overwrite] int Value() => n;
                }
                """);
            Reject("AM173", () => MixinWeaver.Weave(host, hidden));
        });
        void Broken(string title, Action<MethodDefinition, Instruction> alter) => test(title, () =>
        {
            using var module = ModuleDefinition.ReadModule(host);
            var ctor = module.GetType("Box").Methods.Single(m => m.IsConstructor);
            var edge = ctor.Body.Instructions.Single(i => i.OpCode.Code == Code.Call);
            alter(ctor, edge);
            using var stream = new MemoryStream();
            module.Write(stream);
            var broken = f.TemporaryFile("Life.dll", stream.ToArray());
            var audit = MixinWeaver.Audit(request with { HostPath = broken });
            Equal(AuditStatus.Blocked, audit.Status);
            Equal("AM192", audit.Findings.Single().Code);
            Reject("AM192", () => MixinWeaver.Weave(broken, mod));
        });
        Broken("Block missing base call", (ctor, edge) => ctor.Body.Instructions.Remove(edge));
        Broken("Block cyclic delegation", (ctor, edge) => edge.Operand = ctor);
        Broken("Block ambiguous base calls", (ctor, edge) =>
            ctor.Body.GetILProcessor().InsertAfter(edge, Instruction.Create(OpCodes.Call, (MethodReference)edge.Operand)));

        test("Analyzer accepts readonly initializers and constructor Return", () => f.Analyzer(null,
            "[Unique] readonly int n=1; [Inject(Constructors.Instance, At.Return)] void End(CallbackInfo ci) {}", true));
        test("Analyzer accepts synthesized static constructor", () => f.Analyzer(null, "[Inject(Constructors.Static, At.Return)]" + cb));
        test("Analyzer flags constructor Head", () => f.Analyzer("ASA013", "[Inject(\".ctor\", At.Head)]" + cb));
        test("Analyzer flags constructor cancellation", () => f.Analyzer("ASA013",
            "[Inject(\".ctor\", At.Return, Cancellable=true)]" + cb));
        test("Analyzer flags constructor transform", () => f.Analyzer("ASA013",
            "[ModifyConstant(\".cctor\", 1)] public static int Map(int n)=>n;"));
        test("Analyzer flags implicit receiver in static constructor", () => f.Analyzer("ASA013",
            "[Unique] int n=1; [Inject(\".cctor\", At.Return)] void On(CallbackInfo ci) {}", true));
        test("Analyzer flags explicit template instance logic", () => f.Analyzer("ASA014",
            "[Unique] int n; public Patch(){n++;}", true));
        test("Analyzer flags explicit template static constructor", () => f.Analyzer("ASA014",
            "[Unique] static int n; static Patch(){n=1;}"));
    }
}
