using System.Reflection;
using System.Text.Json.Nodes;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class InterfaceChecks
{
    private const string Host = """
        public class Wallet
        {
            private int _balance = 10;
            public int Balance => _balance;
            public int Add(int n) => -n;
            public int Quote(int n) => _balance + n;
        }
        """;
    private const string Api = """
        public interface IRead { int Visits { get; } int Add(int n); }
        public interface IAccount : IRead { int Balance { get; set; } int Add(string label); }
        public interface IAlternate { int Add(int n); }
        public interface ITag { }
        """;
    private const string Provider = """
        using Astra.Mixin;
        [Mixin(typeof(Wallet), Id="provider"), MixinInterface]
        public sealed class Provider : IAccount, IAlternate, ITag
        {
            [Shadow("_balance")] private int balance;
            [Unique] private int visits;
            public int Visits => visits;
            public int Balance { get => balance; set => balance = value; }
            public int Add(int n) { visits++; return balance += n; }
            public int Add(string label) => Add(label.Length);
            int IAlternate.Add(int n) => balance - n;
        }
        """;
    private const string Consumer = """
        using Astra.Mixin;
        [Mixin(typeof(Wallet), Id="consumer")]
        public static class Consumer
        {
            [Inject("Quote", At.Return, CaptureInstance=true)]
            public static void Apply(Wallet wallet, CallbackInfo<int> info)
            {
                if (wallet is IAccount account && wallet is IAlternate alt && wallet is ITag)
                {
                    account.Balance += 3;
                    int a = account.Add("hi");
                    int b = account.Add(4);
                    info.ReturnValue = a + b + alt.Add(1) + account.Visits;
                }
            }
        }
        """;

    private sealed class World(Fixture f, string folder)
    {
        public string HostPath { get; } = f.Component(folder, "WalletHost", Host);
        public string Contract { get; } = f.Component(folder, "WalletApi", Api);
        public string Plugin(string name, string code) =>
            f.Component(folder, name, code, HostPath, Contract);
        public string ProviderPath => Plugin("Provider", Provider);
        public string ConsumerPath => Plugin("Consumer", Consumer);
        public WeaveResult Both() => MixinWeaver.Weave(HostPath, ProviderPath, ConsumerPath);
    }

    public static WeaveResult ForVerification(Fixture f) => new World(f, "contracts-il").Both();

    private static object Instance(MixinRuntime runtime, string name = "Wallet") =>
        Activator.CreateInstance(runtime.Host.GetType(name, true)!)!;
    private static int Call(object wallet, string method, int value) =>
        (int)wallet.GetType().GetMethod(method)!.Invoke(wallet, [value])!;
    private static int Balance(object wallet) => (int)wallet.GetType().GetProperty("Balance")!.GetValue(wallet)!;
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MixinException e) when (e.Code == code) { return; }
        throw new Exception($"Expected {code}");
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var w = new World(f, "contracts");
        var provider = w.ProviderPath;
        var consumer = w.ConsumerPath;
        test("An interface-only plugin modifies a host without a hook or method target", () =>
        {
            var result = MixinWeaver.Weave(w.HostPath, provider);
            var plan = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Check(result.Host.Sha256 != result.OriginalSha256 && plan.Hooks.Length == 0 &&
                plan.Targets.Length == 0 && plan.Interfaces.Length == 4 && plan.Interfaces.Sum(c => c.Slots.Length) == 6,
                "missing independent contract");
            using var runtime = new MixinRuntime(result);
            var wallet = Instance(runtime);
            var type = wallet.GetType();
            var reader = type.GetInterface("IRead")!;
            var account = type.GetInterface("IAccount")!;
            Check(reader.IsInstanceOfType(wallet) && type.GetInterfaces().Length == 4, "interface identity");
            Check(type.GetInterfaceMap(reader).TargetMethods.All(m => m.IsPrivate && m.IsFinal && m.IsVirtual),
                "dispatch must be private and final");
            account.GetProperty("Balance")!.SetValue(wallet, 20);
            Check(Balance(wallet) == 20 && Call(wallet, "Add", 4) == -4, "original API changed");
            Check(Equals(reader.GetMethod("Add")!.Invoke(wallet, [4]), 24) && Balance(wallet) == 24, "dispatch");
            Check(type.GetMethods().All(m => !m.Name.Contains("Astra_")), "new public members exposed");
        });
        test("Unrelated mod consumes inherited methods, overloads, marker and explicit interface properties", () =>
        {
            var result = MixinWeaver.Weave(w.HostPath, provider, consumer);
            Check(result.Dependencies.Single().Image.Name == "WalletApi", "missing contract dependency");
            using var runtime = new MixinRuntime(result);
            var a = Instance(runtime);
            var b = Instance(runtime);
            Check(Call(a, "Quote", 2) == 54 && Balance(a) == 19, "first quote");
            Check(Call(a, "Quote", 2) == 83 && Balance(a) == 28, "second quote");
            Check(Call(b, "Quote", 2) == 54 && Balance(b) == 19, "state crossed between instances");
            using var clean = MixinRuntime.Load(w.HostPath, consumer);
            Check(Call(Instance(clean), "Quote", 2) == 12 && !Instance(clean).GetType().GetInterfaces().Any(),
                "optional contract should be absent");
        });
        test("Interface plan round-trips with stable order and independent comparison", () =>
        {
            var first = MixinWeaver.Weave(w.HostPath, provider, consumer).Snapshot();
            var second = MixinWeaver.Weave(w.HostPath, consumer, provider).Snapshot();
            var saved = PlanSnapshot.Parse(first.ToJson());
            Check(first.ToJson() == second.ToJson() && second.CompareTo(saved).Status == AuditStatus.Ready, "unstable bindings");
            var review = MixinWeaver.Audit(new(w.HostPath, [consumer], []), saved);
            Check(review.Status == AuditStatus.Review && review.Findings.Count(i => i.Code == "AM185") == 4,
                "missing contract removal");
        });
        test("Interface-only edits include writable host dependencies and preserve the entry DLL", () =>
        {
            var app = f.Component("contracts", "WalletApp", """
                public static class Model { public static Wallet Create() => new Wallet(); }
                """, w.HostPath);
            var result = MixinWeaver.Weave(app, provider);
            var lib = result.Dependencies.Single(d => d.Image.Name == "WalletHost");
            Check(result.OriginalSha256 == result.Host.Sha256 && lib.IsHostLibrary && lib.Woven, "incorrect image");
            using var runtime = new MixinRuntime(result);
            Check(Fixture.Call(runtime, "Create")!.GetType().GetInterface("IAccount") != null, "dependency interface lost");
        });
        test("A shared implicit implementation can serve two contracts", () =>
        {
            var mod = w.Plugin("Shared", """
                using Astra.Mixin;
                [Mixin(typeof(Wallet)), MixinInterface]
                public sealed class Patch : IRead, IAlternate
                {
                    public int Visits => 5;
                    public int Add(int n) => n + 1;
                }
                """);
            var result = MixinWeaver.Weave(w.HostPath, mod);
            Check(PlanSnapshot.Parse(result.Snapshot().ToJson()).Interfaces.Length == 2, "shared dispatch plan");
            using var runtime = new MixinRuntime(result);
            var wallet = Instance(runtime);
            var type = wallet.GetType();
            var methods = new[] { "IRead", "IAlternate" }.Select(n =>
                type.GetInterfaceMap(type.GetInterface(n)!).TargetMethods.Single(m => m.Name.EndsWith("_Add"))).ToArray();
            Check(methods[0] == methods[1] && Equals(methods[0].Invoke(wallet, [4]), 5), "lost multi-slot implementation");
        });
        test("Interface and instance handler can share state in a single template", () =>
        {
            var mod = w.Plugin("Combined", """
                using Astra.Mixin;
                public interface IMonitor { int Get(); }
                [Mixin(typeof(Wallet)), MixinInterface]
                public sealed class Patch : IMonitor
                {
                    [Unique] private int calls;
                    public int Get() => calls;
                    [Inject("Quote", At.Head)] private void Visit(CallbackInfo<int> ci) => calls++;
                }
                """);
            using var runtime = MixinRuntime.Load(w.HostPath, mod);
            var wallet = Instance(runtime);
            Call(wallet, "Quote", 3);
            var contract = wallet.GetType().GetInterface("IMonitor")!;
            Check(Equals(contract.GetMethod("Get")!.Invoke(wallet, null), 1), "contract defined in mod");
        });
        test("Empty marker interface can be an entire contribution", () =>
        {
            var mod = w.Plugin("Marker", """
                using Astra.Mixin;
                [Mixin(typeof(Wallet)), MixinInterface] public sealed class Tag : ITag { }
                """);
            var result = MixinWeaver.Weave(w.HostPath, mod);
            var plan = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Check(plan.Members.Length == 0 && plan.Interfaces.Single().Slots.Length == 0, "marker snapshot");
            using var runtime = new MixinRuntime(result);
            Check(Instance(runtime).GetType().GetInterface("ITag") != null, "marker interface missing");
        });
        test("Duplicate interface ownership is rejected before any edits", () =>
        {
            var other = w.Plugin("Other", """
                using Astra.Mixin;
                [Mixin(typeof(Wallet), Id="other", Priority=999), MixinInterface] public class Other : ITag { }
                """);
            Reject("AM182", () => MixinWeaver.Weave(w.HostPath, provider, other));
            var audit = MixinWeaver.Audit(new(w.HostPath, [other, provider], []));
            Check(audit.Status == AuditStatus.Blocked && audit.Findings.Any(i => i.Code == "AM182" &&
                i.Message.Contains("provider") && i.Message.Contains("other")), "conflict did not identify participants");
        });
        test("Host or base class already implementing a contract blocks injection", () =>
        {
            foreach (var declaration in new[] { "public class Wallet : ITag {}",
                         "public class Base : ITag {} public class Wallet : Base {}" })
            {
                var revised = f.Component("host-implements", "WalletHost", declaration, w.Contract);
                var tag = w.Plugin("Existing", """
                    using Astra.Mixin;
                    [Mixin(typeof(Wallet)), MixinInterface] public sealed class Mark : ITag { }
                    """);
                var request = new WeaveRequest(revised, [tag], [Path.GetDirectoryName(w.Contract)!]);
                Reject("AM182", () => MixinWeaver.Weave(request));
                var issue = MixinWeaver.Audit(request).Findings.Single(i => i.Code == "AM182");
                string owner = declaration.Contains("class Base") ? "Base" : "Wallet";
                Check(issue.Participants.Length == 2 && issue.Participants.Single(p => p.Role == "Host") is
                    { Id: null, Assembly: "WalletHost" } host && host.Member == owner &&
                    issue.Resolution!.Contains("existing host"), "original provider not identified");
            }
        });
        test("Derived and base host cannot claim the same interface in one batch", () =>
        {
            var host = f.Component("claim", "Hierarchy", "public class Parent {} public class Child : Parent {}");
            var mod = f.Component("claim", "Both", """
                using Astra.Mixin;
                public interface ITag {}
                [Mixin(typeof(Child)), MixinInterface] public class A : ITag {}
                [Mixin(typeof(Parent)), MixinInterface] public class B : ITag {}
                """, host);
            Reject("AM182", () => MixinWeaver.Weave(host, mod));
        });
        test("Forged, missing or duplicate interface mappings are invalid baselines", () =>
        {
            var json = MixinWeaver.Weave(w.HostPath, provider).Snapshot().ToJson();
            void Invalid(Action<JsonObject> change)
            {
                var obj = JsonNode.Parse(json)!.AsObject();
                change(obj);
                Reject("AM160", () => PlanSnapshot.Parse(obj.ToJsonString()));
            }
            Invalid(o => o["Interfaces"]![0]!["Slots"]![0]!["Implementation"] = "wrong");
            Invalid(o => o["Interfaces"]![0]!["Slots"]![0] = null);
            Invalid(o => o["Interfaces"]!.AsArray().Add(o["Interfaces"]![0]!.DeepClone()));
            Invalid(o => o["Interfaces"] = new JsonArray());
            Invalid(o => o["Interfaces"]![0]!["ContractAssembly"] = "");
        });
        test("An updated API with a new required method is diagnosed before load", () =>
        {
            var old = f.Component("original-api", "RevisedApi", "public interface IRate { int Get(); }");
            var mod = f.Component("current-api", "Rates", """
                using Astra.Mixin;
                [Mixin(typeof(Wallet)), MixinInterface]
                public sealed class Rate : IRate { public int Get() => 1; }
                """, w.HostPath, old);
            f.Component("current-api", "RevisedApi", "public interface IRate { int Get(); void Reset(); }");
            Reject("AM181", () => MixinWeaver.Weave(w.HostPath, mod));
        });
        test("Equal interface names from different assemblies dispatch independently", () =>
        {
            string Rule(string name, int value) => w.Plugin(name, $$"""
                using Astra.Mixin;
                public interface ILabel { int Read(); }
                [Mixin(typeof(Wallet)), MixinInterface]
                public class Label : ILabel { public int Read() => {{value}}; }
                """);
            var plan = MixinWeaver.Weave(w.HostPath, Rule("FirstLabel", 11), Rule("OtherLabel", 22));
            Check(PlanSnapshot.Parse(plan.Snapshot().ToJson()).Interfaces.Length == 2, "assembly scope lost");
            using var runtime = new MixinRuntime(plan);
            var instance = Instance(runtime);
            var values = instance.GetType().GetInterfaces().ToDictionary(i => i.Assembly.GetName().Name!,
                i => (int)i.GetMethod("Read")!.Invoke(instance, null)!);
            Check(values["FirstLabel"] == 11 && values["OtherLabel"] == 22, "ambiguous dispatch");
        });
        test("Concurrent planners keep interface names, slots and emitted bytes identical", () =>
        {
            var plans = new string[8];
            Parallel.For(0, plans.Length, i =>
            {
                string[] paths = i % 2 == 0 ? [consumer, provider] : [provider, consumer];
                plans[i] = MixinWeaver.Weave(w.HostPath, paths).Snapshot().ToJson();
            });
            Check(plans.Distinct().Count() == 1, "concurrent interface plan drift");
        });
        int index = 0;
        void InvalidContract(string name, string code, string api, string implements, string methods)
        {
            var id = "InvalidContract" + index++;
            test(name, () =>
            {
                var mod = w.Plugin(id, $$"""
                    using Astra.Mixin;
                    {{api}}
                    [Mixin(typeof(Wallet)), MixinInterface]
                    public class Patch {{implements}} { {{methods}} }
                    """);
                Reject(code, () => MixinWeaver.Weave(w.HostPath, mod));
            });
        }
        InvalidContract("Empty interface list", "AM180", "", "", "");
        InvalidContract("Contract with default implementation", "AM180", "public interface I { int Read() => 1; }", ": I", "");
        InvalidContract("Generic method on closed interface", "AM180", "public interface I<T> { U Get<U>(); }", ": I<int>", "public U Get<U>() => default;");
        InvalidContract("Non-public contract", "AM180", "internal interface I {}", ": I", "");
        InvalidContract("Ref argument on interface", "AM180", "public interface I { void Set(ref int n); }", ": I", "public void Set(ref int n) {}");
        InvalidContract("Virtual implementation", "AM181", "public interface I { int Read(); }", ": I", "public virtual int Read() => 1;");
        test("Compiler-generated auto-property storage implements a read-only contract", () =>
        {
            var mod = w.Plugin("Auto", """
                using Astra.Mixin;
                public interface I { int Value { get; } }
                [Mixin(typeof(Wallet)), MixinInterface] public class Patch : I { public int Value { get; } = 9; }
                """);
            using var runtime = MixinRuntime.Load(w.HostPath, mod);
            var wallet = Instance(runtime);
            Check(Equals(wallet.GetType().GetInterface("I")!.GetProperty("Value")!.GetValue(wallet), 9), "missing initial value");
        });
        InvalidContract("Property with unrelated accessor", "AM181", "public interface I { int Value { get; } }", ": I", "public int Value { get => 0; set {} }");
        InvalidContract("Interface role plus patch", "AM181", "public interface I { int Adjust(int n); }", ": I",
            """[ModifyReturnValue("Quote")] public int Adjust(int n) => n;""");
        const string source = """
            using Astra.Mixin;
            public interface I { int Value { get; } int Count(int n); }
            [Mixin(typeof(Model)), MixinInterface] public class A : I {
                public int Value => 1;
                public int Count(int n) => n;
                [Inject("Instance", At.Return)] private void Show(CallbackInfo<int> ci) => ci.ReturnValue += Value;
            }
            """;
        test("Analyzer recognizes interface-only instance mode", () => f.AnalyzeSource(null, source));
        test("Analyzer rejects absent interface list", () => f.AnalyzeSource("ASA011", source.Replace(" : I", "")));
        test("Analyzer rejects hidden interface", () => f.AnalyzeSource("ASA011", source.Replace("public interface", "internal interface")));
        test("Analyzer rejects default interface bodies", () =>
            f.AnalyzeSource("ASA011", source.Replace("int Count(int n);", "int Count(int n) => 0;")));
    }
}
