using System.Text.Json.Nodes;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class MultiTargetChecks
{
    private const string Host = """
        public interface IShop { int Rate { get; } }
        public class Shop { public int Bonus => 7; }
        public class A : Shop, IShop
        {
            private int n = 2;
            public int Rate => n;
            public int Price() => 10;
            public int Extra() => 20;
            public void Ping() {}
        }
        public class B : Shop, IShop
        {
            private int n = 5;
            public int Rate => n;
            public int Price() => 30;
            public void Ping() {}
        }
        """;

    private const string Multi = """
        using Astra.Mixin;
        [Mixin(typeof(B), typeof(A), Id="stores")]
        public static class Patch
        {
            [Group("price", Max=1)]
            [Inject("Price", At.Return, CaptureInstance=true, Cancellable=true, CancelOnSet=true, Id="offer")]
            public static void Discount(IShop shop, CallbackRef<int> result)
            {
                if (result.Id=="offer" && result.Point==At.Return && shop.Rate==2) result.ReturnValue -= 2;
            }
            [ModifyReturnValue("Price", Order=10)]
            public static int Extra(int result) => result+1;
        }
        """;

    private const string Merged = """
        using Astra.Mixin;
        public interface ICount { int Count(); }
        [Mixin(typeof(A),typeof(B)), MixinInterface]
        public sealed class Counter : ICount
        {
            [Shadow("n")] private int rate;
            [Unique] private int visits = 1;
            [ModifyReturnValue("Price")] private int Edit(int value) => value + rate + visits++;
            public int Count() => visits;
        }
        """;

    private static WeaveResult Build(Fixture f, string folder, string source)
    {
        var host = f.Component(folder, "Shops", Host);
        var mod = f.Component(folder, "Offer", source, host);
        return MixinWeaver.Weave(host, mod);
    }

    public static WeaveResult ForVerification(Fixture f) => Build(f, "verify-multi", Multi);

    private static void Equal(object? expected, object? actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}.");
    }

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MixinException e) when (e.Code == code) { return; }
        throw new Exception("Expected " + code);
    }

    private static object? Call(MixinRuntime runtime, string type, string method = "Price")
    {
        var owner = runtime.Host.GetType(type, true)!;
        return owner.GetMethod(method)!.Invoke(Activator.CreateInstance(owner), null);
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var host = f.Component("stores", "Shops", Host);
        int number = 0;
        string Plugin(string source) => f.Component("stores" + ++number, "Offer", source, host);
        WeaveResult Apply(string source) => MixinWeaver.Weave(host, Plugin(source));
        static PlanSnapshot Plan(WeaveResult image) => PlanSnapshot.Parse(image.Snapshot().ToJson());
        static string Wrap(string body) => $$"""
            using Astra.Mixin;
            [Mixin(typeof(A),typeof(B),Id="common")]
            public static class Patch { {{body}} }
            """;
        var image = new Lazy<WeaveResult>(() => Apply(Multi));
        test("Multi-target entries and group bounds are distinct and sorted", () =>
        {
            var plan = Plan(image.Value);
            Equal("A,B", string.Join(",", plan.MixinTargets.Select(t => t.TargetType)));
            Equal("A,B", string.Join(",", plan.Groups.Select(t => t.TargetType)));
            Equal(2, plan.Groups.Count(g => g is { TargetAssembly: "Shops", Total: 1, Matched: 1 }));
            Equal(4, plan.Selections.Length);
            Equal(2, plan.Hooks.Count(h => h is { CallbackId: "offer", CancelOnSet: true }));
            Equal(AuditStatus.Ready, plan.CompareTo(Plan(Apply(Multi))).Status);
        });
        test("Shared interface and stack callback stop only the matching invocation", () =>
        {
            using var r = new MixinRuntime(image.Value);
            Equal(8, Call(r, "A"));
            Equal(31, Call(r, "B"));
            Equal(8, Call(r, "A"));
        });
        test("Shared base receiver and default return chaining", () =>
        {
            var patch = Multi.Replace("IShop shop", "Shop shop").Replace("shop.Rate==2", "shop.Bonus==7")
                .Replace("CancelOnSet=true", "CancelOnSet=false");
            f.AnalyzeSource(null, patch, host);
            using var r = new MixinRuntime(Apply(patch));
            Equal(9, Call(r, "A"));
            Equal(29, Call(r, "B"));
        });
        test("Shared object receiver for multi-target observers", () =>
        {
            using var r = new MixinRuntime(Apply(Multi.Replace("IShop shop", "object shop").Replace("shop.Rate==2", "shop is B")));
            Equal(11, Call(r, "A"));
            Equal(28, Call(r, "B"));
        });
        test("Multi-target analyzer accepts interface capture", () => f.AnalyzeSource(null, Multi, host));
        test("Wrong receiver on the second class is rejected at weave time", () =>
            Reject("AM126", () => Apply(Multi.Replace("IShop shop", "A shop"))));
        test("Wrong receiver on the second class is rejected at compile time", () =>
            f.AnalyzeSource("ASA004", Multi.Replace("IShop shop", "A shop"), host));
        test("Audit locates the failing class and keeps the valid site", () =>
        {
            var report = MixinWeaver.Audit(new(host, [Plugin(Multi.Replace("IShop shop", "A shop"))], []));
            Equal(AuditStatus.Blocked, report.Status);
            Equal("B", report.Findings.Single(s => s.Code == "AM126").Target);
            Equal(true, report.Sites.SelectMany(s => s.Chain).Any(c => c is { CallbackId: "offer", CancelOnSet: true }));
        });
        test("Group minimum cannot be borrowed from a sibling class", () =>
        {
            var partial = Multi.Replace("\"Price\"", "\"Extra\"").Replace("At.Return,", "At.Return, Require=0,")
                .Replace("Order=10", "Order=10,Require=0");
            Reject("AM196", () => Apply(partial));
            var plan = Plan(Apply(partial.Replace("Max=1", "Min=0,Max=1")));
            Equal(0, plan.Groups.Single(g => g.TargetType == "B").Matched);
            Equal(2, plan.MixinTargets.Length);
        });
        test("Duplicate target checked by weaver", () => Reject("AM310", () => Apply(Multi.Replace("typeof(B)", "typeof(A)"))));
        test("Duplicate target checked by analyzer", () => f.AnalyzeSource("ASA030", Multi.Replace("typeof(B)", "typeof(A)"), host));
        test("Null additional target checked by weaver", () => Reject("AM310", () => Apply(Multi.Replace("typeof(A)", "(System.Type)null"))));
        test("Null additional target checked by analyzer", () => f.AnalyzeSource("ASA030", Multi.Replace("typeof(A)", "(System.Type)null"), host));
        test("A second mixin cannot reuse the shared ID", () => Reject("AM111", () => Apply(Multi + """
            [Mixin(typeof(A),Id="stores")]
            public static class Other { [ModifyReturnValue("Price")] public static int Change(int n) => n; }
            """)));
        test("Changing the set of target classes prompts a baseline review", () =>
        {
            var reduced = Plan(Apply(Multi.Replace("typeof(B), ", "").Replace("IShop shop", "A shop")));
            var review = reduced.CompareTo(Plan(image.Value));
            Equal(AuditStatus.Review, review.Status);
            Equal("stores", review.Findings.Single(s => s.Code == "AM312").Id);
        });
        test("Merged shadows, interface slots and initializers bind independently", () =>
        {
            var woven = Apply(Merged);
            var plan = Plan(woven);
            Equal(2, plan.Interfaces.Length);
            Equal(2, plan.Constructors.Length);
            Equal(AuditStatus.Ready, plan.CompareTo(Plan(Apply(Merged))).Status);
            using var r = new MixinRuntime(woven);
            foreach (var (name, value) in new[] { ("A", 13), ("B", 36) })
            {
                var owner = r.Host.GetType(name, true)!;
                var shop = Activator.CreateInstance(owner);
                Equal(value, owner.GetMethod("Price")!.Invoke(shop, null));
                Equal(value + 1, owner.GetMethod("Price")!.Invoke(shop, null));
                Equal(3, owner.GetInterface("ICount")!.GetMethod("Count")!.Invoke(shop, null));
                Equal(value, Call(r, name));
            }
        });
        test("Overwrite-only mixin contributes one body per class", () =>
        {
            var result = Apply("""
                using Astra.Mixin;
                [Mixin(typeof(A),typeof(B))]
                public class Patch {
                    [Shadow("n")] private int rate;
                    [Overwrite] public int Price() => rate * 2;
                }
                """);
            Equal(2, Plan(result).Members.Count(m => m.Kind == MemberKind.Overwrite));
            using var r = new MixinRuntime(result);
            Equal(4, Call(r, "A"));
            Equal(10, Call(r, "B"));
        });
        foreach (var kind in new[] { "CallbackInfo", "CallbackRef" })
        {
            foreach (var point in new[] { "Return", "Tail" })
                test($"{kind} {point} reports its ID and cancels only on assignment", () =>
                {
                    var program = Multi.Replace("At.Return", "At." + point).Replace("CallbackRef", kind);
                    using var r = new MixinRuntime(Apply(program));
                    Equal(8, Call(r, "A"));
                    Equal(31, Call(r, "B"));
                });
            test($"{kind} default ID follows each optional method and not the mixin ID", () =>
            {
                var woven = Apply(Wrap($$"""
                    [Inject("Price",At.Return,Require=0),AlsoTarget("Extra")]
                    public static void Exit({{kind}}<int> c) => c.ReturnValue += c.Id=="Extra" ? 5 : c.Id=="Price" ? 3 : 0;
                    """));
                Equal("Extra,Price,Price", string.Join(",", Plan(woven).Hooks.Select(h => h.CallbackId).Order()));
                using var r = new MixinRuntime(woven);
                Equal(13, Call(r, "A"));
                Equal(25, Call(r, "A", "Extra"));
                Equal(33, Call(r, "B"));
            });
            test($"{kind} void callback metadata at both ends", () =>
            {
                using var r = new MixinRuntime(Apply(Wrap($$"""
                    [Inject("Ping",At.Head,Id="enter")]
                    public static void Enter({{kind}} c) { if(c.Point != At.Head || c.Id!="enter") throw new System.Exception(); }
                    [Inject("Ping",At.Tail)]
                    public static void Exit({{kind}} c) { if(c.Point != At.Tail || c.Id!="Ping") throw new System.Exception(); }
                    """)));
                Equal(null, Call(r, "B", "Ping"));
            });
            test($"{kind} head assignment still cancels the method", () =>
            {
                using var r = new MixinRuntime(Apply(Wrap($$"""
                    [Inject("Price",At.Head,Cancellable=true)]
                    public static void Skip({{kind}}<int> c) { if (c.Id=="Price" && c.Point==At.Head) c.ReturnValue=44; }
                    """)));
                Equal(44, Call(r, "A"));
            });
        }
        foreach (var (title, options, callback) in new[]
        {
            ("blank ID", "At.Return, Id=\"  \"", "CallbackInfo<int>"),
            ("control ID", "At.Tail, Id=\"bad\\nid\"", "CallbackRef<int>"),
            ("head opt-in", "At.Head, Cancellable=true, CancelOnSet=true", "CallbackInfo<int>"),
            ("missing permission", "At.Return, CancelOnSet=true", "CallbackRef<int>"),
            ("void exit", "At.Return, Cancellable=true, CancelOnSet=true", "CallbackInfo"),
            ("instruction ID", "At.Constant, Constant=10, Id=\"cost\"", "")
        })
        {
            var method = callback == "CallbackInfo" ? "Ping" : "Price";
            var patch = Wrap($"[Inject(\"{method}\", {options})] public static void Apply({(callback == "" ? "" : callback + " c")}) {{}}");
            test("Invalid callback option " + title, () => Reject("AM311", () => Apply(patch)));
            test("Analyzer reports " + title, () => f.AnalyzeSource("ASA031", patch, host));
        }
        foreach (var (key, change) in new (string, Action<JsonObject>)[]
        {
            ("missing target", o => o["MixinTargets"]!.AsArray().RemoveAt(1)),
            ("mixed owner", o => o["MixinTargets"]![0]!["MixinType"]="other"),
            ("duplicate target", o => o["MixinTargets"]![0]!["TargetType"]="B"),
            ("unrelated group", o => o["Groups"]![0]!["TargetType"]="B"),
            ("missing callback label", o => o["Hooks"]![0]!["CallbackId"]=null),
            ("invalid cancellation", o => o["Hooks"]![0]!["Cancellable"]=false),
            ("direct handler callback", o => o["Hooks"]![1]!["CallbackId"]="forged")
        })
            test($"Snapshot rejects {key}", () =>
            {
                var json = JsonNode.Parse(image.Value.Snapshot().ToJson())!.AsObject();
                change(json);
                Reject("AM160", () => PlanSnapshot.Parse(json.ToJsonString()));
            });
        test("Callback options are part of the review", () =>
        {
            var changed = Plan(Apply(Multi.Replace("Id=\"offer\"", "Id=\"new\"").Replace("CancelOnSet=true", "CancelOnSet=false")));
            Equal(2, changed.CompareTo(Plan(image.Value)).Findings.Count(f => f.Code == "AM163"));
        });
        test("One profile switch enables all classes under the same mixin ID", () =>
        {
            string folder = Path.GetDirectoryName(Plugin(Multi))!;
            var profile = Path.Combine(folder, "stores.json");
            File.WriteAllText(profile, """{"schema":1,"plugins":["offer.json"]}""");
            File.WriteAllText(Path.Combine(folder, "offer.json"),
                """{"schema":1,"id":"shops","version":"1.0.0","assembly":"Offer.dll","mixins":[{"id":"stores"}]}""");
            var woven = MixinWeaver.Weave(new WeaveRequest(host, [], []) { ProfilePath = profile });
            Equal(2, Plan(woven).MixinTargets.Length);
            Equal(4, woven.Hooks.Count);
        });
        test("One assembly and a host dependency can share a mixin", () =>
        {
            var library = f.Component("multi-lib", "ShopLibrary", "public class B { public int Price() => 3; }");
            var entry = f.Component("multi-lib", "ShopEntry", """
                public class A { public int Price() => 4; public static int Sum() => new A().Price() + new B().Price(); }
                """, library);
            var mod = f.Component("multi-mod", "Offer", Wrap("""
                [Group("one",Max=1),ModifyReturnValue("Price")] public static int Twice(int n) => n*2;
                """), entry, library);
            var result = MixinWeaver.Weave(entry, mod);
            Equal(2, Plan(result).Groups.Select(g => g.TargetAssembly).Distinct().Count());
            Equal(true, result.Dependencies.Single(d => d.Image.Name == "ShopLibrary").Woven);
            using var r = new MixinRuntime(result);
            Equal(14, r.Host.GetType("A")!.GetMethod("Sum")!.Invoke(null, null));
        });
        Bridges(f, test);
    }

    private static void Bridges(Fixture f, Action<string, Action> test)
    {
        test("Bridge inference and a private constructor factory bind exact signatures", () => f.Generate("""
            public sealed class Shop {
                private int _cash;
                private bool isOpen;
                private static int Bonus = 4;
                private Shop(int amount, bool open) { _cash = amount; isOpen = open; }
                private Shop(string text) { _cash = -1; }
                private int price(int n) => n + _cash;
                private int price(string text) => 999;
                private static int Rate(int n) => Bonus * n;
            }
            public static partial class Deals {
                [Invoker(Constructors.Instance)] public static partial Shop Create(int amount, bool open);
                [Accessor] public static partial void SetCash(Shop shop, int amount);
                [Accessor] public static partial int GetCash(Shop shop);
                [Accessor] public static partial bool IsOpen(Shop shop);
                [Accessor(typeof(Shop))] public static partial int GetBonus();
                [Invoker] public static partial int CallPrice(Shop shop, int n);
                [Invoker(typeof(Shop))] public static partial int InvokeRate(int n);
            }
            public class Check {
                public static int Run() {
                    var shop = Deals.Create(8, true);
                    if (!Deals.IsOpen(shop) || Deals.GetCash(shop) != 8) return -1;
                    Deals.SetCash(shop, 10);
                    return Deals.GetCash(shop) + Deals.GetBonus() + Deals.CallPrice(shop, 2) + Deals.InvokeRate(2);
                }
            }
            """));
        test("Explicit names still choose one of two similar fields", () => f.Generate("""
            public sealed class Store { private int _cash = 34, cash = 20; }
            public static partial class Access {
                [Accessor("_cash")] public static partial int GetCash(Store store);
            }
            public class Check { public static int Run() => Access.GetCash(new Store()); }
            """));
        foreach (string member in new[]
        {
            "[Accessor] public static partial int GetCash(Store store);",
            "[Accessor] public static partial int ReadValue(Store store);",
            "[Invoker] public static partial int CallUpdate(Store store);",
            "[Invoker] public static partial int InvokeMissing(Store store);"
        })
            test("Inference requires one candidate for " + member, () => f.Generate($$"""
                public sealed class Store {
                    private int _cash, cash;
                    private int Update() => 1;
                    private int update() => 2;
                }
                public static partial class Access { {{member}} }
                """, "ASG008"));
        test("Constructor factory refuses an unknown overload", () => f.Generate("""
            public sealed class Store { private Store(int n) {} }
            public static partial class Access {
                [Invoker(Constructors.Instance)] public static partial Store Make(string n);
            }
            """, "ASG007"));
        test("Constructor factory cannot return a different owner", () => f.Generate("""
            public sealed class Store {}
            public static partial class Access {
                [Invoker(typeof(Store), Constructors.Instance)] public static partial object Make();
            }
            """, "ASG003"));
        test("Generated instance and static getters, setters and invokers", () => f.Generate("""
            public sealed class Store
            {
                private int _base = 1;
                private static int _extra = 2;
                private static int Multiply(int n) => n * _extra;
                private static int Get() => _extra;
            }
            public static partial class Private
            {
                [Accessor("_base")] public static partial void Set(Store s, int n);
                [Accessor("_base")] public static partial int Read(Store s);
                [Accessor(typeof(Store), "_extra")] public static partial int Extra();
                [Accessor(typeof(Store), "_extra")] public static partial void Extra(int n);
                [Invoker(typeof(Store), "Multiply")] public static partial int Double(int n);
                [Invoker(typeof(Store), "Get")] public static partial int Get();
            }
            public class Check
            {
                public static int Run()
                {
                    var s = new Store();
                    Private.Set(s, 8);
                    Private.Extra(5);
                    return Private.Read(s) + Private.Extra() + Private.Double(3) + Private.Get() + 1;
                }
            }
            """));
        foreach (var declaration in new[] { "readonly int", "volatile int", "long", "static int" })
            test($"Generator rejects incompatible setter of {declaration}", () => f.Generate($$"""
                public class Store { private {{declaration}} n; }
                public static partial class Access {
                    [Accessor("n")] public static partial void Put(Store s, int value);
                }
                """, "ASG006"));
        test("Generator rejects static owner class as CLR receiver", () => f.Generate("""
            public static class Store { private static int n; }
            public static partial class Access {
                [Accessor(typeof(Store), "n")] public static partial int Read();
            }
            """, "ASG003"));
    }
}
