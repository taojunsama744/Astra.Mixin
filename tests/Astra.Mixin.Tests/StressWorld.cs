using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

/// <summary>Independent mod DLLs with an executable order oracle. Only the fixture owns files.</summary>
internal sealed class StressWorld
{
    internal const int Size = 100;
    private const string HostSource = """
        using System;
        public sealed class Rate {
            public int Apply(int value, int multiplier) {
                Model.Record(21);
                return unchecked(value * multiplier);
            }
        }
        public static class Model {
            private static readonly Rate Rate = new Rate();
            [ThreadStatic] private static int[] events;
            [ThreadStatic] private static int count;
            [ThreadStatic] private static int fault;
            [ThreadStatic] public static int Stop;
            public static void Begin(int stop, int fail) {
                events ??= new int[1024];
                count = 0;
                Stop = stop;
                fault = fail;
            }
            public static int[] Trace() => events.AsSpan(0, count).ToArray();
            public static void Record(int code) {
                events[count++] = code;
                if (fault == code) throw new InvalidOperationException("planned fault");
            }
            public static int Compute(int n) {
                try {
                    Record(20);
                    int value = unchecked(17 + Rate.Apply(n, 3));
                    Record(22);
                    return value;
                } finally { Record(23); }
            }
            public static int Hot(int n) => n + 1;
        }
        """;

    private static int Priority(int i) => i % 7 - 3;
    private static int Order(int i, int phase) => (i * (phase + 2) + phase) % 5 - 2;
    private static string Id(int i) => $"batch.{(i * 37) % Size:D3}";

    private static string Wrapper(int i) => $$"""
        [WrapOperation("Compute", typeof(Rate), "Apply", Order={{Order(i, 6)}})]
        public static int Wrap(Rate rate, int x, int multiplier, System.Func<Rate, int, int, int> next) {
            Model.Record({{6000 + i}});
            int result = next(rate, unchecked(x * 29 + {{i + 1}}), multiplier);
            Model.Record({{7000 + i}});
            return unchecked(result * 11 + {{i + 1}});
        }
        """;

    private static string ModSource(int i, bool wrap) => $$"""
        using Astra.Mixin;
        [Mixin(typeof(Model), Id="{{Id(i)}}", Priority={{Priority(i)}})]
        public static class Patch {
            [Inject("Compute", At.Head, Cancellable=true, Order={{Order(i, 1)}})]
            public static void Enter(ref int n, CallbackInfo<int> ci) {
                Model.Record({{1000 + i}});
                n = unchecked(n * 31 + {{i + 1}});
                if (Model.Stop == {{1000 + i}}) ci.CancelWith(n);
            }
            [Inject("Compute", At.Invoke, Owner=typeof(Rate), Member="Apply", Order={{Order(i, 2)}})]
            public static void Before() => Model.Record({{2000 + i}});
            [ModifyArg("Compute", typeof(Rate), "Apply", 0, Order={{Order(i, 3)}})]
            public static int Transform(int x) {
                Model.Record({{3000 + i}});
                return unchecked(x * 17 + {{i + 1}});
            }
            [Inject("Compute", At.Invoke, Owner=typeof(Rate), Member="Apply", Shift=Shift.After, Order={{Order(i, 4)}})]
            public static void After() => Model.Record({{4000 + i}});
            [Inject("Compute", At.Return, Cancellable=true, Order={{Order(i, 5)}})]
            public static void End(int n, CallbackInfo<int> ci) {
                Model.Record({{5000 + i}});
                ci.ReturnValue = unchecked(ci.ReturnValue * 13 + n + {{i + 1}});
                if (Model.Stop == {{5000 + i}}) ci.Cancel();
            }
            [ModifyReturnValue("Hot")]
            public static int Add(int value) => unchecked(value + {{i + 1}});
            {{(wrap ? Wrapper(i) : "")}}
        }
        """;

    public StressWorld(Fixture fixture, bool wrap = false, bool stackCallbacks = false)
    {
        Host = fixture.Component("stress/app", "BatchHost", HostSource);
        Mods = Enumerable.Range(0, Size).Select(i =>
        {
            var source = ModSource(i, wrap);
            if (stackCallbacks) source = source.Replace("CallbackInfo<int>", "CallbackRef<int>");
            return fixture.Component("stress/mods", $"BatchMod{Size - i:D3}", source, Host);
        }).ToArray();
    }

    public string Host { get; }
    public string[] Mods { get; }

