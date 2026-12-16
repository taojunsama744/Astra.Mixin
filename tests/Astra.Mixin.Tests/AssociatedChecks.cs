using System.Reflection;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class AssociatedChecks
{
    private const string Game = """
        public sealed class Model {
            public int Points { get; } = 77;
            public int Fixed = 3;
            public Model() : this(0) { }
            public Model(int n) { }
            public static Model New() => new Model();
            public int Sell(int units) => units;
        }
        """;

    private const string State = """
        using System;
        using Astra.Mixin;
        public interface IScore { int Points { get; } event Action<int> Changed; }
        [Mixin(typeof(Model), Id="farm.members"), MixinInterface]
        public sealed class Rewards : IScore {
            public int Points { get; private set; } = checked(Seed() + 1);
            public event Action<int> Changed;
            [Unique] private static int Seeds { get; set; }
            [Unique] private static int Seed() { Seeds++; return 4; }
            [Unique] private int Bonus => Points + Seeds;
            [ModifyReturnValue("Sell")]
            private int Grant(int current) {
                Points += current;
                Changed?.Invoke(Points);
                return Bonus;
            }
        }
        """;

    private const string Soft = """
        using System;
        using Astra.Mixin;
        public interface IRead { int Points { get; set; } }
        public interface ILog : IRead { event Action<int> Changed; void Tick(); }
        [Mixin(typeof(Model), Id="farm.soft"), MixinInterface(typeof(ILog), Prefix="Farm_")]
        public class Ledger {
            private int Farm_Points { get; set; } = 5;
            private event Action<int> Farm_Changed;
            private void Farm_Tick() { Farm_Changed?.Invoke(++Farm_Points); }
        }
        """;

    private const string Helpers = """
        using System;
        using System.Collections.Generic;
        using Astra.Mixin;
        [Mixin(typeof(Model), Id="farm.generic")]
        public sealed class Rules {
            [Unique] private static T Keep<T>(T n) => n;
            [Unique] private T First<T>(T[] items) where T : struct => Keep(items[0]);
            [Unique] private T Best<T>(T a, T b) where T : IComparable<T> => a.CompareTo(b) > 0 ? a : b;
            [Unique] private static List<T> One<T>(T n) => new List<T> { n };
            [Unique] private static int Count<T>(int n) => n;
            [Unique] private static int Count<T, U>(int n) => Count<T>(n) + 1;
            [Unique] private int Floor { get; } = Keep(4);
            [ModifyReturnValue("Sell")]
            private int Scale(int n) => Best(Floor, First(new int[] {n})) + One(Keep("x"))[0].Length + Count<int, string>(0);
        }
        """;

    private const string Explicit = """
        using System;
        using Astra.Mixin;
        public interface IPrices { int Price { get; set; } event Action<int> Changed; }
        [Mixin(typeof(Model), Id="farm.explicit"), MixinInterface]
        public sealed class History : IPrices {
            [Unique] private int amount;
            [Unique] private Action<int> notify;
            [Unique] int IPrices.Price {
                get => amount;
                set { amount = value; notify?.Invoke(value); }
            }
            event Action<int> IPrices.Changed {
                add { notify += value; }
                remove { notify -= value; }
            }
        }
        """;

    private static string Mod(Fixture f, string host, string id, string body) =>
        f.Component("associations", id, body, host);

    public static IEnumerable<WeaveResult> ForVerification(Fixture f)
    {
        string host = f.Revision(Game);
        foreach (var (name, code) in new[] { ("State", State), ("Soft", Soft), ("Helpers", Helpers), ("Explicit", Explicit) })
            yield return MixinWeaver.Weave(host, Mod(f, host, name, code));
    }

    private static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception(why);
    }

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MixinException e) when (e.Code == code) { return; }
        throw new Exception($"Expected {code}");
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var host = f.Revision(Game);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        string Rule(string id, string body) => $$"""
            using System;
            using Astra.Mixin;
            [Mixin(typeof(Model), Id="{{id}}")] public sealed class Patch { {{body}} }
            """;
        foreach (var (id, code) in new[] { ("direct", State), ("soft", Soft), ("helpers", Helpers), ("explicit", Explicit) })
            test($"Analyzer accepts {id} member declarations", () => f.AnalyzeSource(null, code, host));
        test("Interface property, private setter, checked initializer, once-only chaining and events", () =>
        {
            var path = Mod(f, host, "State", State);
            var result = MixinWeaver.Weave(host, path);
            var plan = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Check(plan.Members.Count(m => m.Kind == MemberKind.UniqueProperty) == 3, "missing property rows");
            Check(plan.Members.Count(m => m.Kind == MemberKind.UniqueEvent) == 1, "missing event row");
            Check(plan.Members.Count(m => m.HasInitializer) == 1, "missing backing initializer");
            Check(MixinWeaver.Audit(new(host, [path], []), plan).Status == AuditStatus.Ready, "unstable baseline");
            Reject("AM160", () => PlanSnapshot.Parse((plan with { SchemaVersion = 18 }).ToJson()));
            foreach (var kind in new[] { MemberKind.UniqueProperty, MemberKind.UniqueEvent })
            {
                var wrong = plan.Members.Select(m => m.Kind == kind ? m with { IsStatic = !m.IsStatic } : m).ToArray();
                Reject("AM160", () => PlanSnapshot.Parse((plan with { Members = wrong }).ToJson()));
            }
            using var runtime = new MixinRuntime(result);
            var model = Call(runtime, "New")!;
            var type = model.GetType();
            var contract = type.GetInterface("IScore")!;
            var points = contract.GetProperty("Points")!;
            var changed = contract.GetEvent("Changed")!;
            Check(Equals(type.GetProperty("Points")!.GetValue(model), 77), "original property replaced");
            Check(Equals(points.GetValue(model), 5), "auto-property not initialized");
            var events = new List<int>();
            Action<int> record = events.Add;
            changed.AddEventHandler(model, record);
            var sell = type.GetMethod("Sell")!;
            Check(Equals(sell.Invoke(model, [2]), 8) && events.SequenceEqual([7]), "first event or constructor count");
            changed.RemoveEventHandler(model, record);
            Check(Equals(sell.Invoke(model, [3]), 11) && events.SequenceEqual([7]), "unsubscribe failed");
            var second = Call(runtime, "New")!;
            Check(Equals(points.GetValue(second), 5) && Equals(points.GetValue(model), 10), "storage leaked between instances");
            Check(Equals(sell.Invoke(second, [1]), 8), "static seed was not shared");
            using var another = MixinRuntime.Load(host, path);
            var fresh = Call(another, "New")!;
            Check(Equals(fresh.GetType().GetMethod("Sell")!.Invoke(fresh, [2]), 8), "state leaked across sessions");
            foreach (var m in plan.Members.Where(m => m.Kind == MemberKind.UniqueProperty))
                Check(type.GetProperty(m.Name, flags)?.GetMethod?.IsPrivate == true, "property metadata");
            var evt = type.GetEvent(plan.Members.Single(m => m.Kind == MemberKind.UniqueEvent).Name, flags)!;
            Check(evt.AddMethod!.IsPrivate && evt.RemoveMethod!.IsPrivate, "event metadata");
        });
        test("Explicit interface property and custom event dispatch through the same backing fields", () =>
        {
            var result = MixinWeaver.Weave(host, Mod(f, host, "Explicit", Explicit));
            var saved = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Check(saved.Members.Count(m => m.Kind == MemberKind.UniqueField) == 2, "unexpected hidden fields");
            using var runtime = new MixinRuntime(result);
            var model = Call(runtime, "New")!;
            var api = model.GetType().GetInterface("IPrices")!;
            var price = api.GetProperty("Price")!;
            var changed = api.GetEvent("Changed")!;
            var values = new List<int>();
            Action<int> listener = values.Add;
            changed.AddEventHandler(model, listener);
            price.SetValue(model, 17);
            changed.RemoveEventHandler(model, listener);
            price.SetValue(model, 28);
            Check(values.SequenceEqual([17]) && Equals(price.GetValue(model), 28), "explicit dispatch");
        });
        test("Prefixed C# property and event implement an inherited interface", () =>
        {
            var plan = MixinWeaver.Weave(host, Mod(f, host, "Soft", Soft));
            Check(PlanSnapshot.Parse(plan.Snapshot().ToJson()).Interfaces.Sum(c => c.Slots.Length) == 5, "slots");
            using var runtime = new MixinRuntime(plan);
            var model = Call(runtime, "New")!;
            var contract = model.GetType().GetInterface("ILog")!;
            var points = model.GetType().GetInterface("IRead")!.GetProperty("Points")!;
            var eventInfo = contract.GetEvent("Changed")!;
            int observed = 0;
            Action<int> callback = n => observed = n;
            eventInfo.AddEventHandler(model, callback);
            points.SetValue(model, 18);
            contract.GetMethod("Tick")!.Invoke(model, null);
            Check(observed == 19 && Equals(points.GetValue(model), 19), "soft member dispatch");
        });
        test("Generic helpers rebind type arguments, constraints, nested calls, arrays and constructed types", () =>
        {
            var plan = MixinWeaver.Weave(host, Mod(f, host, "Helpers", Helpers));
            var saved = PlanSnapshot.Parse(plan.Snapshot().ToJson());
            using var runtime = new MixinRuntime(plan);
            Check(Equals(Call(runtime, "Sell", 1), 6) && Equals(Call(runtime, "Sell", 7), 9), "generic dispatch");
            Check(saved.Members.Count(m => m.Source.Contains("::Count<")) == 2, "method arity lost");
            var best = saved.Members.Single(m => m.Source.Contains("::Best<T>("));
            var method = runtime.Host.GetType("Model")!.GetMethod(best.Name, flags)!;
            var t = method.GetGenericArguments().Single();
            Check(t.GetGenericParameterConstraints().Single() == typeof(IComparable<>).MakeGenericType(t), "lost constraint");
        });
        test("Unique property and event metadata are usable without a dummy hook", () =>
        {
            string source = Rule("only", """
                [Unique(Conflict=UniqueConflict.Rename)] private int Count { get; set; } = 4;
                [Unique(Conflict=UniqueConflict.Error)] private static event Action Pulse;
                [Unique] private static void Notify() => Pulse?.Invoke();
                """);
            var plan = MixinWeaver.Weave(host, Mod(f, host, "Only", source));
            Check(PlanSnapshot.Parse(plan.Snapshot().ToJson()).Hooks.Length == 0, "unexpected hook");
            using var runtime = new MixinRuntime(plan);
            var model = Call(runtime, "New")!;
            var count = model.GetType().GetProperty("Count", flags)!;
            Check(Equals(count.GetValue(model), 4), "initial value");
            count.SetValue(model, 12);
            Check(Equals(count.GetValue(model), 12), "round-trip property");
            Check(model.GetType().GetEvent("Pulse", flags)?.AddMethod?.IsStatic == true, "static event");
        });
        test("Name conflicts isolate both stores and remain deterministic in either input order", () =>
        {
            string Provider(string id, int n) => Mod(f, host, id, Rule(id,
                $"[Unique(Conflict=UniqueConflict.Rename)] public int Counter {{ get; set; }} = {n};"));
            string a = Provider("Alpha", 1), b = Provider("Beta", 2);
            var plan = MixinWeaver.Weave(host, a, b);
            Check(plan.Snapshot().ToJson() == MixinWeaver.Weave(host, b, a).Snapshot().ToJson(), "order drift");
            var props = plan.Members.Where(m => m.Kind == MemberKind.UniqueProperty).ToArray();
            Check(props.Length == 2 && props.All(m => m.Unique!.MixinConflict && m.Name != "Counter"), "missing claims");
            using var runtime = new MixinRuntime(plan);
            var model = Call(runtime, "New")!;
            foreach (var p in props)
                Check(Equals(model.GetType().GetProperty(p.Name, flags)!.GetValue(model), p.Id == "Alpha" ? 1 : 2), p.Name);
        });
        test("A strict property collision identifies both declarations and the original field", () =>
        {
            string Provider(string id) => Mod(f, host, id, Rule(id,
                "[Unique(Conflict=UniqueConflict.Error)] private int Fixed { get; set; }"));
            string a = Provider("One"), b = Provider("Two");
            var report = MixinWeaver.Audit(new(host, [a, b], []));
            var issue = report.Findings.Single(x => x.Code == "AM273");
            Check(report.Status == AuditStatus.Blocked && issue.Participants.Length == 3, issue.Message);
            Check(report.ToJson() == MixinWeaver.Audit(new(host, [b, a], [])).ToJson(), "participant order changed");
            Reject("AM273", () => MixinWeaver.Weave(host, a, b));
        });
        test("A host upgrade taking a property name calls for review without stealing the old store", () =>
        {
            string rule = Rule("prices", "[Unique(Conflict=UniqueConflict.Rename)] private int Rating { get; set; } = 12;");
            string path = Mod(f, host, "Prices", rule);
            var baseline = MixinWeaver.Weave(host, path).Snapshot();
            string upgrade = f.Revision(Game.Replace("public int Fixed", "public int Rating { get; } = 40; public int Fixed"));
            var next = MixinWeaver.Weave(upgrade, path);
            var review = PlanSnapshot.Parse(next.Snapshot().ToJson()).CompareTo(baseline);
            var change = review.Findings.Single(x => x.Code == "AM176");
            Check(review.Status == AuditStatus.Review && change.Id == "prices" &&
                change.Handler!.EndsWith("::Rating") && change.Before!.Contains("::Rating") &&
                change.After!.Contains("HostConflict = True"), change.Message);
            var prop = next.Members.Single(m => m.Kind == MemberKind.UniqueProperty);
            using var runtime = new MixinRuntime(next);
            var model = Call(runtime, "New")!;
            var type = model.GetType();
            Check(Equals(type.GetProperty("Rating")!.GetValue(model), 40) &&
                Equals(type.GetProperty(prop.Name, flags)!.GetValue(model), 12), "store alias");
            Check(MixinWeaver.Weave(host, path).Snapshot().ToJson() == baseline.ToJson(), "rollback changed bindings");
        });
        test("A new field-like game event appears exactly once in a strict conflict", () =>
        {
            string rule = Rule("receipts", "[Unique(Conflict=UniqueConflict.Error)] private event Action Quoted;");
            string path = Mod(f, host, "QuoteEvents", rule);
            var prior = MixinWeaver.Weave(host, path).Snapshot();
            string upgrade = f.Revision(Game.Replace("public int Fixed", "public event System.Action Quoted; public int Fixed"));
            var report = MixinWeaver.Audit(new(upgrade, [path], []), prior);
            var issue = report.Findings.Single(x => x.Code == "AM273");
            Check(report.Status == AuditStatus.Blocked && issue.Participants.Length == 2 &&
                issue.Participants.Single(p => p.Role == "Host").Member == "event System.Action Model::Quoted" &&
                issue.Message.Contains("receipts (Unique.Error)") && issue.Message.Contains("event System.Action Patch::Quoted"),
                issue.Message);
            Reject("AM273", () => MixinWeaver.Weave(upgrade, path));
        });
        test("Two prefix conventions matching one slot report both candidates", () =>
        {
            var bad = Soft.Replace("private void Farm_Tick", "private int Farm_get_Points() => 0; private void Farm_Tick");
            f.AnalyzeSource("ASA026", bad, host);
            try { MixinWeaver.Weave(host, Mod(f, host, "Duplicate", bad)); }
            catch (MixinException e) when (e.Code == "AM181" && e.Message.Contains("Farm_get_Points") &&
                e.Message.Contains("get_Farm_Points") && e.Message.Contains("found 2")) { return; }
            throw new Exception("Missing conflicting candidates");
        });
        test("Closed hosts still reject new storage and generic helpers in both checks", () =>
        {
            string closed = f.Revision(Game + "public class Shelf<T> { }");
            foreach (var (id, declaration) in new[]
            {
                ("ClosedPrice", "[Unique] private int Price { get; set; }"),
                ("ClosedHelper", "[Unique] private static T Keep<T>(T item) => item;")
            })
            {
                string source = Rule(id, declaration).Replace("typeof(Model)", "typeof(Shelf<int>)");
                f.AnalyzeSource("ASA036", source, closed);
                Reject("AM333", () => MixinWeaver.Weave(closed, Mod(f, closed, id, source)));
            }
        });
        foreach (var (id, declaration, code, analyzer) in new[]
        {
            ("Indexer", "[Unique] int this[int i] => i;", "AM341", "ASA046"),
            ("Init", "[Unique] int Level { get; init; }", "AM341", "ASA046"),
            ("Required", "[Unique] public required int Value { get; set; }", "AM341", "ASA046"),
            ("Twice", "[field: Unique] [Unique] int Level { get; set; }", "AM341", "ASA046"),
            ("ByRef", "[Unique] static T Identity<T>(ref T n) => n;", "AM342", "ASA047"),
            ("RefLike", "[Unique] static T Identity<T>(T n) where T : allows ref struct => n;", "AM342", "ASA047"),
            ("Unmanaged", "[Unique] static T Identity<T>(T n) where T : unmanaged => n;", "AM342", "ASA047"),
            ("NoRole", "[Unique] int n; int Level { get; set; }", "AM341", "ASA046"),
            ("ShadowOnly", "[Shadow] int Fixed;", "AM110", null)
        })
            test($"Reject unsupported member {id} before emission", () =>
            {
                var rule = Rule(id, declaration);
                if (analyzer != null) f.AnalyzeSource(analyzer, rule, host);
                var path = Mod(f, host, id, rule);
                Reject(code, () => MixinWeaver.Weave(host, path));
                Check(MixinWeaver.Audit(new(host, [path], [])).Status == AuditStatus.Blocked, "accepted in audit");
            });
    }
}
