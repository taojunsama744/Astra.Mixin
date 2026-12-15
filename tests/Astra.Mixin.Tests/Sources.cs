namespace Astra.Mixin.Tests;

internal static class Sources
{
    public const string Host = """
        using System;
        public class Model
        {
            public int Offset = 7;
            public static int Count;
            public static int Compute(int n) => n + 1;
            public int Instance(int n) => Offset + n;
            public static void Touch(int n) => Count += n;
            public static int GetCount() => Count;
            public static int Pick(int n) => n;
            public static string Pick(string text) => text;
            public static int Scale(int n, int factor) => n * factor;
            public static int Cost(int n) => 1 + Scale(n, 5);
            public static int Pair(int n) => Scale(n, 10) + Scale(n, 4);
            public static int Use(int n) => Pick(n) + Pick("hi").Length;
            public static int NoArgs(int n) => n + Zero();
            public static int Many(int n)
            {
                if (n < 0) return -1;
                if (n == 0) return 3;
                return 42;
            }
            public static int Guarded(int n)
            {
                try
                {
                    if (n == 0) throw new DivideByZeroException();
                    if (n == 1) throw new ArgumentException();
                    return 8;
                }
                catch (DivideByZeroException) { return 2; }
                finally { Count++; }
            }
            public static int Nested(int n) => n <= 0 ? 0 : 1 + Nested(n - 1);
            public static int Fail() => throw new InvalidOperationException();
            public static int Args(int n) { n *= 3; return n; }
            public static T Unsupported<T>(T n) => n;
            public static int Take(ref int n) => n;
            public static int Zero() => 3;
            public static int Zero(int n) => n;
            public static string Text(string text) => text.ToUpperInvariant();
            public static System.Collections.Generic.List<int> Values() => new() { 3 };
        }
        """;

    public const string Hooks = """
        [Inject(nameof(Model.Touch), At.Head, Cancellable = true)]
        public static void Before(int n, CallbackInfo ci) { if (n < 0) ci.Cancel(); }
        [Inject(nameof(Model.Touch), At.Return)]
        public static void After(CallbackInfo ci) { Model.Count++; }

        [Inject(nameof(Model.Pick), At.Return, ParameterTypes = new[] { typeof(int) })]
        public static void Select(CallbackInfo<int> ci) => ci.ReturnValue = 99;
        [Inject(nameof(Model.Zero), At.Return, ParameterTypes = new Type[0])]
        public static void SelectZero(CallbackInfo<int> ci) => ci.ReturnValue = 9;
        [Inject(nameof(Model.Many), At.Return)]
        public static void Many(CallbackInfo<int> ci) => ci.ReturnValue *= 2;
        [Inject(nameof(Model.Guarded), At.Return)]
        public static void Post(CallbackInfo<int> ci) { ci.ReturnValue += Model.Count; Model.Count += 10; }
        [Inject(nameof(Model.Nested), At.Return)]
        public static void Recursive(CallbackInfo<int> ci) => ci.ReturnValue += 1;

        [Inject(nameof(Model.Compute), At.Head, Cancellable = true)]
        public static void Gate(ref int n, CallbackInfo<int> ci)
        {
            if (n == -2) ci.ReturnValue = 123;
            if (n < 0 && n != -2) ci.CancelWith(77);
            n++;
        }
        [Inject(nameof(Model.Compute), At.Return, Cancellable = true, Order = 1)]
        public static void First(CallbackInfo<int> ci)
        {
            if (ci.ReturnValue == 3) ci.CancelWith(-10);
            else ci.ReturnValue += 10;
        }
        [Inject(nameof(Model.Compute), At.Return, Order = 2)]
        public static void End(CallbackInfo<int> ci) => ci.ReturnValue *= 3;

        [Inject(nameof(Model.Instance), At.Head, CaptureInstance = true)]
        public static void Begin(Model self, ref int n, CallbackInfo<int> ci) => n *= self.Offset;
        [Inject(nameof(Model.Instance), At.Return, CaptureInstance = true)]
        public static void Finish(Model self, CallbackInfo<int> ci) => ci.ReturnValue += self.Offset;

        [Inject(nameof(Model.Args), At.Head)]
        public static void Change(ref int n, CallbackInfo<int> ci) => n += 2;
        [Inject(nameof(Model.Args), At.Return)]
        public static void Check(int n, CallbackInfo<int> ci) => ci.ReturnValue += n;
        [Inject(nameof(Model.Text), At.Return)]
        public static void Suffix(CallbackInfo<string> ci) => ci.ReturnValue += "!";
        [Inject(nameof(Model.Values), At.Return)]
        public static void List(CallbackInfo<System.Collections.Generic.List<int>> ci) => ci.ReturnValue.Add(7);
        """;

    public const string Double = """
        [Inject("Compute", At.Return)]
        public static void Twice(CallbackInfo<int> ci) => ci.ReturnValue *= 2;
        """;
    public const string Plus = """
        [Inject("Compute", At.Return)]
        public static void Add(CallbackInfo<int> ci) => ci.ReturnValue += 3;
        """;
}
