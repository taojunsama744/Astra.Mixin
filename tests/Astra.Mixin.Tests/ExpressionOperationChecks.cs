using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class ExpressionOperationChecks
{
    private const string Host = """
        public class Model {
            public int Rate = 17;
            public static int Count;
            public static int Calls() => Count;
            public static int Quote(int price, int units, int fee) => checked(price * units + fee);
            public static int Dynamic(int a, int b) => Value(a) * Value(b);
            public static int Value(int n) { Count++; return n; }
            public static bool CanBuy(int coins,int total) => coins >= total;
            public static bool Lower(float a, float b) => a <= b;
            public static int Gate(int coins,int total) { if(coins>=total){ Count++; return 1; } return 0; }
            public static bool Known(object item) => item is string;
            public static int Kind(object item) { if(item is string){ Count++; return 8; } return 0; }
            public int Read() => Rate;
            public int Set(int value) { Rate = value; return Rate; }
            public static int Get(int[] items,int i) => items[i];
            public static void Put(int[] items,int i,int n) => items[i] = n;
            public static int Square(int[,] grid,int i,int j) => grid[i,j];
            public static void Assign(int[,] grid,int i,int j,int n) => grid[i,j] = n;
            public static int Size(int[] items) => items.Length;
            public static int Branch(int x, int y) => x * y + x * y;
        }
        """;

    private const string Wrap = """
        [WrapOperation("Quote"),Expression("@(price * units) + fee")]
        public static int Quote(int a,int b,Func<int,int,int> next) => next(a,b)/2;
        [WrapOperation("Dynamic"),Expression("Value(a) * Value(b)")]
        public static int More(int a,int b,Func<int,int,int> next) => next(a,b)+next(a,b+1);
        [WrapOperation("CanBuy"),Expression("coins >= total")]
        public static bool Credit(int coins,int total,Func<int,int,bool> next) => next(coins+100,total);
        [WrapOperation("Lower"),Expression("a <= b")]
        public static bool Lower(float a,float b,Func<float,float,bool> next) => next(a,b);
        [WrapOperation("Gate",Order=0),Expression("coins >= total")]
        public static bool Pass(int coins,int total,Func<int,int,bool> next) => next(coins+100,total);
        [WrapOperation("Gate",Order=1),Expression("coins < total")]
        public static bool Fail(int coins,int total,Func<int,int,bool> next) => next(coins,total+10);
        [WrapOperation("Known"),Expression("item is string")]
        public static bool Known(object item,Func<object,bool> next) => next(item.ToString());
        [WrapOperation("Kind"),Expression("item is string")]
        public static bool Kind(object item,Func<object,bool> next) => !next(item);
        [WrapOperation("Read",typeof(Model),"Rate",FieldAccess.Read)]
        public static int Read(Model shop,Func<Model,int> next) => next(shop)+5;
        [WrapOperation("Set",typeof(Model),"Rate",FieldAccess.Write)]
        public static void Set(Model shop,int n,Action<Model,int> next) { if (n>0) next(shop,n+1); }
        [WrapOperation("Get",typeof(int[]),ArrayAccess.Read)]
        public static int Get(int[] a,int i,Func<int[],int,int> next) { Model.Count++; return next(a,i)*2; }
        [WrapOperation("Put"),Expression("items[i] = n")]
        public static void Put(int[] a,int i,int n,Action<int[],int,int> next) { Model.Count++; next(a,i,n+3); }
        [WrapOperation("Square"),Expression("grid[i,j]")]
        public static int Square(int[,] a,int i,int j,Func<int[,],int,int,int> next) => next(a,i,j)+1;
        [WrapOperation("Assign"),Expression("grid[i,j] = n")]
        public static void Assign(int[,] a,int i,int j,int n,Action<int[,],int,int,int> next) => next(a,i,j,n*2);
        [WrapOperation("Size"),Expression("items.Length")]
        public static int Size(int[] a,Func<int[],int> next) => next(a)+10;
        """;

    private const string Adjust = """
        [ModifyExpressionValue("Quote"),Expression("price * units")]
        public static int Fee(int n) => n+60;
        [ModifyExpressionValue("Read"),Expression("this.Rate")]
        public static int Raise(int n) => n+1;
        [ModifyArray("Get",typeof(int[]),ArrayAccess.Read)]
        public static int Add(int n) => n+1;
        [ModifyExpressionValue("Put"),Expression("items[i] = ?")]
        public static int Put(int n) => n*2;
        """;

    private static string Code(string name, string body) =>
        $$"""using System; using Astra.Mixin; [Mixin(typeof(Model), Id="{{name}}")] public static class Rule { {{body}} }""";

    private static (string Host, string Wrapper, string Other) Setup(Fixture f)
    {
        string host = f.Revision(Host);
        return (host, f.Component("operations", "Wrappers", Code("first", Wrap), host),
            f.Component("operations", "Others", Code("second", Adjust), host));
    }

    public static WeaveResult ForVerification(Fixture f)
    {
        var (host, wrapper, other) = Setup(f);
        return MixinWeaver.Weave(host, wrapper, other);
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var (host, wrapper, other) = Setup(f);
        var batch = new Lazy<WeaveResult>(() => MixinWeaver.Weave(host, wrapper, other));
        static void Equal(object expected, object? actual)
        {
            if (!expected.Equals(actual)) throw new Exception($"Expected {expected}, got {actual}");
        }
        test("Wrapper declarations, old schema refusal and stable ordered plans", () =>
        {
            f.AnalyzeSource(null, Code("first", Wrap), host);
            var plan = PlanSnapshot.Parse(batch.Value.Snapshot().ToJson());
            Equal(plan.ToJson(), MixinWeaver.Weave(host, other, wrapper).Snapshot().ToJson());
            ContextChecks.Reject("AM160", () => PlanSnapshot.Parse((plan with { SchemaVersion = 19 }).ToJson()));
        });
        test("Operation wrappers share operands, preserve checked math and compose with value transforms", () =>
        {
            using var r = new MixinRuntime(batch.Value);
            Equal(270, Call(r, "Quote", 100, 3, 60));
            Equal(27, Call(r, "Dynamic", 3, 4));
            Equal(2, Call(r, "Calls"));
            try { Call(r, "Quote", int.MaxValue, 2, 1); }
            catch (OverflowException) { return; }
            throw new Exception("lost checked multiply");
        });
        test("Continuation handles materialized, unordered, opposite branch and type predicates", () =>
        {
            using var r = new MixinRuntime(batch.Value);
            Equal(true, Call(r, "CanBuy", 250, 300));
            Equal(false, Call(r, "CanBuy", 50, 300));
            Equal(true, Call(r, "Lower", 1f, 2f));
            Equal(false, Call(r, "Lower", float.NaN, 2f));
            Equal(1, Call(r, "Gate", 210, 300));
            Equal(0, Call(r, "Gate", 209, 300));
            Equal(true, Call(r, "Known", 3));
            Equal(8, Call(r, "Kind", 5));
            Equal(0, Call(r, "Kind", "s"));
        });
        test("Field and array wrappers run exactly once with typed continuation, even mixed with transforms", () =>
        {
            using var r = new MixinRuntime(batch.Value);
            Equal(23, Call(r, "Read"));
            Equal(17, Call(r, "Set", 0));
            Equal(11, Call(r, "Set", 10));
            int[] items = [7];
            Equal(15, Call(r, "Get", items, 0));
            Call(r, "Put", items, 0, 3);
            Equal(9, items[0]);
            Equal(11, Call(r, "Size", items));
            foreach (var name in new[] { "Get", "Put" })
            {
                try { Call(r, name, name == "Get" ? [items, 3] : [items, 3, 6]); throw new Exception("bounds"); }
                catch (IndexOutOfRangeException) { }
            }
            Equal(2, Call(r, "Calls"));
            int[,] cells = new int[2,3];
            Call(r, "Assign", cells, 1, 2, 8);
            Equal(17, Call(r, "Square", cells, 1, 2));
        });
        test("AM188 groups by original site, reports both authors and is strict only on request", () =>
        {
            var request = new WeaveRequest(host, [wrapper, other], []);
            var standard = MixinWeaver.Audit(request);
            Equal(AuditStatus.Ready, standard.Status);
            var issue = standard.Findings.Single(x => x.Code == "AM188" && x.Target!.Contains("::Quote("));
            Equal("first,second", string.Join(",", issue.Participants.Select(p => p.Id)));
            Equal(true, issue.Message.Contains("@(price * units) + fee"));
            var store = standard.Sites.Single(x => x.Target.Contains("::Put("));
            Equal(HookKind.ModifyExpressionValue, store.Chain[0].Point);
            Equal(HookKind.WrapOperation, store.Chain[1].Point);
            Equal(standard.ToJson(), MixinWeaver.Audit(request with { ModPaths = [other, wrapper] }).ToJson());
            var strict = request with { StrictExpressions = true };
            var blocked = MixinWeaver.Audit(strict);
            Equal(AuditStatus.Blocked, blocked.Status);
            Equal(true, blocked.Sites.Single(s => s.Target.Contains("::Quote(")).Conflict);
            ContextChecks.Reject("AM188", () => MixinWeaver.Weave(strict), "first", "second", "IL_");
        });
        test("Distinct ordinals and one mod remain independent under strict expressions", () =>
        {
            string Part(string id, int ordinal) => f.Component("operations", id, Code(id,
                $$"""[ModifyExpressionValue("Branch",Require=2,Ordinal={{ordinal}}),Expression("x*y")] public static int Add(int n) => n+1;"""), host);
            string a=Part("A1",0), b=Part("A2",1);
            var request = new WeaveRequest(host, [a,b], []) { StrictExpressions = true };
            Equal(AuditStatus.Ready, MixinWeaver.Audit(request).Status);
            using var r = new MixinRuntime(MixinWeaver.Weave(request));
            Equal(14, Call(r, "Branch", 2, 3));
            Equal(AuditStatus.Ready, MixinWeaver.Audit(request with { ModPaths = [wrapper] }).Status);
        });
        test("Bad continuation shape and overlap with internal lowering fail before emission", () =>
        {
            string Invalid(string id, string body) => f.Component("operations", id, Code(id, body), host);
            string wrong = Invalid("Bad", """
                [WrapOperation("Quote"),Expression("price * units")] public static int Bad(int n,Func<int,int> next) => n;
                """);
            ContextChecks.Reject("AM138", () => MixinWeaver.Weave(host, wrong), "IL_");
            string overlap = Invalid("Inside", """
                [ModifyConstant("CanBuy",0)] public static int Flip(int n) => 1;
                """);
            ContextChecks.Reject("AM138", () => MixinWeaver.Weave(host, wrapper, overlap), "Inside");
        });
    }
}
