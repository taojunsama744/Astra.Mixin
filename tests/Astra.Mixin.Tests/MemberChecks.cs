using System.Reflection;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class MemberChecks
{
    private const string Host = """
        public class Ledger
        {
            private int _balance = 10;
            private readonly int _rate = 2;
            private static int _total;
            private int Scale(int n) => n * _rate;
            private int Scale(string n) => n.Length;
            public int Read() => _balance;
            public int Add(int n) => _balance += n;
            public static int Total(int n) => _total + n;
            public static int Double(int n) => n * 2;
            public static int Quote(int n) => Double(n);
            public int visits = 99;
            public int Next(int n) => -1;
        }
        """;

    private const string First = """
        [Shadow("_balance")] private int amount;
        [Shadow("Scale")] private int Convert(int n) => throw new NotSupportedException();
        [Unique] private int visits;
        [Unique] private int Next(int n) => Convert(n) + ++visits;
        [Inject("Add", At.Head, Cancellable = true)]
        private void Start(ref int n, CallbackInfo<int> ci)
        {
            if (n < 0) { ci.CancelWith(amount); return; }
            n = Next(n);
        }
        [Inject("Add", At.Return)]
        private void End(int n, CallbackInfo<int> ci) => ci.ReturnValue = ++amount;
        """;

    private const string Second = """
        [Shadow] private int _rate;
        [Unique] private int visits;
        [Unique] private int Next(int n) => n + (visits += 10) + _rate;
        [ModifyReturnValue("Add")] private int End(int value) => Next(value);
        """;

    private const string Statics = """
        [Shadow] private static int _total;
        [Unique] private static int visits;
        [Unique] private static int Next(int n) => n + ++visits;
        [ModifyReturnValue("Total")] public static int Sum(int n) => Next(n) + ++_total;
        [WrapOperation("Quote",typeof(Ledger),"Double")]
        public static int Wrap(int n, Func<int,int> next) => next(Next(n));
        [ModifyExpressionValue("Quote", typeof(Ledger),"Double")]
        public static int Adjust(int n) => Next(n);
        """;

    private const string Branches = """
        [Shadow("Scale")] protected abstract int Factor(int n);
        [Unique] private int last;
        [Unique] private int Price(int a, int b, int c, int d, int e)
        {
            try {
                switch (e) {
                    case 0: return Factor(a);
                    case 1: return b;
                    case 2: return c;
                    case 3: return d;
                    case 4: return -e;
                    default: throw new InvalidOperationException();
                }
            } catch (InvalidOperationException) when (e == 5) { return 90; }
            finally { last++; }
        }
        [Inject("Add", At.Return)] public void Change(int n, CallbackInfo<int> ci)
            => ci.ReturnValue = Price(2,3,5,7,n) + last;
        """;

    private static string Mod(Fixture f, string host, string name, string body, int priority = 0) =>
        f.Component(name, name, $$"""
            using Astra.Mixin;
            using System;
            [Mixin(typeof(Ledger), Id="{{name}}", Priority={{priority}})]
            public abstract class Patch
            {
                {{body}}
            }
            """, host);

    public static WeaveResult ForVerification(Fixture f)
    {
        var host = f.Component("ledger", "LedgerHost", Host);
        return MixinWeaver.Weave(host, Mod(f, host, "Bonus", First, 100), Mod(f, host, "Count", Second),
            Mod(f, host, "Stats", Statics), Mod(f, host, "Switch", Branches));
    }

    public static WeaveResult Batch(Fixture f)
    {
        var host = f.Component("batch", "BatchHost", Host);
        var mods = Enumerable.Range(0, 100).Select(i => Mod(f, host, $"Shared{i:D3}", """
            [Shadow] private int _balance;
            [Unique] private int visits;
            [Unique] private int Next() => _balance + ++visits;
            [ModifyReturnValue("Read")] private int Add(int n) => n + Next();
            """)).ToArray();
        return MixinWeaver.Weave(host, mods);
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static int Call(object receiver, string method, params object[] args) =>
        (int)receiver.GetType().GetMethod(method)!.Invoke(receiver, args)!;

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MixinException e) when (e.Code == code) { return; }
        throw new Exception($"Expected {code}.");
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var host = f.Component("ledger", "LedgerHost", Host);
        var first = Mod(f, host, "Bonus", First, 100);
        var second = Mod(f, host, "Count", Second);
        var both = new[] { first, second };
        RegisterValidation(f, host, first, test);
        test("One hundred DLLs with identical template names retain per-account state under concurrent calls", () =>
        {
            var result = Batch(f);
            var plan = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Check(plan.Members.Length == 400 && plan.Members.Where(m => m.Kind != MemberKind.ShadowField)
                .Select(m => m.Name).Distinct().Count() == 300, "overlapping members");
            using var runtime = new MixinRuntime(result);
            var type = runtime.Host.GetType("Ledger")!;
            Parallel.For(0, 32, _ =>
            {
                var account = Activator.CreateInstance(type)!;
                for (int i = 1; i <= 10; i++)
                    Check(Call(account, "Read") == 10 + 100 * (10 + i), "a counter crossed object or mod boundaries");
            });
        });
        test("Two mods bind real private members, keep independent counters and cancel before mutation", () =>
        {
            using var runtime = MixinRuntime.Load(host, both);
            var target = runtime.Host.GetType("Ledger")!;
            var a = Activator.CreateInstance(target)!;
            var b = Activator.CreateInstance(target)!;
            Check(Call(a, "Add", 2) == 28 && Call(a, "Read") == 16, "first transaction");
            Check(Call(a, "Add", -1) == 16 && Call(a, "Add", 2) == 45, "cancel or second transaction");
            Check(Call(b, "Add", 2) == 28 && Call(b, "Read") == 16, "instance state leaked");
            Check((int)target.GetField("visits")!.GetValue(a)! == 99 && Call(a, "Next", 0) == -1, "original hidden");
            var counts = target.GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                .Where(m => m.Name.EndsWith("_visits", StringComparison.Ordinal)).ToArray();
            Check(counts.Length == 2 && counts.All(m => m.IsPrivate) &&
                counts.Select(m => (int)m.GetValue(a)!).Order().SequenceEqual([2, 20]), "missing physical fields");
            Check(target.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic).Count(m =>
                m.IsPrivate && m.Name.EndsWith("_Next", StringComparison.Ordinal)) == 2, "helpers not private");
            Check(!runtime.Host.GetReferencedAssemblies().Any(n => n.Name is "Bonus" or "Count"),
                "copied code should not need a template DLL");
        });
        test("Static shadows, wrappers and transforms share one storage per load context", () =>
        {
            var result = MixinWeaver.Weave(host, Mod(f, host, "Stats", Statics));
            for (int i = 0; i < 2; i++)
            {
                using var runtime = new MixinRuntime(result);
                var a = Activator.CreateInstance(runtime.Host.GetType("Ledger")!)!;
                Check(Call(a, "Total", 1) == 3 && Call(a, "Quote", 2) == 11 && Call(a, "Total", 1) == 8,
                    "static bindings or unload boundaries");
            }
        });
        test("Abstract shadow, switch, fifth argument, catch filter and finally survive copying", () =>
        {
            using var runtime = MixinRuntime.Load(host, Mod(f, host, "Flow", Branches));
            var a = Activator.CreateInstance(runtime.Host.GetType("Ledger")!)!;
            int[] expected = [5, 5, 8, 11, 1, 96];
            for (int i = 0; i < expected.Length; i++) Check(Call(a, "Add", i) == expected[i], $"branch {i}");
            RejectException(a);
            Check(Call(a, "Add", 0) == 12, "exceptional finally");
            static void RejectException(object a)
            {
                try { Call(a, "Add", 6); }
                catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException) { return; }
                throw new Exception("filtered exception lost");
            }
        });
        test("Member names, plan and bytes are deterministic across reversed input order", () =>
        {
            var left = MixinWeaver.Weave(host, both);
            var right = MixinWeaver.Weave(host, second, first);
            var plan = left.Snapshot();
            Check(plan.SchemaVersion == PlanSnapshot.CurrentSchema && plan.Members.Length == 10 &&
                plan.Members.Count(m => m.Kind == MemberKind.Handler) == 3, "incomplete plan");
            Check(left.Host.Sha256 == right.Host.Sha256 && plan.ToJson() == right.Snapshot().ToJson(), "order matters");
            var saved = PlanSnapshot.Parse(plan.ToJson());
            var audit = MixinWeaver.Audit(new(host, both, []), saved);
            Check(audit.Status == AuditStatus.Ready && audit.ComparedToBaseline &&
                audit.Members.SequenceEqual(left.Members), "map lost on audit");
            Reject("AM160", () => PlanSnapshot.Parse((plan with { Members = [] }).ToJson()));
            Reject("AM160", () => PlanSnapshot.Parse((plan with { Members = [.. left.Members, left.Members[0]] }).ToJson()));
        });
        test("Upgraded private method with identical signature triggers a member review", () =>
        {
            var old = MixinWeaver.Weave(host, both).Snapshot();
            var next = f.Component("update", "LedgerHost", Host.Replace("n * _rate", "n + _rate"));
            var audit = MixinWeaver.Audit(new(next, both, []), old);
            Check(audit.Status == AuditStatus.Review && audit.Findings.Any(i => i.Code == "AM176" &&
                i.Handler!.Contains("Convert") && i.Before != i.After), "missed private implementation drift");
        });
        test("Changing read-only metadata on a shadow field requires review even without a write", () =>
        {
            var old = MixinWeaver.Weave(host, second).Snapshot();
            var next = f.Component("writable", "LedgerHost", Host.Replace("readonly int _rate", "int _rate"));
            var review = MixinWeaver.Weave(next, second).Snapshot().CompareTo(old);
            Check(review.Status == AuditStatus.Review && review.Findings.Any(i => i.Code == "AM176" &&
                i.Before!.Contains("readonly") && !i.After!.Contains("readonly")), "lost readonly modifier");
        });
        test("Partial, wrong-owner and legacy member maps are invalid baselines", () =>
        {
            var plan = MixinWeaver.Weave(host, first).Snapshot();
            var list = plan.Members;
            Reject("AM160", () => PlanSnapshot.Parse((plan with { Members = list[..^1] }).ToJson()));
            Reject("AM160", () => PlanSnapshot.Parse((plan with { SchemaVersion = 1 }).ToJson()));
            Reject("AM160", () => PlanSnapshot.Parse((plan with
                { Members = [list[0] with { TargetType = "Other" }, .. list[1..]] }).ToJson()));
            Reject("AM160", () => PlanSnapshot.Parse((plan with
                { Members = [list[0], list[1] with { BodySha256 = "bad" }, .. list[2..]] }).ToJson()));
        });
        test("Reference to a private external helper is rejected at merge time", () =>
        {
            var mod = f.Component("private", "Private", """
                using Astra.Mixin;
                [Mixin(typeof(Ledger))] public class Patch {
                    [Unique] int visits;
                    [ModifyReturnValue("Add")] private int End(int n) => Extra.Inc(n) + ++visits;
                }
                public static class Extra { internal static int Inc(int n) => n + 1; }
                """, host);
            Reject("AM173", () => MixinWeaver.Weave(host, mod));
        });
        test("Same-class helper overloads retain separate bindings and original parameter types", () =>
        {
            var mod = Mod(f, host, "Overloads", """
                [Unique] int Add(int n) => n + 4;
                [Unique] int Add(string s) => s.Length;
                [ModifyReturnValue("Read")] private int Adjust(int n) => Add(n) + Add("ok");
                """);
            using var runtime = MixinRuntime.Load(host, mod);
            Check(Call(Activator.CreateInstance(runtime.Host.GetType("Ledger")!)!, "Read") == 16, "overloads");
        });
        test("Static capture still passes the actual host to copied methods", () =>
        {
            var mod = Mod(f, host, "StaticCapture", """
                [Unique] static int rounds;
                [Inject("Add", At.Return, CaptureInstance=true)]
                public static void Copy(Ledger self, CallbackInfo<int> ci) => ci.ReturnValue = self.Read() + ++rounds;
                """);
            using var runtime = MixinRuntime.Load(host, mod);
            var account = Activator.CreateInstance(runtime.Host.GetType("Ledger")!)!;
            Check(Call(account, "Add", 1) == 12 && Call(account, "Add", 1) == 14, "captured receiver");
        });
        test("Merging into a referenced host library preserves the entry image and original files", () =>
        {
            var before = File.ReadAllBytes(host);
            var app = f.Component("ledger", "Store", """
                public static class Model { public static int Run(int n) => new Ledger().Add(n); }
                """, host);
            var plan = MixinWeaver.Weave(app, both);
            Check(plan.Host.Sha256 == plan.OriginalSha256 && plan.Dependencies.Single().Woven &&
                plan.Members.All(m => m.TargetAssembly == "LedgerHost"), "wrong target assembly");
            using var runtime = new MixinRuntime(plan);
            Check(Equals(Fixture.Call(runtime, "Run", 2), 28), "dependency merge failed");
            Check(before.SequenceEqual(File.ReadAllBytes(host)), "input changed");
        });
        test("Ordinary external static callbacks compose by priority with merged instance methods", () =>
        {
            var mod = Mod(f, host, "Outside", """
                [Inject("Add", At.Return, CaptureInstance=true)]
                public static void Double(Ledger self, CallbackInfo<int> ci) => ci.ReturnValue += self.Read();
                """, 50);
            using var runtime = MixinRuntime.Load(host, mod, first, second);
            var a = Activator.CreateInstance(runtime.Host.GetType("Ledger")!)!;
            Check(Call(a, "Add", 2) == 44, "merged and external order");
        });
        test("Closed generic field, lazy initialization, public helper and mutually recursive calls", () =>
        {
            var mod = f.Component("lazy", "Lazy", """
                using Astra.Mixin;
                using System.Collections.Generic;
                [Mixin(typeof(Ledger))] public class Patch {
                    [Unique] private List<int> entries;
                    [Unique] private int A(int n) => n > 0 ? B(n - 1) : entries.Count;
                    [Unique] private int B(int n) => n > 0 ? A(n - 1) : 0;
                    [ModifyReturnValue("Add")] private int Collect(int value) {
                        (entries ??= new()).Add(value);
                        return Extra.Combine(entries[0], A(4));
                    }
                }
                public static class Extra { public static int Combine(int a, int b) => a + b; }
                """, host);
            using var runtime = MixinRuntime.Load(host, mod);
            var a = Activator.CreateInstance(runtime.Host.GetType("Ledger")!)!;
            Check(Call(a, "Add", 2) == 13 && Call(a, "Add", 2) == 14, "collection state");
        });
    }

    private static void RegisterValidation(Fixture f, string host, string first, Action<string, Action> test)
    {
        const string hook = "[Inject(\"Add\", At.Return)] private void Read(CallbackInfo<int> ci) { }";
        int index = 0;
        void Invalid(string name, string code, string source, string? change = null)
        {
            string id = $"Invalid{index++}";
            test(name, () =>
            {
                var mod = Mod(f, host, id, source);
                var original = change == null ? host : f.Component(id + "v2", "LedgerHost", change);
                Reject(code, () => MixinWeaver.Weave(original, mod));
            });
        }
        Invalid("Missing field", "AM171", "[Shadow] int absent;" + hook);
        Invalid("Wrong field type", "AM171", "[Shadow] long _balance;" + hook);
        Invalid("Shadow cannot select static field as instance", "AM171", "[Shadow] int _total;" + hook);
        Invalid("Blank shadow alias", "AM171", "[Shadow(\" \")] int x;" + hook);
        Invalid("Missing private overload", "AM171", "[Shadow] protected abstract int Scale(long n);" + hook);
        Invalid("Wrong private return type", "AM171", "[Shadow] protected abstract long Scale(int n);" + hook);
        Invalid("Default Shadow excludes inherited members", "AM171", "[Shadow] protected abstract int GetHashCode();" + hook);
        Invalid("Reject executable method shadow", "AM170", "[Shadow] int Scale(int n) => n;" + hook);
        Invalid("Reject write to readonly shadow", "AM172", "[Shadow] int _rate;" + hook.Replace("{ }", "{ _rate++; }"));
        Invalid("Reject address of readonly shadow", "AM172", "[Shadow] int _rate;" +
            hook.Replace("{ }", "{ System.Threading.Interlocked.Increment(ref _rate); }"));
        Invalid("Reject shadow and unique on same declaration", "AM170", "[Shadow, Unique] int _balance;" + hook);
        Invalid("Reject member roles on a callback", "AM170", "[Unique]" + hook);
        Invalid("Reject shadow initialization", "AM191", "[Shadow] int _balance = 7;" + hook);
        Invalid("Reject explicit static constructor", "AM170", "[Unique] static int n; static Patch() { n = 7; }" + hook);
        Invalid("Reject constructor actions", "AM170", "[Unique] int n; public Patch() { n++; }" + hook);
        Invalid("Reject unmarked helper", "AM170", "[Unique] int n; int Help() => n;" + hook);
        Invalid("Reject by-reference generic helper", "AM342", "[Unique] T Help<T>(ref T n) => n;" + hook);
        Invalid("Reject const Unique", "AM170", "[Unique] const int value = 1;" + hook);
        Invalid("Reject unmanaged-only method shadow", "AM171",
            "[Shadow] static int Double(int n) => throw new NotSupportedException();" + hook,
            Host.Replace("public static int Double", "[System.Runtime.InteropServices.UnmanagedCallersOnly] public static int Double")
                .Replace("=> Double(n);", "=> n;"));
        Invalid("Reject separate instance input on an internal site", "AM175", "[Unique] int x;" +
            "[Inject(\"Add\", At.Field, Owner=typeof(Ledger), Member=\"_balance\")] public void Observe() {}");
        Invalid("Reject delegate captures", "AM170", "[Unique] int n;" +
            hook.Replace("{ }", "{ int y = n; Func<int> read = () => y; n = read(); }"));
        Invalid("Reject template tokens", "AM173", "[Unique] int n;" +
            hook.Replace("{ }", "{ ci.ReturnValue = typeof(Patch).Name.Length; }"));
        Invalid("Reject template-typed storage", "AM173", "[Unique] Patch owner;" + hook);
        Invalid("Reject instance on static target", "AM175", "[Unique] int n;" + hook.Replace("Add", "Quote"));
        Invalid("Reject duplicate receiver", "AM175", "[Unique] int n;" +
            hook.Replace("At.Return", "At.Return, CaptureInstance=true"));
        Invalid("Reject instance field on sequential host", "AM170", "[Unique] int n;" + hook,
            "[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]" + Host);
        Invalid("Old private method removed on upgrade", "AM171", First, Host.Replace("int Scale(int", "int Renamed(int"));
        test("Mixed audit collects independent failures and a good plugin remains usable", () =>
        {
            var x = Mod(f, host, "One", "[Shadow] int nope;" + hook);
            var y = Mod(f, host, "Two", "[Unique] const int x = 8;" + hook);
            var audit = MixinWeaver.Audit(new(host, [x, first, y], []));
            Check(audit.Status == AuditStatus.Blocked && audit.Findings.Select(i => i.Code).ToHashSet()
                .SetEquals(["AM170", "AM171"]) && audit.Members.All(m => m.Id == "Bonus"), "partial audit");
            Reject("AM171", () => MixinWeaver.Weave(host, first, x));
            using var runtime = MixinRuntime.Load(host, first);
            Check(Call(Activator.CreateInstance(runtime.Host.GetType("Ledger")!)!, "Add", 2) == 16, "retry");
        });
        test("Reserved name collision never reuses existing host storage", () =>
        {
            var name = MixinWeaver.Weave(host, first).Members.Single(m => m.Kind == MemberKind.UniqueField).Name;
            using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(host);
            assembly.MainModule.GetType("Ledger").Fields.Single(f => f.Name == "visits").Name = name;
            using var stream = new MemoryStream();
            assembly.Write(stream);
            var changed = f.TemporaryFile("collision.dll", stream.ToArray());
            Reject("AM174", () => MixinWeaver.Weave(changed, first));
        });
        test("Prevent an external callback from calling the original static template", () =>
        {
            var mod = f.Component("cross", "Cross", """
                using Astra.Mixin;
                [Mixin(typeof(Ledger))] public static class A {
                    [Unique] public static int n;
                    [ModifyReturnValue("Add")] public static int One(int v) => v + ++n;
                }
                [Mixin(typeof(Ledger))] public static class B {
                    [ModifyReturnValue("Add")] public static int Two(int v) => A.One(v);
                }
                """, host);
            Reject("AM173", () => MixinWeaver.Weave(host, mod));
        });
        const string declared = "[Unique] int count;";
        const string valid = "[Inject(\"Instance\", At.Return)] private void Read(CallbackInfo<int> ci) => ci.ReturnValue += ++count;";
        test("Analyzer recognizes implicit instance", () => f.Analyzer(null, declared + valid, true));
        test("Analyzer accepts instance result transform", () => f.Analyzer(null, declared +
            "[ModifyReturnValue(\"Instance\")] private int Update(int n) => n + ++count;", true));
        test("Analyzer checks instance result transform", () => f.Analyzer("ASA004", declared +
            "[ModifyReturnValue(\"Instance\")] private int Update(long n) => ++count;", true));
        test("Analyzer rejects mixed roles", () => f.Analyzer("ASA009", "[Shadow, Unique] int count;" + valid, true));
        test("Analyzer rejects shadow initialization", () => f.Analyzer("ASA009", "[Shadow] int count=1;" + valid, true));
        test("Analyzer catches extra receiver", () => f.Analyzer("ASA010", declared +
            valid.Replace("At.Return", "At.Return, CaptureInstance=true"), true));
        test("Analyzer catches instance on static", () => f.Analyzer("ASA010", declared +
            valid.Replace("Instance", "Compute"), true));
    }
}
