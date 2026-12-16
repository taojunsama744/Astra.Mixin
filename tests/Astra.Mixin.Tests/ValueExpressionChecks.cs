using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class ValueExpressionChecks
{
    private const string Host = """
        using System;
        [Flags] public enum Status { None = 0, Slow = 4, Heavy = 8 }
        public class Model {
            public static int Count;
            public static int Calls() => Count;
            public static int Mask(int flags) => flags & 4;
            public static int Effect(int value) { var flags = (Status)value; return (int)(GetStatus(flags) & Status.Slow); }
            public static Status GetStatus(Status flags) => flags;
            public static int Blend(int a,int b,int c) => a | b ^ c & 7;
            public static int Flip(int flags) => ~flags;
            public static int Left(int n,int bits) => n << bits;
            public static int Right(int n,int bits) => n >> bits;
            public static int Logical(int n,int bits) => n >>> bits;
            public static ulong Large(ulong n,int bits) => n >> bits;
            public static int Read(int[] items, int i) => items[i] + items.Length;
            public static int[][] Rows(int[][] rows, int n, int i) { rows[n][i] = 5; return rows; }
            public static int Nested(int[][] rows, int n, int i) => rows[n][i];
            public static void Write(int[] items, int i, int n) { items[i] = n; }
            public static void Put(int[,] grid, int x, int y, int n) => grid[x,y] = n;
            public static int Get(int[,] grid, int x, int y) => grid[x,y];
            public static int[] New(int n) => new int[n];
            public static int[][] Table(int n) => new int[n][];
            public static int[,] Matrix(int n) => new int[n,2];
            public static long Size(int[] items) => items.LongLength;
            public static bool IsText(object item) => item is string;
            public static int Check(object item) { if (item is string) { Count++; return 1; } return 2; }
            public static string Text(object item) => item as string;
            public static int Boxed(object n) => (int)n;
            public static string Cast(object n) => (string)n;
            public static int Narrow(double price, int units) => (int)price * units;
            public static byte Limited(int amount) => checked((byte)amount);
            public static int Lookup(string key) => key.Length;
            public static int Token() => Lookup("private-item-19");
            public static string Label() => "hidden-title";
            public static bool Offer(string key) => key == "private-item-19";
        }
        """;

    private const string Rules = """
        using System;
        using Astra.Mixin;
        [Mixin(typeof(Model),Id="values")] public static class Changes {
            [ModifyExpressionValue("Mask"),Expression("flags & 0x04")] public static int Clear(int n) => 0;
            [ModifyExpressionValue("Effect"),Expression("GetStatus(?) & 4")] public static Status Effect(Status n) => Status.Heavy;
            [ModifyExpressionValue("Blend"),Expression("a | b ^ c & 7")] public static int Flag(int n) => n+2;
            [ModifyExpressionValue("Flip"),Expression("~flags")] public static int Flip(int n) => n+1;
            [ModifyExpressionValue("Left"),Expression("n << bits")] public static int Left(int n) => n+1;
            [ModifyExpressionValue("Right"),Expression("n >> bits")] public static int Right(int n) => n+1;
            [ModifyExpressionValue("Logical"),Expression("n >>> bits")] public static int Logical(int n) => n-1;
            [ModifyExpressionValue("Large"),Expression("n >> bits")] public static ulong Large(ulong n) => n+2;
            [ModifyExpressionValue("Read"),Expression("@(items[i]) + items.Length")] public static int Read(int n) => n*2;
            [ModifyExpressionValue("Read"),Expression("items.Length")] public static int Size(int n) => n+2;
            [ModifyExpressionValue("Size"),Expression("items.LongLength")] public static long Long(long n) => n+3;
            [ModifyExpressionValue("Rows"),Expression("rows[n][i] = ?")] public static int Rows(int n) => n*3;
            [ModifyExpressionValue("Nested"),Expression("rows[?][i]")] public static int Nested(int n) => n-2;
            [ModifyExpressionValue("Write"),Expression("items[i] = n")] public static int Write(int v, int[] a, int i, int n) { Model.Count++; return v+i; }
            [ModifyExpressionValue("Put"),Expression("grid[x,y] = ?")] public static int Put(int v) { Model.Count++; return v+4; }
            [ModifyExpressionValue("Get"),Expression("grid[?,y]")] public static int Get(int v) => v*2;
            [ModifyExpressionValue("New"),Expression("new int[n]")] public static int[] New(int[] values) => new int[values.Length+1];
            [ModifyExpressionValue("Table"),Expression("new int[n][]")] public static int[][] Table(int[][] rows) => new int[rows.Length+1][];
            [ModifyExpressionValue("Matrix"),Expression("new int[n,2]")] public static int[,] Matrix(int[,] values) => new int[values.Length,3];
            [ModifyExpressionValue("IsText"),Definition("Label", Type=typeof(string)),Expression("item is Label")]
            public static bool IsText(bool b) => !b;
            [ModifyExpressionValue("Check"),Expression("item is string")] public static bool Check(bool b) => !b;
            [ModifyExpressionValue("Text"),Expression("item as string")] public static string Text(string s) => s ?? "fallback";
            [ModifyExpressionValue("Boxed"),Expression("(int)n")] public static int Boxed(int n) => n+1;
            [ModifyExpressionValue("Cast"),Expression("(string)n")] public static string Cast(string s) => s+"!";
            [ModifyExpressionValue("Narrow"),Expression("@((int)price) * units")] public static int Narrow(int n) => n-1;
            [ModifyExpressionValue("Limited"),Expression("(byte)amount")] public static byte Limited(byte n) => (byte)(n-1);
            [ModifyExpressionValue("Token"),Expression("Lookup('private-item-19')")] public static int Token(int n) => n+1;
            [ModifyExpressionValue("Label"),Expression("\"hidden-title\"")] public static string Label(string s) => s+"!";
            [ModifyExpressionValue("Offer"),Expression("key == 'private-item-19'")] public static bool Offer(bool v) => !v;
        }
        """;

    public static WeaveResult ForVerification(Fixture f)
    {
        string host = f.Revision(Host);
        return MixinWeaver.Weave(host, f.Component("values", "ValueMod", Rules, host));
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        string host = f.Revision(Host);
        var plan = new Lazy<WeaveResult>(() => MixinWeaver.Weave(host, f.Component("values", "ValueMod", Rules, host)));
        static void Equal(object value, object? actual)
        {
            if (!Equals(value, actual)) throw new Exception($"Expected {value}, got {actual}");
        }
        static void Throws<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new Exception($"Expected {typeof(T).Name}");
        }
        test("Analyzer and portable plans agree on extended expressions without publishing string contents", () =>
        {
            f.AnalyzeSource(null, Rules, host);
            var json = plan.Value.Snapshot().ToJson();
            Equal(false, json.Contains("hidden-title") || json.Contains("private-item-19"));
            var saved = PlanSnapshot.Parse(json);
            Equal(AuditStatus.Ready, plan.Value.Snapshot().CompareTo(saved).Status);
        });
        test("Bitwise precedence, masks, shifts and unsigned right shifts", () =>
        {
            using var r = new MixinRuntime(plan.Value);
            Equal(0, Call(r, "Mask", 7));
            Equal(8, Call(r, "Effect", 4));
            Equal((8 | 3 ^ 5 & 7) + 2, Call(r, "Blend", 8, 3, 5));
            Equal(-4, Call(r, "Flip", 4));
            Equal(13, Call(r, "Left", 3, 34));
            Equal(-3, Call(r, "Right", -8, 1));
            Equal(int.MaxValue - 1, Call(r, "Logical", -1, 1));
            Equal((ulong.MaxValue >> 1) + 2, Call(r, "Large", ulong.MaxValue, 65));
        });
        test("Vector, jagged and rectangular arrays keep distinct indices and exact result types", () =>
        {
            using var r = new MixinRuntime(plan.Value);
            int[] items = [10, 4];
            Equal(12, Call(r, "Read", items, 1));
            Equal(5L, Call(r, "Size", items));
            Call(r, "Write", items, 1, 17);
            Equal(18, items[1]);
            int[][] rows = [[5, 6], [9]];
            Call(r, "Rows", rows, 1, 0);
            Equal(15, rows[1][0]);
            Equal(13, Call(r, "Nested", rows, 1, 0));
            var grid = new int[2,3];
            Call(r, "Put", grid, 1, 2, 7);
            Equal(11, grid[1,2]);
            Equal(22, Call(r, "Get", grid, 1, 2));
            Equal(4, ((int[])Call(r, "New", 3)!).Length);
            Equal(4, ((int[][])Call(r, "Table", 3)!).Length);
            Equal(18, ((int[,])Call(r, "Matrix", 3)!).Length);
        });
        test("Array failures precede write modifiers, including nonzero lower bounds", () =>
        {
            using var r = new MixinRuntime(plan.Value);
            var grid = (int[,])Array.CreateInstance(typeof(int), [2,3], [1,-1]);
            Throws<IndexOutOfRangeException>(() => Call(r, "Write", new int[1], -1, 1));
            Throws<IndexOutOfRangeException>(() => Call(r, "Put", grid, 0, 0, 2));
            var write = r.Host.GetType("Model")!.GetMethod("Write")!;
            try { write.Invoke(null, [null, 0, 2]); throw new Exception("Missing null check"); }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException is NullReferenceException) { }
            Equal(0, Call(r, "Calls"));
            Call(r, "Put", grid, 1, -1, 2);
            Equal(6, grid[1,-1]);
        });
        test("CLR type tests, checked casts, narrowing and boxing preserve exceptions", () =>
        {
            using var r = new MixinRuntime(plan.Value);
            Equal(false, Call(r, "IsText", "s"));
            Equal(true, Call(r, "IsText", 3));
            Equal(1, Call(r, "Check", 3));
            Equal(2, Call(r, "Check", "s"));
            Equal("fallback", Call(r, "Text", 1));
            Equal("s!", Call(r, "Cast", "s"));
            Equal(6, Call(r, "Boxed", 5));
            Equal(12, Call(r, "Narrow", 5.75, 3));
            Equal((byte)6, Call(r, "Limited", 7));
            Throws<InvalidCastException>(() => Call(r, "Cast", 4));
            Throws<OverflowException>(() => Call(r, "Limited", 256));
        });
        test("String transforms preserve literal identity and equality", () =>
        {
            using var r = new MixinRuntime(plan.Value);
            Equal(16, Call(r, "Token"));
            Equal("hidden-title!", Call(r, "Label"));
            Equal(false, Call(r, "Offer", "private-item-19"));
            Equal(true, Call(r, "Offer", "other"));
        });
    }
}
