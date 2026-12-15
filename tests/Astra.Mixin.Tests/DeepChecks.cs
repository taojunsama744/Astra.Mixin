using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using Mono.Cecil;
using Mono.Cecil.Cil;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class DeepChecks
{
    private const string Host = """
        using System;
        public class Box
        {
            public int Value;
            public Box() { Value=1; }
            public Box(string s) { Value=s.Length; }
            public Box(int a, int b) { Model.Count++; if(a<0)throw new ArgumentException(); Value=a*b; }
        }
        public struct Pair { public int A; public Pair(int a) { A=a; } }
        public class Model
        {
            public static int Count, Taps;
            public static string Log="";
            public int Fee=2;
            public static int GetCount() => Count;
            public static int GetTaps() => Taps;
            public static string Trace() => Log;
            static int Tap(int n) { Taps++; return n; }
            static void Keep(ref int n) { }
            public static int Make(int n)
            {
                int extra=n+1;
                Keep(ref extra);
                return 10 + new Box("hi").Value + new Box(Tap(n), Tap(3)).Value;
            }
            public static int Two(int n) => new Box(n,2).Value + new Box(n,3).Value;
            public static int Empty() => new Box().Value;
            public static int Invalid(int n) => new Pair(n).A;
            public static int Risk(int n)
            {
                try { return new Box(n,3).Value; }
                catch(ArgumentException) { return -7; }
                finally { Log+="F"; }
            }
            public static int Sum(int[] a,int i) => 3 + a[Tap(i)];
            public static int Store(int[] a,int i,int v)
            {
                int bonus = 2;
                Keep(ref bonus);
                a[Tap(i)] = Tap(v);
                return 3 + a[i];
            }
            public static int Maybe(int[] a,int i) => (i>0 ? a : new int[2])[0];
            public static int Either(int[] a,int i) { a[0]=i>0?Tap(i):Tap(3); return a[0]; }
            public static string Text(string[] a,object[] b)
            {
                b[0]="obj"; a[0]="ref"; return a[0]+":"+b[0];
            }
            public static int Bits(byte[] a,bool[] b)
            {
                b[0]=true; a[0]=3; return a[0]+(b[0]?10:0);
            }
            public static int Nested(int[] a) { a[0] = a[1] + a[2]; return a[0]; }
            public static string Mixed(string[] a, object[] b, int n) => (string)(n > 0 ? a : b)[0];
            public static int Original(int n) => new[] { n, 2, n+1 }[0];
            public static int Ref(int[] a) { ref int p = ref a[0]; p++; return p; }
            public static int Element(int n)
            {
                var data = new Pair[1];
                data[0]=new Pair(n);
                return Data(data[0]);
            }
            static int Data(Pair p) => p.A;
            public static int Fault(int i)
            {
                try { int[] a = i < 0 ? null : new int[1]; a[Tap(i)] = Tap(6); return 9; }
                catch (NullReferenceException) { return 10; }
                catch (IndexOutOfRangeException) { return 11; }
                finally { Log+="F"; }
            }
            public static void Put(object[] a) { a[0]=new object(); }
            public static int[] Values = new int[] { 4, 5 };
            static int[] Once() { Taps++; return Values; }
            public static int Access() => Once()[Tap(0)] + Values[Tap(1)];
            public static int Wide(int n) => Values[(long)n];
            public static int Filter(int n)
            {
                int value = n+1;
                Keep(ref value);
                try
                {
                    Log+="B";
                    if(n < 0) throw new ArgumentException();
                    return value*2;
                }
                catch(ArgumentException) when(n == -1) { Log+="C"; return 0; }
                finally { Log+="F"; }
            }
            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
            public static int Sync(int n) => n+1;
            public static int Repeat(int n) { Count++; return n + 1; }
            public static int Alternative(int n) => n * 2;
            public static int Plain(int n) => n+2;
            public static void NoArgs() { Count++; }
            public static int Recurse(int n) => n==0 ? 1 : Recurse(n-1)+1;
            public virtual int Virtual(int n) => n + Fee;
            public static int ViaBase(int n) => new Child().Virtual(n);
            public static int Switch(int n)
            {
                switch(n)
                {
                    case 0:return 10; case 1:return 15; case 2:return 13; case 3:return 9; case 4:return 20;
                    default:return 0;
                }
            }
            public static int Integrated(int[] data, int n)
            {
                int credit = n + 1;
                Keep(ref credit);
                var item = new Box(n, 4);
                data[0] = item.Value;
                return data[0];
            }
        }
        public class Child : Model { public override int Virtual(int n) => 3*base.Virtual(n); }
        """;

    private const string Creation = """
        [Inject("Make", At.NewObject, Owner=typeof(Box), CallParameterTypes=new[]{typeof(int), typeof(int)})]
        public static void Before(int n, [LocalCapture(0)] int extra) { Model.Log+="A"; if(extra!=n+1) throw new Exception(); }
        [ModifyArg("Make", typeof(Box), Constructors.Instance, 0, Order=1, CallParameterTypes=new[]{typeof(int),typeof(int)})]
        public static int Inc(int n) { Model.Log+="B"; return n+1; }
        [ModifyArgs("Make", typeof(Box), Constructors.Instance, Order=2, CallParameterTypes=new[]{typeof(int),typeof(int)})]
        public static void Edit(ref int a,ref int b,[LocalCapture(0)] int x) { Model.Log+="C"; a+=x; b+=1; }
        [WrapOperation("Make", typeof(Box), Constructors.Instance, CallParameterTypes=new[]{typeof(int),typeof(int)})]
        public static Box Around(int a,int b,Func<int,int,Box> next)
        { Model.Log+="D"; var box=next(a,b); Model.Log+="E"; return box; }
        [ModifyExpressionValue("Make", typeof(Box), Constructors.Instance, Kind=At.NewObject,
            CallParameterTypes=new[]{typeof(int),typeof(int)})]
        public static Box Result(Box box) { Model.Log+="F"; box.Value+=1; return box; }
        [Inject("Make", At.NewObject, Owner=typeof(Box), Shift=Shift.After, Require=2, Ordinal=1)]
        public static void After() { Model.Log+="G"; }
        [WrapOperation("Empty",typeof(Box),Constructors.Instance)]
        public static Box Empty(Func<Box> next) => new Box { Value=next().Value+6 };
        [Inject("Risk", At.NewObject, Owner=typeof(Box), Shift=Shift.After)]
        public static void Success() => Model.Log+="Y";
        [ModifyArgs("Risk",typeof(Box),Constructors.Instance)]
        public static void Arguments(ref int x,ref int y) => y++;
        [Slice(FromKind=At.NewObject, FromOwner=typeof(Box), FromOrdinal=0, FromShift=Shift.After)]
        [Redirect("Two", typeof(Box), Constructors.Instance)]
        public static Box Replace(int a,int b) => new Box { Value=a+b };
        """;

    private const string Arrays = """
        [ModifyArray("Sum",typeof(int[]),ArrayAccess.Read)]
        public static int Plus(int[] a, int i, int v) => a.Length + 10*i + v;
        [Inject("Store", At.ArrayWrite, Owner=typeof(int[]))]
        public static void Before([LocalCapture(0)] int bonus) => Model.Log+="A";
        [ModifyArray("Store",typeof(int[]),ArrayAccess.Write,Order=1)]
        public static int Cap(int value, [LocalCapture(0)] int extra) { Model.Log+="B"; return value + extra; }
        [ModifyArray("Store",typeof(int[]),ArrayAccess.Write,Order=2)]
        public static int Scale(int[] a, int i, int value) { Model.Log+="C"; return value*a.Length+i; }
        [Inject("Store", At.ArrayWrite, Owner=typeof(int[]),Shift=Shift.After)]
        public static void After(int[] a,int i,int v) { Model.Log+="D"; if(a[i]==v) throw new Exception(); }
        [Inject("Store", At.ArrayRead, Owner=typeof(int[]))]
        public static void Start() => Model.Log+="E";
        [ModifyArray("Store",typeof(int[]),ArrayAccess.Read)]
        public static int Read(int value) { Model.Log+="F"; return value + 1; }
        [Inject("Store", At.ArrayRead, Owner=typeof(int[]),Shift=Shift.After)]
        public static void Done() => Model.Log+="G";
        [ModifyArray("Text",typeof(string[]),ArrayAccess.Read)]
        public static string Format(string v) => v + "!";
        [ModifyArray("Text",typeof(object[]),ArrayAccess.Write)]
        public static object Replace(object v) => "other";
        [ModifyArray("Bits",typeof(byte[]),ArrayAccess.Write)]
        public static byte AddByte(byte v) => (byte)(v+3);
        [ModifyArray("Bits",typeof(bool[]),ArrayAccess.Read)]
        public static bool Negate(bool v) => !v;
        [ModifyArray("Maybe",typeof(int[]),ArrayAccess.Read)]
        public static int Maybe(int v) => v+1;
        [ModifyArray("Either",typeof(int[]),ArrayAccess.Write)]
        public static int Change(int v) => v*3;
        [ModifyArray("Fault",typeof(int[]),ArrayAccess.Write)]
        public static int Fault(int v) { Model.Count++; return v; }
        [ModifyArray("Put",typeof(object[]),ArrayAccess.Write)]
        public static object Identity(object o) => o;
        [ModifyArray("Access",typeof(int[]),ArrayAccess.Read,Require=2)]
        public static int Twice(int[] a,int i,int v) => v*2;
        [ModifyArray("Wide",typeof(int[]),ArrayAccess.Read)]
        public static int Wide(int[] a,int i,int v) => v+i;
        [ModifyArray("Original",typeof(int[]),ArrayAccess.Write, Require=3,Ordinal=0)]
        public static int Initial(int n) => n*2;
        [Slice(FromKind=At.ArrayRead,FromOwner=typeof(int[]),FromOrdinal=0,FromShift=Shift.After,
               ToKind=At.ArrayWrite,ToOwner=typeof(int[]))]
        [ModifyArray("Nested",typeof(int[]),ArrayAccess.Read)]
        public static int Last(int n) => n+5;
        [ModifyArray("Element",typeof(Pair[]),ArrayAccess.Write)]
        public static Pair ChangeStruct(Pair p) => new Pair(p.A*2);
        [ModifyArray("Element",typeof(Pair[]),ArrayAccess.Read)]
        public static Pair ReadStruct(Pair[] a,int i,Pair p) => new Pair(p.A+1);
        """;
    private const string Outer = """
        [WrapMethod("Filter")]
        public static int Guard(int n,Func<int,int> next)
        {
            Model.Log+="A";
            try { return n==10 ? 8 : next(n)+10; }
            catch(ArgumentException) { Model.Log+="!";return -9; }
            finally { Model.Log+="Z"; }
        }
        [WrapMethod("Integrated")]
        public static int Integrate(int[] data,int n,Func<int[],int,int> next) => 2*next(data,n+1);
        """;
    private const string Inner = """
        [WrapMethod("Filter")]
        public static int Watch(int n,Func<int,int> next) { Model.Log+="I"; var v=next(n); Model.Log+="O"; return v+1; }
        [Inject("Filter",At.Head,Cancellable=true)]
        public static void Head(int n, CallbackInfo<int> ci) { Model.Log+="H"; if(n==4)ci.CancelWith(50); }
        [ModifyReturnValue("Filter")]
        public static int End(int v) { Model.Log+="R";return v+2; }
        [WrapMethod("Repeat")]
        [AlsoTarget("Alternative")]
        [Group("two",Min=2,Max=2)]
        public static int Twice(int n,Func<int,int> next) => next(n)+next(n+1);
        [WrapMethod("Recurse")]
        public static int Recursive(int n,Func<int,int> next) { Model.Count++;return next(n)+1; }
        [WrapMethod("Virtual")]
        public static int Virtual(Model self, int n, Func<Model,int,int> next) => next(self,n+1)+self.Fee;
        [WrapMethod("NoArgs")]
        public static void Void(Action next) { next(); next(); }
        [WrapMethod("Switch")]
        public static int Cases(int n,Func<int,int> next) => next(n)+7;
        [ModifyArgs("Integrated", typeof(Box), Constructors.Instance)]
        public static void Both(ref int n,ref int b,[LocalCapture(0)]int x) { n+=x;b++; }
        [ModifyArray("Integrated",typeof(int[]),ArrayAccess.Write)]
        public static int Write(int[] a,int i,int v) => v-2;
        [ModifyArray("Integrated",typeof(int[]),ArrayAccess.Read)]
        public static int Read(int v,[LocalCapture(0)] int bonus) => v+bonus;
        [Inject("Integrated",At.Return)]
        public static void End([LocalCapture(0)]int credit, CallbackInfo<int> ci) => ci.ReturnValue+=credit;
        """;

    private static void Equal(object expected, object? actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, received {actual}");
    }

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MixinException e) when (e.Code == code) { return; }
        throw new Exception($"Expected {code}");
    }

    private static string Source(string id, string code, int priority = 0) => $$"""
        using System;
        using Astra.Mixin;
        [Mixin(typeof(Model),Id="{{id}}",Priority={{priority}})]
        public static class Patch { {{code}} }
        """;
    private static string Mod(Fixture f, string host, string name, string code, int priority = 0) =>
        f.Component(name, name, Source(name, code, priority), host);

    private static string Hundred(Fixture f, string host)
    {
        var handlers = string.Join("\n", Enumerable.Range(0, 100).Reverse().Select(i => $$"""
            [WrapMethod("Plain", Order={{i}})]
            public static int Layer{{i}}(int n, Func<int,int> next)
            {
                if (n != {{i}}) throw new Exception("Unexpected layer");
                return next(n+1)+2;
            }
            """));
        return Mod(f, host, "HundredLayers", handlers);
    }

    public static WeaveResult ForVerification(Fixture f)
    {
        string host = f.Component("deep", "DeepHost", Host);
        return MixinWeaver.Weave(host, Mod(f, host, "DeepArrays", Arrays), Mod(f, host, "DeepCreation", Creation),
            Mod(f, host, "DeepOuter", Outer, 20), Mod(f, host, "DeepInner", Inner, 10), Hundred(f, host));
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        string host = f.Component("deep", "DeepHost", Host);
        var arrays = Mod(f, host, "DeepArrays", Arrays);
        var creation = Mod(f, host, "DeepCreation", Creation);
        var outer = Mod(f, host, "DeepOuter", Outer, 20);
        var inner = Mod(f, host, "DeepInner", Inner, 10);
        test("One hundred method wrappers bind in Order and only the original method remains public", () =>
        {
            var result = MixinWeaver.Weave(host, Hundred(f, host));
            var snapshot = PlanSnapshot.Parse(result.Snapshot().ToJson());
            Equal(true, snapshot.Hooks.Select(h => h.Order).SequenceEqual(Enumerable.Range(0, 100)));
            using var r = new MixinRuntime(result);
            var run = r.Host.GetType("Model")!.GetMethod("Plain")!.CreateDelegate<Func<int, int>>();
            Parallel.For(0, 1000, _ => Equal(302, run(0)));
        });
        test("Deep hook signatures pass Roslyn diagnostics", () =>
        {
            foreach (string code in new[] { Arrays, Creation, Inner, Outer }) f.Analyzer(null, code, hostPath: host);
        });
        test("NewObject picks the right overload and composes observers, typed edits, wrappers and result", () =>
        {
            using var r = MixinRuntime.Load(host, creation);
            Equal(45, Call(r, "Make", 3));
            Equal(2, Call(r, "GetTaps"));
            Equal(1, Call(r, "GetCount"));
            Equal("ABCDEFG", Call(r, "Trace"));
            Equal(7, Call(r, "Empty"));
        });
        test("Only the second construction is redirected inside the creation slice", () =>
        {
            using var r = MixinRuntime.Load(host, creation);
            Equal(15, Call(r, "Two", 4));
            Equal(1, Call(r, "GetCount"));
        });
        test("A throwing constructor skips After, keeps its catch and runs finally", () =>
        {
            using var r = MixinRuntime.Load(host, creation);
            Equal(-7, Call(r, "Risk", -1));
            Equal("F", Call(r, "Trace"));
            Equal(12, Call(r, "Risk", 3));
            Equal("FYF", Call(r, "Trace"));
        });
        test("Array observers and transforms see original operands and priority chain in both directions", () =>
        {
            using var r = MixinRuntime.Load(host, arrays);
            int[] a = [1, 2];
            Equal(19, Call(r, "Store", a, 1, 5));
            Equal(15, a[1]);
            Equal(2, Call(r, "GetTaps"));
            Equal("ABCDEFG", Call(r, "Trace"));
            Equal(30, Call(r, "Sum", a, 1));
            Equal(15, a[1]);
        });
        test("Exact vectors distinguish reference loads, covariance, byte and bool stores", () =>
        {
            using var r = MixinRuntime.Load(host, arrays);
            string[] a = [""];
            object[] b = [""];
            Equal("ref!:other", Call(r, "Text", a, b));
            Equal("ref", a[0]);
            Equal("other", b[0]);
            Equal(6, Call(r, "Bits", new byte[1], new bool[1]));
            try
            {
                object[] covariant = a;
                r.Host.GetType("Model")!.GetMethod("Put")!.Invoke(null, [covariant]);
                throw new Exception("Expected covariance check");
            }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException is ArrayTypeMismatchException) { }
        });
        test("Array sources include fields, calls, array literals, conditional values and equal type joins", () =>
        {
            using var r = MixinRuntime.Load(host, arrays);
            Equal(18, Call(r, "Access"));
            Equal(3, Call(r, "GetTaps"));
            Equal(5, Call(r, "Maybe", new[] { 4 }, 1));
            Equal(1, Call(r, "Maybe", new[] { 4 }, 0));
            Equal(9, Call(r, "Either", new int[1], 0));
            Equal(8, Call(r, "Original", 4));
            Equal(6, Call(r, "Wide", 1));
        });
        test("A slice between array boundaries modifies one nested read", () =>
        {
            using var r = MixinRuntime.Load(host, arrays);
            Equal(12, Call(r, "Nested", new[] { 0, 3, 4 }));
        });
        test("Typed ldelem and stelem copy struct elements", () =>
        {
            using var r = MixinRuntime.Load(host, arrays);
            Equal(11, Call(r, "Element", 5));
        });
        test("Invalid writes evaluate all input expressions and skip transforms, preserving exception regions", () =>
        {
            using var r = MixinRuntime.Load(host, arrays);
            Equal(10, Call(r, "Fault", -1));
            Equal(11, Call(r, "Fault", 1));
            Equal(0, Call(r, "GetCount"));
            Equal(9, Call(r, "Fault", 0));
            Equal(1, Call(r, "GetCount"));
            Equal(6, Call(r, "GetTaps"));
            Equal("FFF", Call(r, "Trace"));
        });
        foreach (var (n, expected, trace) in new[] { (2,19,"AIHBFROZ"), (4,61,"AIHOZ"), (10,8,"AZ"),
            (-1,13,"AIHBCFROZ"), (-2,-9,"AIHBF!Z") })
            test($"WrapMethod preserves filters, cancellation and cleanup for {n}", () =>
            {
                using var r = MixinRuntime.Load(host, inner, outer);
                Equal(expected, Call(r, "Filter", n));
                Equal(trace, Call(r, "Trace"));
            });
        test("Zero-argument Action, repeatable continuations, AlsoTarget and groups", () =>
        {
            using var r = MixinRuntime.Load(host, inner);
            Call(r, "NoArgs");
            Equal(2, Call(r, "GetCount"));
            Equal(9, Call(r, "Repeat", 3));
            Equal(4, Call(r, "GetCount"));
            Equal(14, Call(r, "Alternative", 3));
        });
        test("Recursion re-enters the wrapper and direct base dispatch retains its receiver", () =>
        {
            using var r = MixinRuntime.Load(host, inner);
            Equal(8, Call(r, "Recurse", 3));
            Equal(4, Call(r, "GetCount"));
            Equal(8, Call(r, "Virtual", 3));
            Equal(24, Call(r, "ViaBase", 3));
            Equal(20, Call(r, "Switch", 2));
        });
        test("Whole-method wrapping combines creation, both array directions, captures and Return", () =>
        {
            using var r = MixinRuntime.Load(host, inner, outer);
            var values = new int[1];
            Equal(82, Call(r, "Integrated", values, 2));
            Equal(33, values[0]);
            Equal(1, Call(r, "GetCount"));
        });
        test("Deep bindings have stable plan, order and byte-for-byte output under reversed plugin order", () =>
        {
            var a = MixinWeaver.Weave(host, arrays, creation, outer, inner);
            var b = MixinWeaver.Weave(host, inner, outer, creation, arrays);
            var plan = PlanSnapshot.Parse(a.Snapshot().ToJson());
            Equal(a.Host.Sha256, b.Host.Sha256);
            Equal(AuditStatus.Ready, b.Snapshot().CompareTo(plan).Status);
            Equal(2, plan.Groups.Single().Matched);
            var review = MixinWeaver.Audit(new(host, [inner, outer, arrays, creation], []));
            Equal(AuditStatus.Ready, review.Status);
            var chain = review.Sites.Single(s => s.Target.Contains("::Filter(") && s.Offset == 0).Chain;
            Equal("DeepOuter,DeepInner,DeepInner", string.Join(",", chain.Select(p => p.Id)));
        });

        test("Wrapper order remains stable across concurrent calls with per-invocation arrays", () =>
        {
            using var r = MixinRuntime.Load(host, inner, outer);
            var run = r.Host.GetType("Model")!.GetMethod("Integrated")!.CreateDelegate<Func<int[], int, int>>();
            Parallel.For(0, 10000, i =>
            {
                var data = new int[1];
                int expected = (2 * i + 3) * 5 - 2;
                Equal((expected + 2 * (i + 2)) * 2, run(data, i));
                Equal(expected, data[0]);
            });
        });
        test("Trace the original creation and array offsets before and after weaving without mutating the file", () =>
        {
            var bytes = File.ReadAllBytes(host);
            var view = LocalInspection.Inspect(host, "Model", "Integrated").Single();
            Equal(1, view.Sites.Count(s => s.Instruction.StartsWith("newobj ")));
            Equal(1, view.Sites.Count(s => s.Instruction.StartsWith("stelem.")));
            Equal(1, view.Sites.Count(s => s.Instruction.StartsWith("ldelem.")));
            var result = MixinWeaver.Weave(host, inner, outer);
            Equal(true, bytes.SequenceEqual(File.ReadAllBytes(host)));
            using var assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(result.Host.Bytes.ToArray()));
            var type = assembly.MainModule.GetType("Model");
            var entry = type.Methods.Single(m => m.Name == "Integrated");
            Equal(true, entry.IsPublic && entry.IsStatic);
            Equal(1, entry.Body.Instructions.Count(i => i.OpCode.Code == Code.Call));
            Equal(true, type.Methods.Where(m => m.Name.StartsWith("<>AstraBody_")).All(m => m.IsPrivate));
            Equal(true, type.Methods.Single(m => m.Name == "Virtual").IsVirtual);
        });
        test("An optional wrapper and empty array site emit no helpers", () =>
        {
            var mod = Mod(f, host, "AbsentDeep", """
                [WrapMethod("Absent",Require=0)] public static int Missing(int n, Func<int,int> next)=>next(n);
                [ModifyArray("Repeat",typeof(int[]),ArrayAccess.Read,Require=0)] public static int Value(int v)=>v;
                [Inject("Repeat",At.NewObject,Owner=typeof(Box),Require=0)] public static void Nothing() { }
                """);
            var result = MixinWeaver.Weave(host, mod);
            Equal(0, result.Hooks.Count);
            Equal(3, result.Selections.Count);
            Equal(result.OriginalSha256, result.Host.Sha256);
            PlanSnapshot.Parse(result.Snapshot().ToJson());
        });
        test("Merged static wrapper and array handlers call private generated members", () =>
        {
            var mod = Mod(f, host, "MergedDeep", """
                [Unique] private static int Increment(int n) => n+2;
                [WrapMethod("Sum")] public static int Wrap(int[] a,int i,Func<int[],int,int> next)=>Increment(next(a,i));
                [ModifyArray("Sum",typeof(int[]),ArrayAccess.Read)] public static int Add(int x)=>Increment(x);
                """);
            using var r = MixinRuntime.Load(host, mod);
            Equal(12, Call(r, "Sum", new[] { 5 }, 0));
        });
        test("Method wrappers conflict with Overwrite before any body is emitted", () =>
        {
            var mod = Mod(f, host, "ExclusiveDeep", """
                [Overwrite("Repeat")] public static int New(int n) => n;
                """);
            Reject("AM184", () => MixinWeaver.Weave(host, mod, inner));
        });
        test("Two constructor redirects conflict at exactly one newobj", () =>
        {
            const string code = """
                [Redirect("Two",typeof(Box),Constructors.Instance,Require=2,Ordinal=1)]
                public static Box New(int a,int b)=>new Box();
                """;
            var conflict = Mod(f, host, "CompetingFactory", code);
            var audit = MixinWeaver.Audit(new(host, [creation, conflict], []));
            Equal(AuditStatus.Blocked, audit.Status);
            Equal("AM134", audit.Findings.Single().Code);
            Equal(2, audit.Sites.Single(s => s.Conflict).Chain.Length);
        });
        test("A newobj wrapper can skip construction or delegate to a typed factory", () =>
        {
            var mod = Mod(f, host, "Factory", """
                [WrapOperation("Two",typeof(Box),Constructors.Instance,Require=2)]
                public static Box Wrap(int a,int b, Func<int,int,Box> next) => b == 2 ? new Box() : next(a,b);
                [Redirect("Two",typeof(Box),Constructors.Instance,Require=2)]
                public static Box Factory(int a,int b) => new Box { Value=a+b+10 };
                """);
            using var r = MixinRuntime.Load(host, mod);
            Equal(18, Call(r, "Two", 4));
            Equal(0, Call(r, "GetCount"));
        });
        test("Baseline rejects operation mismatches, array shape tampering and fabricated method wrapper offsets", () =>
        {
            var plan = MixinWeaver.Weave(host, outer, inner).Snapshot();
            var write = plan.Hooks.First(h => h.Point == HookKind.ModifyArray && h.Operation == At.ArrayWrite);
            var construction = plan.Hooks.First(h => h.Operation == At.NewObject);
            var wrap = plan.Hooks.First(h => h.Point == HookKind.WrapMethod);
            void Invalid(HookReport original, HookReport changed) =>
                Reject("AM160", () => PlanSnapshot.Parse((plan with { Hooks = plan.Hooks.Select(h => h == original ? changed : h).ToArray() }).ToJson()));
            Invalid(write, write with { Operation = At.ArrayRead });
            Invalid(write, write with { ArrayType = null });
            Invalid(write, write with { ArrayContext = false });
            Invalid(write, write with { ArrayType = "[Wrong]System.String[]" });
            Invalid(construction, construction with { CaptureReceiver = true });
            Invalid(construction, construction with { Operation = At.Invoke });
            Invalid(wrap, wrap with { Slice = new(0, 10) });
            Invalid(wrap, wrap with { Cancellable = true });
            Reject("AM160", () => PlanSnapshot.Parse((plan with { SchemaVersion = 6 }).ToJson()));
        });
        test("A change to an array expression still triggers a guarded review", () =>
        {
            var revision = f.Component("deep-revision", "DeepHost", Host.Replace("3 + a[Tap(i)]", "9 + a[Tap(i)]"));
            var saved = MixinWeaver.Weave(host, arrays).Snapshot();
            var report = MixinWeaver.Audit(new(revision, [arrays], []), saved);
            Equal(AuditStatus.Review, report.Status);
            Equal(true, report.Findings.Any(x => x.Code is "AM166" or "AM167"));
        });
        const string mixed = """
            [ModifyArray("Mixed",typeof(string[]),ArrayAccess.Read,Require=0)]
            public static string Run(string n) => n;
            """;
        test("Roslyn inserts a typed object[] conversion before joining two covariant sources", () =>
        {
            using var assembly = AssemblyDefinition.ReadAssembly(host);
            var body = assembly.MainModule.GetType("Model").Methods.Single(m => m.Name == "Mixed").Body;
            Equal(true, body.Variables.Any(v => v.VariableType.FullName == "System.Object[]") ||
                body.Instructions.Any(i => i.OpCode.Code == Code.Castclass && i.Operand is ArrayType));
            var result = MixinWeaver.Weave(host, Mod(f, host, "Converted", mixed));
            Equal(0, result.Hooks.Count);
        });
        test("An untyped IL join with distinct array producers blocks even an optional patch", () =>
        {
            // Keep the two raw vector types on the stack, without Roslyn's object[] conversion.
            using var assembly = AssemblyDefinition.ReadAssembly(host);
            var method = assembly.MainModule.GetType("Model").Methods.Single(m => m.Name == "Mixed");
            method.Body = new MethodBody(method);
            var il = method.Body.GetILProcessor();
            var right = il.Create(OpCodes.Ldarg_1);
            var join = il.Create(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Brfalse, right);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Br, join);
            il.Append(right);
            il.Append(join);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Castclass, assembly.MainModule.TypeSystem.String);
            il.Emit(OpCodes.Ret);
            using var bytes = new MemoryStream();
            assembly.Write(bytes);
            string changed = f.TemporaryFile("ambiguous.dll", bytes.ToArray());
            var sites = LocalInspection.Inspect(changed, "Model", "Mixed").Single().Sites;
            Equal(true, sites.Any(s => s.ArrayType == null && s.Diagnostic?.Contains("AM223") == true));
            Reject("AM223", () => MixinWeaver.Weave(changed, Mod(f, host, "Ambiguous", mixed)));
        });
        int nextId = 0;
        foreach (var (label, code, analyzer, decl) in new (string, string, string?, string)[]
        {
            ("optional method inputs", "AM220",null,"""[WrapMethod("Gone",Require=0,ParameterTypes=new[]{typeof(long)})] public static int Run(int n,Func<int,int> next)=>n;"""),
            ("optional new object return", "AM221",null,"""[Redirect("Repeat",typeof(Box),Constructors.Instance,Require=0)] public static object Run()=>new Box();"""),
            ("optional factory parameters", "AM221",null,"""[WrapOperation("Repeat",typeof(Box),Constructors.Instance,CallParameterTypes=new[]{typeof(int)},Require=0)] public static Box Run(Func<Box> next)=>next();"""),
            ("wrapper return", "AM220","ASA020","""[WrapMethod("Repeat")] public static long Run(int n,Func<int,long> next)=>next(n);"""),
            ("instance without self", "AM220","ASA020","""[WrapMethod("Virtual")] public static int Run(int n,Func<int,int> next)=>next(n);"""),
            ("incorrect delegate","AM220","ASA020","""[WrapMethod("Repeat")] public static int Run(int n,Func<long,int> next)=>1;"""),
            ("wrapper ref","AM220","ASA020","""[WrapMethod("Repeat")] public static int Run(ref int n,Func<int,int> next)=>1;"""),
            ("optional wrapper declaration","AM220","ASA020","""[WrapMethod("Gone",Require=0)] public static void Missing(){}"""),
            ("sliced wrapper","AM137","ASA020","""[Slice(From="Tap",FromOwner=typeof(Model))] [WrapMethod("Repeat")] public static int Run(int n,Func<int,int> next)=>1;"""),
            ("constructor wrapper","AM190","ASA013","""[WrapMethod(Constructors.Instance)] public static void Run(Model m,Action<Model> next){}"""),
            ("whole method local","AM210","ASA018","""[WrapMethod("Repeat")] public static int Run([LocalCapture(0)] int n,Func<int,int> next)=>1;"""),
            ("creation receiver","AM221","ASA022","""[ModifyArgs("Two",typeof(Box),Constructors.Instance,CaptureReceiver=true,Require=2)] public static void Run(Box b,ref int n,ref int x){}"""),
            ("value type construction","AM221","ASA022","""[ModifyArgs("Invalid",typeof(Pair),Constructors.Instance)] public static void Run(ref int n){}"""),
            ("newobj callee name","AM135","ASA005","""[Inject("Make",At.NewObject,Owner=typeof(Box),Member="Value")] public static void Run(){}"""),
            ("missing creation owner","AM135","ASA005","""[Inject("Make",At.NewObject)] public static void Run(){}"""),
            ("constructor ambiguity","AM131",null,"""[Inject("Make",At.NewObject,Owner=typeof(Box))] public static void Run(){}"""),
            ("creation result","AM139",null,"""[ModifyExpressionValue("Empty",typeof(Box),Constructors.Instance)] public static int Run(int n)=>n;"""),
            ("factory result","AM133",null,"""[Redirect("Empty",typeof(Box),Constructors.Instance)] public static object Run()=>new Box();"""),
            ("array ambiguity","AM131",null,"""[ModifyArray("Nested",typeof(int[]),ArrayAccess.Read)] public static int Run(int n)=>n;"""),
            ("non-vector array","AM222","ASA021","""[ModifyArray("Nested",typeof(int[,]),ArrayAccess.Read)] public static int Run(int n)=>n;"""),
            ("missing vector owner","AM135","ASA005","""[Inject("Store", At.ArrayWrite)] public static void Run(){}"""),
            ("array named member","AM135","ASA005","""[Inject("Store",At.ArrayRead,Owner=typeof(int[]),Member="X")] public static void Run(){}"""),
            ("wrong value type","AM222","ASA021","""[ModifyArray("Sum",typeof(int[]),ArrayAccess.Read)] public static long Run(long x)=>x;"""),
            ("wrong array input","AM222","ASA021","""[ModifyArray("Sum",typeof(int[]),ArrayAccess.Read)] public static int Run(string[] a,int i,int x)=>x;"""),
            ("wrong index","AM222","ASA021","""[ModifyArray("Sum",typeof(int[]),ArrayAccess.Read)] public static int Run(int[] a,long i,int x)=>x;"""),
            ("invalid access","AM222","ASA021","""[ModifyArray("Sum",typeof(int[]),(ArrayAccess)2)] public static int Run(int x)=>x;"""),
            ("element byref","AM222","ASA021","""[ModifyArray("Sum",typeof(int[]),ArrayAccess.Read)] public static int Run(ref int x)=>x;"""),
            ("wrong access","AM131",null,"""[ModifyArray("Sum",typeof(int[]),ArrayAccess.Write)] public static int Run(int n)=>n;"""),
            ("address-only access","AM131",null,"""[ModifyArray("Ref",typeof(int[]),ArrayAccess.Read)] public static int Run(int n)=>n;"""),
            ("optional array signature","AM222","ASA021","""[ModifyArray("Gone",typeof(int[]),ArrayAccess.Read,Require=0)] public static void Run(){}"""),
            ("synchronized method","AM220",null,"""[WrapMethod("Sync")] public static int Run(int n,Func<int,int> next)=>next(n);""")
        })
        {
            test("Preflight rejects " + label, () => Reject(code, () => MixinWeaver.Weave(host, Mod(f, host, "DeepInvalid" + nextId++, decl))));
            if (analyzer != null) test("Roslyn rejects " + label, () => f.Analyzer(analyzer, decl, hostPath: host));
        }
    }
}
