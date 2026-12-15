using System.Reflection;
using System.Text;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

// A wide generated API and many ordinary classes live in the same host. Compute
// every expected value from the inputs, independently of the resulting hook reports.
internal sealed class ScaleWorld
{
    public const int MaxMods = 256;
    public const int Width = 4096;
    private const int Sections = 64;
    private const int Keys = 8;
    private const int Bindings = 4 * Keys;
    public string Host { get; }
    public string[] Mods { get; }
    public int GeneratedMethods { get; }

    public ScaleWorld(Fixture fixture, int count, bool small = false)
    {
        if (count is < 0 or > MaxMods || small && count > 1) throw new ArgumentOutOfRangeException(nameof(count));
        var width = small ? 8 : Width;
        var sections = small ? 1 : Sections;
        var methods = small ? 8 : 64;
        GeneratedMethods = width + sections * methods;
        var directory = small ? "mini" : "scale";
        Host = fixture.Component(directory, "ScaleHost", HostSource(width, sections, methods));
        Mods = Enumerable.Range(0, count).Select(i =>
            fixture.Component(directory, $"ScaleMod{i:D3}", ModSource(i), Host)).ToArray();
    }

    private static int Slot(int i) => i * (Width / MaxMods) + 1;

    public static string HostSource(int width, int sections = 1, int methods = 8)
    {
        var text = new StringBuilder("""
            public static class Ops { public static int Add(int x, int y) => x + y; }
            public static class Bucket<T> { public static int Step<U>(int x) => x + 2; }
            public static class Catalog {
                public static int Quote(int x) => x + 1;
                public static string Quote(string x) => x;
                public static int quote(int x) => x - 1;
            """);
        for (int i = 0; i < width; i++)
            text.AppendLine($"public static int Item{i}(int x) => Ops.Add(x, {i});");
        text.AppendLine("}");
        for (int n = 0; n < sections; n++)
        {
            text.AppendLine($"public static class Section{n} {{");
            for (int i = 0; i < methods; i++)
                text.AppendLine($"public static int Item{i}(int x) => x + {n + i};");
            text.AppendLine("}");
        }
        for (int i = 0; i < Keys; i++) text.AppendLine($"public class Key{i} {{}}");
        return text.ToString();
    }

    private static string ModSource(int i) => $$"""
        using Astra.Mixin;
        [Mixin(typeof(Catalog), Id = "catalog.{{i}}", Priority = {{1000 - i}})]
        public static class Rules {
            [ModifyArg("Item{{Slot(i)}}", typeof(Ops), "Add", 1)]
            public static int Amount(int value) => value + {{i + 1}};
            [Inject("Quote", At.Return, ParameterTypes = new[] { typeof(int) }, Cancellable = true)]
            public static void Total(int input, {{(i % 2 == 0 ? "CallbackInfo" : "CallbackRef")}}<int> result) {
                if (input == -{{i + 1}}) result.CancelWith({{i}});
                else result.ReturnValue = unchecked(result.ReturnValue * 31 + {{i + 1}});
            }
        }
        [Mixin(typeof(Section{{i % Sections}}), Id = "section.{{i}}")]
        public static class SectionRules {
            [ModifyReturnValue("Item{{i / Sections}}")]
            public static int Quantity(int value) => value + {{2 * i + 1}};
        }
        [Mixin(typeof(Bucket<Key{{i % Bindings / Keys}}>), Id = "bucket.{{i}}", Priority = {{1000 - i}})]
        public static class BucketRules {
            [ModifyReturnValue("Step", GenericArguments = new[] { typeof(Key{{i % Keys}}) })]
            public static int Amount(int value) => unchecked(value * 17 + {{i + 1}});
        }
        """;

    public WeaveResult Plan() => MixinWeaver.Weave(Host, Mods);

    public static int Expected(int count, int input)
    {
        int value = input + 1;
        for (int i = 0; i < count; i++)
        {
            if (input == -(i + 1)) return i;
            value = unchecked(value * 31 + i + 1);
        }
        return value;
    }

    public static Func<int, int> Quote(MixinRuntime runtime) =>
        runtime.Host.GetType("Catalog", true)!.GetMethod("Quote", [typeof(int)])!.CreateDelegate<Func<int, int>>();

    public static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    public void CheckPlan(WeaveResult result)
    {
        int count = Mods.Length;
        int closed = Math.Min(count, Bindings);
        Check(result.Mods.Count == count && result.Hooks.Count == 4 * count &&
            result.MixinTargets.Count == 3 * count && result.Selections.Count == 4 * count &&
            result.Targets.Count == (count == 0 ? 0 : 2 * count + 1 + closed), "Unexpected plan size");
        Check(result.Hooks.Where(h => h.GenericBinding != null).Select(h => h.GenericBinding!.Helper)
            .Distinct().Count() == closed, "Closed targets must share exactly one helper per binding");
        Check(result.Hooks.Where(h => h.Point == HookKind.Return && !h.DirectResult).Select(h => h.Id)
            .SequenceEqual(Enumerable.Range(0, count).Select(i => $"catalog.{i}")), "Callback order changed");
    }

    public void CheckExecution(WeaveResult result)
    {
        using var runtime = new MixinRuntime(result);
        Type Find(string name) => runtime.Host.GetType(name, true)!;
        static int Run(MethodInfo method) => method.CreateDelegate<Func<int, int>>()(7);
        int Item(string type, int index) => Run(Find(type).GetMethod($"Item{index}")!);
        int Generic(Type owner, Type argument) => Run(Find("Bucket`1").MakeGenericType(owner)
            .GetMethod("Step")!.MakeGenericMethod(argument));
        var quote = Quote(runtime);
        var label = Find("Catalog").GetMethod("Quote", [typeof(string)])!.CreateDelegate<Func<string, string>>();
        Check(label("A") == "A" && Run(Find("Catalog").GetMethod("quote")!) == 6, "Wrong overloaded or case-sensitive target");
        Check(Item("Catalog", 0) == 7 && Item("Section0", 7) == 14, "Unselected method changed");
        for (int i = 0; i < Mods.Length; i++)
        {
            Check(Item("Catalog", Slot(i)) == 7 + Slot(i) + i + 1, $"Argument changed at {i}");
            Check(Item($"Section{i % Sections}", i / Sections) == 7 + i % Sections + i / Sections + 2 * i + 1,
                $"Section target changed at {i}");
            Check(quote(-i - 1) == i, $"Cancellation failed at {i}");
        }
        Check(quote(7) == Expected(Mods.Length, 7), "Callback leaked after cancellation");
        for (int binding = 0; binding < Bindings; binding++)
        {
            int expected = 9;
            for (int i = binding; i < Mods.Length; i += Bindings) expected = unchecked(expected * 17 + i + 1);
            Check(Generic(Find($"Key{binding / Keys}"), Find($"Key{binding % Keys}")) == expected,
                $"Generic value changed at {binding}");
        }
        Check(Generic(typeof(int), Find("Key0")) == 9 && Generic(Find("Key0"), typeof(int)) == 9,
            "Unselected generic instance changed");
    }
}