    public WeaveResult Plan(int count = Size) => MixinWeaver.Weave(Host, Mods[..count]);

    // Derive expectations from the declarations, never from the emitted instructions or reports.
    private static int[] Phase(int count, int phase) => Enumerable.Range(0, count)
        .OrderByDescending(Priority).ThenBy(i => Order(i, phase)).ThenBy(Id, StringComparer.Ordinal)
        .Select(i => phase * 1000 + i).ToArray();

    public static int[] Schedule(int count, bool wrap = false)
    {
        int[] enter = wrap ? Phase(count, 6) : [];
        return [.. Phase(count, 1), 20, .. Phase(count, 2), .. Phase(count, 3),
            .. enter, 21, .. enter.Reverse().Select(code => code + 1000),
            .. Phase(count, 4), 22, 23, .. Phase(count, 5)];
    }

    public static void CheckPlan(WeaveResult plan, int count, bool wrap = false)
    {
        var hooks = plan.Hooks.Where(h => h.Target.Contains("::Compute(", StringComparison.Ordinal)).ToArray();
        int expectedCount = count * (wrap ? 6 : 5);
        if (plan.Mods.Count != count || hooks.Length != expectedCount || plan.Hooks.Count != expectedCount + count)
            throw new Exception("Wrong module or hook count");
        var actual = hooks.Select(h => h.Id);
        var expected = Schedule(count, wrap).Where(c => c is >= 1000 and < 7000).Select(c => Id(c % 1000));
        if (!actual.SequenceEqual(expected)) throw new Exception("Hook report order differs from the expected order");
    }

    public static int Expected(int seed, int[] schedule, int stop = -1)
    {
        int n = seed, value = seed;
        foreach (int code in schedule)
        {
            int k = code % 1000 + 1;
            unchecked
            {
                if (code == 20) value = n;
                if (code == 21) value *= 3;
                if (code == 22) value += 17;
                if (code / 1000 == 1) n = n * 31 + k;
                if (code / 1000 == 3) value = value * 17 + k;
                if (code / 1000 == 6) value = value * 29 + k;
                if (code / 1000 == 7) value = value * 11 + k;
                if (code / 1000 == 5) value = value * 13 + n + k;
            }
            if (code == stop) return code < 2000 ? n : value;
        }
        return value;
    }

    internal sealed class Session : IDisposable
    {
        private readonly MixinRuntime _runtime;
        public Action<int, int> Begin { get; }
        public Func<int, int> Compute { get; }
        public Func<int, int> Hot { get; }
        public Func<int[]> Trace { get; }

        public Session(WeaveResult plan)
        {
            _runtime = new MixinRuntime(plan);
            var model = _runtime.Host.GetType("Model", true)!;
            T Bind<T>(string method) where T : Delegate => model.GetMethod(method)!.CreateDelegate<T>();
            Begin = Bind<Action<int, int>>("Begin");
            Compute = Bind<Func<int, int>>("Compute");
            Hot = Bind<Func<int, int>>("Hot");
            Trace = Bind<Func<int[]>>("Trace");
        }

        public void Check(int seed, int[] schedule, int stop = -1, int fault = -1)
        {
            Begin(stop, fault);
            try
            {
                var got = Compute(seed);
                if (fault >= 0 || got != Expected(seed, schedule, stop)) throw new Exception($"Unexpected result {got}");
            }
            catch (InvalidOperationException ex) when (fault >= 0 && ex.Message == "planned fault") { }
            var expected = schedule;
            if (stop >= 0 || fault >= 0)
            {
                int pos = Array.IndexOf(schedule, Math.Max(stop, fault));
                if (pos < 0) throw new Exception("Stop event not present");
                expected = schedule[..(pos + 1)];
                if (fault is >= 2000 and < 5000 or >= 6000) expected = [.. expected, 23];
            }
            var trace = Trace();
            if (!trace.SequenceEqual(expected))
            {
                int pos = trace.Zip(expected).TakeWhile(x => x.First == x.Second).Count();
                throw new Exception($"First trace mismatch at {pos}, length {trace.Length}, expected {expected.Length}");
            }
        }

        public WeakReference Context() => new(AssemblyLoadContext.GetLoadContext(_runtime.Host)!);
        public void Dispose() => _runtime.Dispose();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static WeakReference RunAndRelease(WeaveResult plan, int[] schedule)
    {
        using var session = new Session(plan);
        session.Check(7, schedule);
        return session.Context();
    }
}
