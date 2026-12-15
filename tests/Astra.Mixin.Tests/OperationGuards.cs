using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static partial class OperationChecks
{
    private const string ConditionChain = """
        [ModifyArg("Deliver", typeof(Rate), "Save", 0)]
        public static int Increment(int n) { Model.Trace += "P"; return n + 1; }
        [WrapWithCondition("Deliver", typeof(Rate), "Save", Order = 2)]
        public static bool Check(Rate r, int n) { Model.Trace += "B"; return n != 3; }
        [WrapWithCondition("Deliver", typeof(Rate), "Save", Order = 1)]
        public static bool Positive(Rate r, int n) {
            Model.Trace += "G";
            if (n == 10) throw new InvalidOperationException();
            return n > 0;
        }
        [WrapOperation("Deliver", typeof(Rate), "Save")]
        public static void Wrapper(Rate r, int n, Action<Rate, int> next) { Model.Trace += "W"; next(r,n+2); }
        [Redirect("Deliver", typeof(Rate), "Save")]
        public static void Override(Rate r, int n) { Model.Trace += "R"; r.Save(n); }
        [Inject("Deliver", At.Invoke, Owner=typeof(Rate), Member="Save", Shift=Shift.After)]
        public static void After() { Model.Trace += "D"; }
        """;

    private const string MoveReceiver = """
        [ModifyReceiver("Deliver", typeof(Rate), "Save")]
        public static Rate Select(Rate r, int value) {
            Model.Trace += "T";
            return value == 7 ? null : Model.Destination;
        }
        """;
    private const string RewardCondition = """
        [WrapWithCondition("Reward", typeof(Model), "Give", StringArg = "apple")]
        public static bool CanGive(string id, int n) => n > 1;
        """;
    private const string FieldCondition = """
        [WrapWithCondition("Assign", typeof(Rate), "Bias", FieldAccess.Write)]
        public static bool Keep(Rate r, int n) { Model.Trace += "G"; return n > 0; }
        [WrapWithCondition("Fields", typeof(Model), "Field", FieldAccess.Write)]
        public static bool Test(int n) => n != 1;
        """;
    private const string FieldReceiver = """
        [ModifyReceiver("Assign", typeof(Rate), "Bias", FieldAccess.Write)]
        public static Rate Update(Rate original, int n) => Model.Destination;
        [ModifyReceiver("Assign", typeof(Rate), "Bias", FieldAccess.Read)]
        public static Rate Read(Rate original) => Model.Destination;
        """;

    private static void Conditions(World w, Fixture f, Action<string, Action> test)
    {
        test("A false condition skips one keyed void call and retains arguments and subsequent work", () =>
            w.Expect("Reward", 1, 1, "AApear]", RewardCondition));
        test("A true condition preserves the call and the next product", () =>
            w.Expect("Reward", 2, 4, "AappleApear]", RewardCondition));
        test("A no-argument static condition consumes no unrelated operands", () =>
            w.Expect("NoArgs", 4, 15, "", """
                [WrapWithCondition("NoArgs", typeof(Model), "Open")] public static bool Allow() => false;
                """));
        test("Receiver, argument, gates, wrapper, redirect and After compose in order", () =>
            w.Expect("Deliver", 4, 207, "MATPGBWRVDSF", ConditionChain, MoveReceiver));
        test("The first false condition stops later conditions and the wrapped operation", () =>
            w.Expect("Deliver", -1, 202, "MATPGDSF", MoveReceiver, ConditionChain));
        test("A later condition sees the modified argument and can veto", () =>
            w.Expect("Deliver", 2, 202, "MAPGBDSF", ConditionChain));
        test("Exceptions inside a condition follow the original catch and finally boundaries", () =>
            w.Expect("Deliver", 9, -2, "MAPGEF", ConditionChain));
        test("A null receiver still evaluates inputs once before throwing", () =>
            w.Expect("Deliver", 0, -1, "ANF", ConditionChain, MoveReceiver));
        test("A null replacement receiver fails before later handlers", () =>
            w.Expect("Deliver", 7, -1, "MATNF", ConditionChain, MoveReceiver));
        test("A replacement preserves virtual dispatch and a pending outer value", () =>
            w.Expect("Work", 4, 21, "MAC", """
                [ModifyReceiver("Work", typeof(Rate), "Apply")] public static Rate Base(Rate r) => new Rate();
                """));
        test("Conditional instance and static field writes", () =>
        {
            w.Expect("Assign", -3, 12, "MAG", FieldCondition);
            w.Expect("Assign", 4, 14, "MAG", FieldCondition);
            w.Expect("Fields", 1, 0, "", FieldCondition);
            w.Expect("Fields", 5, 10, "", FieldCondition);
        });
        test("Both field access directions support a replacement receiver", () =>
        {
            w.Expect("Assign", 8, 18, "MAG", FieldCondition, FieldReceiver);
            w.Expect("Assign", -1, 12, "MAG", FieldReceiver, FieldCondition);
        });
        test("Conditions and receiver transforms have stable ordered plans", () =>
        {
            var inputs = new[] { w.Plugin(MoveReceiver), w.Plugin(ConditionChain), w.Plugin(RewardCondition),
                w.Plugin(FieldReceiver), w.Plugin(FieldCondition) };
            var first = MixinWeaver.Weave(w.Path, inputs);
            var second = MixinWeaver.Weave(w.Path, inputs.Reverse().ToArray());
            var plan = PlanSnapshot.Parse(first.Snapshot().ToJson());
            if (first.Host.Sha256 != second.Host.Sha256 || second.Snapshot().CompareTo(plan).Status != AuditStatus.Ready)
                throw new Exception("Unstable condition plan");
            var site = MixinWeaver.Audit(new(w.Path, inputs, [])).Sites.Single(s => s.Chain.Length == 7);
            if (!site.Chain.Select(p => p.Point).SequenceEqual([HookKind.ModifyReceiver, HookKind.ModifyArg,
                HookKind.WrapWithCondition, HookKind.WrapWithCondition, HookKind.WrapOperation, HookKind.Redirect, HookKind.Invoke]))
                throw new Exception("Wrong audit order");
        });
        test("The analyzer accepts typed field and call operations", () =>
            f.Analyzer(null, string.Join("\n", ConditionChain, MoveReceiver, RewardCondition, FieldCondition, FieldReceiver), hostPath: w.Path));
        void RejectOperation(string name, string code, string diagnostic, string declaration) =>
            test(name, () => { w.Reject(code, declaration); f.Analyzer(diagnostic, declaration, hostPath: w.Path); });
        RejectOperation("A condition cannot drop a returned value", "AM215", "ASA041",
            """[WrapWithCondition("Work",typeof(Rate),"Apply")] public static bool Gate(Rate r,int n,int k) => false;""");
        RejectOperation("A condition cannot omit the receiver", "AM215", "ASA041",
            """[WrapWithCondition("Deliver",typeof(Rate),"Save")] public static bool Gate(int n) => false;""");
        RejectOperation("A condition cannot replace a field read", "AM215", "ASA041",
            """[WrapWithCondition("Assign",typeof(Rate),"Bias",FieldAccess.Read)] public static bool Gate(Rate r) => false;""");
        RejectOperation("An optional missing condition still has a boolean result", "AM215", "ASA041",
            """[WrapWithCondition("Absent",typeof(Rate),"Save",Require=0)] public static int Gate(Rate r,int n) => n;""");
        RejectOperation("A static field cannot have a receiver", "AM216", "ASA042",
            """[ModifyReceiver("Fields",typeof(Model),"Field",FieldAccess.Read,Allow=2)] public static Model Move(Model m) => m;""");
        RejectOperation("A receiver transform cannot change its static type", "AM216", "ASA042",
            """[ModifyReceiver("Work",typeof(Rate),"Apply")] public static Special Move(Rate r) => new Special();""");
        test("A base call is not silently changed into a virtual dispatch", () => w.Reject("AM216", """
            [ModifyReceiver("BaseCall",typeof(Rate),"Apply")] public static Rate Move(Rate r) => r;
            """));
        test("A protected base call retains its derived receiver", () => w.Reject("AM215", """
            [WrapWithCondition("Pay",typeof(Rate),"Charge")] public static bool Gate(Rate r, int n) => false;
            """));
        test("A protected field cannot be moved to a base instance", () => w.Reject("AM216", """
            [ModifyReceiver("Pay",typeof(Rate),"Fee",FieldAccess.Read)] public static Rate Move(Rate r) => new Rate();
            """));
    }
}
