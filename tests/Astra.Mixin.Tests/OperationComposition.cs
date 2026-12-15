using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static partial class OperationChecks
{
    private static void Composition(World w, Action<string, Action> test)
    {
        test("Priority overrides Order and file name, independent of input order", () =>
        {
            string outer = w.Plugin(Outer, 0, "a.outer");
            string inner = w.Plugin(Inner, 1, "z.inner");
            var plan = MixinWeaver.Weave(w.Path, outer, inner);
            if (plan.Host.Sha256 != MixinWeaver.Weave(w.Path, inner, outer).Host.Sha256 ||
                !plan.Hooks.Select(h => h.Id).SequenceEqual(["z.inner", "a.outer"]))
                throw new Exception("Unstable wrapper chain");
            Check(plan, "Work", 4, 245, "MAYXCxy");
        });
        test("Short circuit skips all inner wrappers and redirect, then transforms the result", () =>
            w.Expect("Work", 4, 14, "MABPSTD", Inner, Surround, Redirect, """
                [WrapOperation("Work", typeof(Rate), "Apply", Order=-50)]
                public static int Stop(Rate r, int n, int k, Func<Rate,int,int,int> next) {
                    Model.Trace += "S"; return n * 2;
                }
                """));
        test("Calling next twice repeats only the inner chain", () =>
            w.Expect("Work", 4, 249, "MABPYCyYCyTD", Inner, Surround, """
                [WrapOperation("Work", typeof(Rate), "Apply", Order=-50)]
                public static int Retry(Rate r, int n, int k, Func<Rate,int,int,int> next) =>
                    next(r,n,k) + next(r,n+1,k);
                """));
        test("A wrapper can handle a thrown call and return normally", () =>
            w.Expect("Guard", -1, 31, "MABPCHTDF", Surround.Replace("Work", "Guard").Replace("return n+1", "return n"), """
                [WrapOperation("Guard", typeof(Rate), "Apply")]
                public static int Recover(Rate r, int n, int k, Func<Rate,int,int,int> next) {
                    try { return next(r,n,k); }
                    catch(InvalidOperationException) { Model.Trace += "H"; return 34; }
                }
                """));
        test("Uncaught failures skip result transform and After", () =>
            w.Expect("Guard", -3, -2, "MABPYCEF", Inner.Replace("Work", "Guard"), Surround.Replace("Work", "Guard")));
        test("Receiver may be replaced explicitly", () =>
            w.Expect("Work", 4, 21, "MAC", """
                [WrapOperation("Work", typeof(Rate), "Apply")]
                public static int Replace(Rate r, int n, int k, Func<Rate,int,int,int> next) =>
                    next(new Rate(),n,k);
                """));
        test("Reference results, reference inputs and typed next preserve their types", () =>
            w.Expect("Text", 4, 9, "", """
                [WrapOperation("Text",typeof(Model),"Label")]
                public static string Name(string s, Func<string,string> next) => next(s+s);
                [ModifyExpressionValue("Text",typeof(Model),"Label")]
                public static string Tag(string s) => s+"??";
                """));
        test("Two field reads can be selected independently without writing the field", () =>
            w.Expect("Fields", 4, 11, "", """
                [ModifyExpressionValue("Fields",typeof(Model),"Field",Kind=At.Field,Require=2,Ordinal=0)]
                public static int Add(int n) => n+3;
                """));
        test("Ordered transforms apply to every matching call", () =>
            w.Expect("Batch", 4, 69, "[]", """
                [ModifyExpressionValue("Batch",typeof(Model),"Twice",Require=3,Order=2)]
                public static int Add(int n) => n+3;
                [ModifyExpressionValue("Batch",typeof(Model),"Twice",Require=3,Order=1)]
                public static int Double(int n) => n*2;
                """));
        test("Multiple Store hooks compose before the assignment", () =>
            w.Expect("Local", 4, 154, "F", Store, """
                [ModifyVariable("Local", 0, LocalAccess.Store, Order=3)]
                public static int Double(int n) => n*2;
                """));
        test("Plan reports slot access, call signatures and original offsets", () =>
        {
            var plan = w.Plan(Outer, Inner, Store, Load, Surround);
            var slots = plan.Hooks.Where(h => h.Point == HookKind.ModifyVariable).ToArray();
            var wrappers = plan.Hooks.Where(h => h.Point == HookKind.WrapOperation).ToArray();
            if (slots.Length != 2 || slots.Any(h => h.LocalIndex != 0 || h.Offsets.Length != 1) ||
                !slots.Select(h => h.LocalAccess).ToHashSet().SetEquals([LocalAccess.Load, LocalAccess.Store]) ||
                wrappers.Length != 2 || wrappers.Any(h => !h.Members.Single().Contains("Rate::Apply")) ||
                wrappers[0].Offsets.Single() != wrappers[1].Offsets.Single())
                throw new Exception("Incomplete operation report");
        });
        test("Reentrant wrapper calls do not overwrite outer inputs", () =>
            w.Expect("Static", 4, 20, "", """
                [WrapOperation("Static",typeof(Model),"Twice")]
                public static int Reenter(int n, Func<int,int> next) =>
                    n <= 0 ? 0 : Model.Static(n-1) + next(n);
                """));
        test("Continuation has no target object and is reused at the same site", () =>
        {
            using var runtime = new MixinRuntime(w.Plan("""
                private static Func<int,int> saved;
                [WrapOperation("Static",typeof(Model),"Twice")]
                public static int Link(int n, Func<int,int> next) {
                    saved ??= next;
                    if (next.Target != null || !ReferenceEquals(saved, next))
                        throw new Exception("Unexpected capture or replacement");
                    return next(n);
                }
                """));
            if (!Equals(8, Fixture.Call(runtime, "Static", 4)) || !Equals(14, Fixture.Call(runtime, "Static", 7)))
                throw new Exception("Unexpected results");
        });
        test("Warm typed wrappers allocate no managed objects per arithmetic call", () =>
        {
            using var runtime = new MixinRuntime(w.Plan(Static));
            var call = runtime.Host.GetType("Model")!.GetMethod("Static")!.CreateDelegate<Func<int, int>>();
            for (int i = 0; i < 4096; i++) call(i);
            long before = GC.GetAllocatedBytesForCurrentThread();
            int sum = 0;
            for (int i = 0; i < 4096; i++) sum += call(i);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (sum != 4096 * 4100 || bytes != 0)
                throw new Exception($"Wrong result or allocation in wrapper: {sum}, {bytes} bytes");
        });
    }
}
