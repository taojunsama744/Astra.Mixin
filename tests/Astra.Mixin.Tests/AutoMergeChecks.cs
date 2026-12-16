using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class AutoMergeChecks
{
    private const string Host = """
        public interface IRead<T> { T Read(); }
        public interface IHistory<T> : IRead<T> { T Value { get; set; } T Echo(T n); }
        public interface ISave<T> { T[] Values(); }
        public class Model {
            public static int Seeds;
            public static string Mode;
            public static int Count() => Seeds;
            public static int Next() => ++Seeds;
            public Model() : this(0) { }
            public Model(int n) { }
            public int Sell(int n) => n;
            public static Model New() => new Model();
            public static void Configure(string mode) => Mode = mode;
        }
        """;

    private const string Auto = """
        using Astra.Mixin;
        using System;
        [Mixin(typeof(Model), AutoMerge = true, Id="stock")]
        public sealed class Price {
            private static int Scale = Model.Mode == null ? 1 : 3;
            private int Count;
            private readonly int start = Model.Next() > 1 ? 10 : 2;
            private string Label { get; } = Model.Mode ?? "default";
            private int Bonus => start * Scale + Label.Length;
            private event Action<int> Changed;
            private T Keep<T>(T amount) => amount;
            private int Apply(int n) => Keep(n + Bonus + ++Count);
            [ModifyReturnValue("Sell")] private int Grant(int n) {
                int result = Apply(n);
                Changed?.Invoke(result);
                return result;
            }
        }
        """;

    private const string Closed = """
        using Astra.Mixin;
        [Mixin(typeof(Model), Id="int.books", AutoMerge=true), MixinInterface]
        public sealed class Book : IHistory<int>, ISave<int> {
            public int Value { get; set; } = 7;
            public int Read() => Value;
            public int Echo(int n) => Value+n;
            public int[] Values() => new[]{Value};
        }
        """;
    private const string Soft = """
        using Astra.Mixin;
        [Mixin(typeof(Model), Id="string.books"), MixinInterface(typeof(IHistory<string>), Prefix="Text_")]
        public sealed class TextBook {
            private string Text_Value {get;set;} = "before";
            private string Text_Read() => Text_Value;
            private string Text_Echo(string n) => Text_Value + n;
        }
        """;

    private static string Plugin(Fixture f, string host, string name, string body) =>
        f.Component("auto", name, body, host);

    public static WeaveResult ForVerification(Fixture f)
    {
        string host = f.Revision(Host);
        return MixinWeaver.Weave(host, Plugin(f, host, "Stock", Auto), Plugin(f, host, "Book", Closed),
            Plugin(f, host, "TextBook", Soft));
    }

    private static void Equal(object expected, object? actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}");
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        string host = f.Revision(Host);
        test("Opt-in merges private helpers and state with conditional and coalescing initializers", () =>
        {
            f.AnalyzeSource(null, Auto, host);
            var mod = Plugin(f, host, "Stock", Auto);
            var result = MixinWeaver.Weave(host, mod);
            var snapshot = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal(true, snapshot.Members.Where(m => m.Kind != MemberKind.Handler)
                .All(m => m.Unique is { Conflict: UniqueConflict.Isolate }));
            Equal(3, snapshot.Members.Count(m => m.HasInitializer));
            using var r = new MixinRuntime(result);
            var a = Call(r, "New")!;
            var sell = a.GetType().GetMethod("Sell")!;
            Equal(1, Call(r, "Count"));
            Equal(15, sell.Invoke(a, [5]));
            Equal(16, sell.Invoke(a, [5]));
            Call(r, "Configure", "ab");
            var b = Call(r, "New")!;
            Equal(2, Call(r, "Count"));
            Equal(18, sell.Invoke(b, [5]));
            Equal(17, sell.Invoke(a, [5]));
            using var clean = MixinRuntime.Load(host, mod);
            // The static initializer runs before Configure can set the mode.
            // The instance initializer then observes "alt" and a fresh counter.
            Call(clean, "Configure", "alt");
            Equal(11, Call(clean, "Sell", 5));
            Equal(1, Call(clean, "Count"));
        });
        test("Automatic private names do not merge storage across mods or steal host members", () =>
        {
            string Provider(string name, int n) => Plugin(f, host, name, $$"""
                using Astra.Mixin;
                [Mixin(typeof(Model), AutoMerge=true, Id="{{name}}")] public sealed class Price {
                    private int Seeds = {{n}};
                    private int Add(int n) => n + ++Seeds;
                    [ModifyReturnValue("Sell")] private int Grant(int n) => Add(n);
                }
                """);
            var a = Provider("Small", 1);
            var b = Provider("Big", 20);
            var result = MixinWeaver.Weave(host, a, b);
            Equal(result.Snapshot().ToJson(), MixinWeaver.Weave(host, b, a).Snapshot().ToJson());
            using var r = new MixinRuntime(result);
            var model = Call(r, "New")!;
            var sell = model.GetType().GetMethod("Sell")!;
            Equal(28, sell.Invoke(model, [5]));
            Equal(30, sell.Invoke(model, [5]));
            Equal(0, Call(r, "Count"));
        });
        test("Closed interfaces substitute inherited slots, arrays and prefixed accessors independently", () =>
        {
            f.AnalyzeSource(null, Closed, host);
            f.AnalyzeSource(null, Soft, host);
            var result = MixinWeaver.Weave(host, Plugin(f, host, "Book", Closed), Plugin(f, host, "TextBook", Soft));
            var plan = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal(5, plan.Interfaces.Length);
            Equal(9, plan.Interfaces.Sum(i => i.Slots.Length));
            using var r = new MixinRuntime(result);
            var model = Call(r, "New")!;
            Type API(string name, Type argument) => r.Host.GetType(name + "`1")!.MakeGenericType(argument);
            var nums = API("IHistory", typeof(int));
            var text = API("IHistory", typeof(string));
            Equal(7, nums.GetProperty("Value")!.GetValue(model));
            Equal("before", text.GetProperty("Value")!.GetValue(model));
            nums.GetProperty("Value")!.SetValue(model, 18);
            text.GetProperty("Value")!.SetValue(model, "abc");
            Equal(18, API("IRead", typeof(int)).GetMethod("Read")!.Invoke(model, null));
            Equal("abc", API("IRead", typeof(string)).GetMethod("Read")!.Invoke(model, null));
            Equal(20, nums.GetMethod("Echo")!.Invoke(model, [2]));
            Equal("abc!", text.GetMethod("Echo")!.Invoke(model, ["!"]));
            Equal(18, ((int[])API("ISave", typeof(int)).GetMethod("Values")!.Invoke(model, null)!)[0]);
        });
        test("Two explicit projections of one generic interface keep their CLR slots", () =>
        {
            var mod = Plugin(f, host, "Twin", """
                using Astra.Mixin;
                [Mixin(typeof(Model)), MixinInterface] public class Both : IRead<int>, IRead<string> {
                    int IRead<int>.Read() => 8;
                    string IRead<string>.Read() => "eight";
                }
                """);
            using var r = MixinRuntime.Load(host, mod);
            var model = Call(r, "New")!;
            var api = r.Host.GetType("IRead`1")!;
            Equal(8, api.MakeGenericType(typeof(int)).GetMethod("Read")!.Invoke(model, null));
            Equal("eight", api.MakeGenericType(typeof(string)).GetMethod("Read")!.Invoke(model, null));
        });
        test("A generic interface in a separate assembly keeps the exact inherited event type", () =>
        {
            var api = f.Component("external", "Contracts", """
                using System;
                public interface IWatch<T> { event Action<T> Changed; void Set(T next); }
                public interface IPrices : IWatch<int> { }
                """, host);
            var plugin = f.Component("external", "Tracker", """
                using System;
                using Astra.Mixin;
                [Mixin(typeof(Model)), MixinInterface] public sealed class Watch : IPrices {
                    public event Action<int> Changed;
                    public void Set(int next) => Changed?.Invoke(next);
                }
                """, host, api);
            using var r = MixinRuntime.Load(host, plugin);
            var model = Call(r, "New")!;
            var contract = model.GetType().GetInterfaces().Single(i => i.IsGenericType);
            Equal("Contracts", contract.Assembly.GetName().Name);
            int tracked = 0;
            Action<int> observe = n => tracked += n;
            var changed = contract.GetEvent("Changed")!;
            changed.AddEventHandler(model, observe);
            contract.GetMethod("Set")!.Invoke(model, [7]);
            changed.RemoveEventHandler(model, observe);
            contract.GetMethod("Set")!.Invoke(model, [9]);
            Equal(7, tracked);
        });
        test("Optional automatic state is skipped when the requested operation is missing", () =>
        {
            string source = """
                using Astra.Mixin;
                [OptionalMixin("TestHost", "Model", AutoMerge=true)] public sealed class Bonus {
                    private int value = 8;
                    [ModifyReturnValue("Absent", Require=0)] private int Apply(int current) => current + value;
                }
                """;
            var result = MixinWeaver.Weave(host, Plugin(f, host, "Skipped", source));
            Equal(0, result.Members.Count);
            Equal(0, result.Constructors.Count);
            Equal(true, result.Host.Bytes.Span.SequenceEqual(File.ReadAllBytes(host)));
        });
        test("Generic interface collisions include closed inherited host implementations", () =>
        {
            var path = Plugin(f, host, "FirstBook", Closed);
            var other = Plugin(f, host, "SecondBook", Closed.Replace("int.books", "other.books"));
            ContextChecks.Reject("AM182", () => MixinWeaver.Weave(host, path, other), "System.Int32", "other.books");
            var update = f.Revision(Host.Replace("public class Model", """
                public class Parent<T> : IRead<T> { public T Read()=>default; }
                public class Model : Parent<int>
                """));
            ContextChecks.Reject("AM182", () => MixinWeaver.Weave(update, path), "original host", "System.Int32");
            var text = Plugin(f, host, "OtherType", Soft);
            Equal(2, MixinWeaver.Weave(update, text).Interfaces.Count);
        });
        test("AutoMerge stays opt-in and leaves public members explicit", () =>
        {
            f.AnalyzeSource("ASA009", Auto.Replace("private int Count", "public int Count"), host);
            f.AnalyzeSource("ASA046", Auto.Replace("private int Bonus => start * Scale + Label.Length;",
                "private int Bonus { get; init; }"), host);
            ContextChecks.Reject("AM170", () => MixinWeaver.Weave(host, Plugin(f, host, "Public",
                Auto.Replace("private int Count", "public int Count"))));
            ContextChecks.Reject("AM341", () => MixinWeaver.Weave(host, Plugin(f, host, "Manual",
                Auto.Replace("AutoMerge = true", "AutoMerge = false").Replace("private int Count", "[Unique] private int Count"))));
        });
    }
}
