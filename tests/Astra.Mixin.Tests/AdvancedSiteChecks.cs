using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class AdvancedSiteChecks
{
    private const string Host = """
        using System;
        public interface IRate { int Score(int n, int factor); }
        public class Rate : IRate
        {
            public int Bias = 2;
            public virtual int Score(int n, int factor)
            {
                Model.Trace += "C";
                if (n < 0) throw new InvalidOperationException();
                return n * factor + Bias;
            }
            public int Score(string label, int n) => n + label.Length;
            public int Read() => Bias;
            public void Store(int n) { Model.Trace += "S"; Bias = n; }
        }
        public sealed class Special : Rate
        {
            public override int Score(int n, int factor) => 100 + base.Score(n, factor);
        }
        public class Model : Rate
        {
            public static string Trace = "";
            public static int Total;
            public int Count;
            public volatile int Shared;
            public static string Log() => Trace;
            public static Rate Make() { Trace += "M"; return new Special(); }
            public static int Arg(int n) { Trace += "A"; return n; }
            public static int Work(int n) => 7 + Make().Score(Arg(n), 3);
            public static int Mixed(int n) => Make().Score("abc", n);
            public static int Both(int n) { var r = Make(); return r.Score(n, 3) + r.Score("abc", n); }
            public static int Interface(int n) { IRate r = Make(); return r.Score(n, 2); }
            public override int Score(int n, int factor) => 1000 + base.Score(n, factor);
            public int Direct(int n) => 5 + base.Score(n, 3);
            public static int NoArgs(int n) => n + Make().Read();
            public static int Store(int n) { var r = Make(); r.Store(n); return r.Bias; }
            public int Fields(int n) { Count = n; Total = Count + 1; return Total; }
            public int Volatile(int n) => Shared;
            public static int NullField(int n)
            {
                Rate r = n == 0 ? null : Make();
                try { return n + r.Bias; }
                catch (NullReferenceException) { Trace += "N"; return -1; }
            }
            public static int Guard(int n)
            {
                Rate r = n == 0 ? null : Make();
                try { return 9 + r.Score(Arg(n), 3); }
                catch (NullReferenceException) { Trace += "N"; return -1; }
                catch (InvalidOperationException) { Trace += "E"; return -2; }
                finally { Trace += "F"; }
            }
            public static int Double(int n) => n * 2;
            public static void Open() { Trace += "["; }
            public static void Close() { Trace += "]"; }
            public static int Batch(int n)
            {
                int x = Double(n);
                Open();
                x += Double(n + 5);
                x += Double(n + 5);
                Close();
                return x + Double(n + 5);
            }
            public static int Branch(int n) => 8 + Double(n == 0 ? 1 : 4);
            public static int Range(int n) { Total = n; return Double(n) + Total + Double(n); }
            public static int Unsupported(int n) => n.ToString().Length;
        }
        """;

    private const string Observe = """
        [Inject("Work", At.Invoke, Owner=typeof(Rate), Member="Score")]
        public static void Before(int n) => Model.Trace += "B" + n;
        [Inject("Work", At.Invoke, Owner=typeof(Rate), Member="Score", Shift=Shift.After)]
        public static void After() => Model.Trace += "D";
        """;
    private const string Fields = """
        [Inject("Fields", At.Field, Owner=typeof(Model), Member="Count", Access=FieldAccess.Write, CaptureInstance=true)]
        public static void Before(Model self, int n) => Model.Trace += "b" + self.Count + n;
        [Inject("Fields", At.Field, Owner=typeof(Model), Member="Count", Access=FieldAccess.Write,
            Shift=Shift.After, CaptureInstance=true)]
        public static void After(Model self) => Model.Trace += "a" + self.Count;
        [Inject("Fields", At.Field, Owner=typeof(Model), Member="Count", Shift=Shift.After)]
        public static void Read() => Model.Trace += "r";
        [Inject("Fields", At.Field, Owner=typeof(Model), Member="Total", Access=FieldAccess.Write)]
        public static void Write() => Model.Trace += "w";
        [Inject("Fields", At.Field, Owner=typeof(Model), Member="Total", Shift=Shift.After)]
        public static void Loaded() { Model.Trace += "l"; Model.Total = 99; }
        """;
    private const string Modify = """
        [ModifyArg("Work", typeof(Rate), "Score", 1, CaptureReceiver=true)]
        public static int Change(Rate r, int n, int factor) { Model.Trace += "P"; return n + factor + r.Bias; }
        """;
    private const string Redirect = """
        [Redirect("Work", typeof(Rate), "Score")]
        public static int Replace(Rate r, int n, int k) { Model.Trace += "R"; return n + k + r.Bias; }
        """;
    private const string Slice = """
        [Slice(FromOwner=typeof(Model), From="Open", ToOwner=typeof(Model), To="Close")]
        """;
    private const string Limited = """
        [ModifyArg("Batch", typeof(Model), "Double", Require=2, Ordinal=1)]
        public static int Select(int n) => n + 10;
        """;
    private const string Branch = """
        [Inject("Branch", At.Invoke, Owner=typeof(Model), Member="Double")]
        public static void Before() => Model.Trace += "B";
        [Inject("Branch", At.Invoke, Owner=typeof(Model), Member="Double", Shift=Shift.After)]
        public static void After() => Model.Trace += "A";
        """;

    private sealed class World(Fixture f)
    {
        private readonly string _host = f.Component("sites", "Flow", Host);
        private int _index;

        public WeaveResult Plan(params string[] pieces) => MixinWeaver.Weave(_host, pieces.Select(code =>
            f.Component("sites", "SiteMod" + _index++, "using System; using Astra.Mixin;\n" +
                "[Mixin(typeof(Model))] public static class P {\n" + code + "\n}", _host)).ToArray());

        public void Expect(string method, int n, int expected, string trace, params string[] pieces)
        {
            using var runtime = new MixinRuntime(Plan(pieces));
            var value = Fixture.Call(runtime, method, n);
            var log = Fixture.Call(runtime, "Log");
            if (!Equals(value, expected) || !Equals(log, trace))
                throw new Exception($"Expected {expected}/{trace}, got {value}/{log}");
        }

        public void Reject(string code, params string[] pieces)
        {
            try { Plan(pieces); }
            catch (MixinException e) when (e.Code == code) { return; }
            throw new Exception($"Expected {code}");
        }
    }

    public static WeaveResult ForVerification(Fixture f) => new World(f).Plan(Observe, Modify, Redirect, Fields, Branch,
        Slice + "\n" + Limited, Observe.Replace("Work", "Guard"), Redirect.Replace("Work", "Guard"),
        Modify.Replace("Work", "Direct"), NullField, Overload);

    private const string Overload = """
        [Inject("Both", At.Invoke, Owner=typeof(Rate), Member="Score",
            CallParameterTypes=new[]{typeof(string), typeof(int)})]
        public static void Second() => Model.Trace += "X";
        """;

    private const string NullField = """
        [Inject("NullField", At.Field, Owner=typeof(Rate), Member="Bias")]
        public static void Before() => Model.Trace += "B";
        [Inject("NullField", At.Field, Owner=typeof(Rate), Member="Bias", Shift=Shift.After)]
        public static void After() => Model.Trace += "A";
        """;

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var w = new World(f);
        string selected = Slice + "\n" + Limited;
        test("Invoke observers preserve receiver, argument evaluation and virtual dispatch", () =>
            w.Expect("Work", 4, 121, "MAB4CD", Observe));
        test("Call arguments include receiver and full argument context", () =>
            w.Expect("Work", 4, 145, "MAPC", Modify));
        test("Instance redirect passes the real receiver and original arguments", () =>
            w.Expect("Work", 4, 16, "MAR", Redirect));
        test("Observers, argument transforms and redirect form one ordered operation", () =>
            w.Expect("Work", 4, 22, "MAB4PRD", Observe, Modify, Redirect));
        test("Instance and static field reads/writes preserve the loaded value", () =>
            w.Expect("Fields", 4, 5, "b04a4rwl", Fields));
        test("Invoke Before stays on both sides of a branch join", () =>
        {
            w.Expect("Branch", 0, 10, "BA", Branch);
            w.Expect("Branch", 1, 16, "BA", Branch);
        });
        test("After skips failed operations and preserves exception handling", () =>
            w.Expect("Guard", -1, -2, "MAB-1CEF", Observe.Replace("Work", "Guard")));
        test("Redirect preserves callvirt null checks and evaluation order", () =>
            w.Expect("Guard", 0, -1, "AB0NF", Observe.Replace("Work", "Guard"), Redirect.Replace("Work", "Guard")));
        test("Instance redirect with no explicit arguments", () =>
            w.Expect("NoArgs", 4, 10, "M", """
                [Redirect("NoArgs", typeof(Rate), "Read")] public static int Read(Rate r) => r.Bias * 3;
                """));
        test("Instance redirect returning void", () =>
            w.Expect("Store", 4, 8, "M", """
                [Redirect("Store", typeof(Rate), "Store")] public static void Store(Rate r, int n) => r.Bias = n * 2;
                """));
        test("Interface receiver binds to the declared interface", () =>
            w.Expect("Interface", 4, 8, "M", """
                [Redirect("Interface", typeof(IRate), "Score")] public static int Apply(IRate r, int n, int k) => n * k;
                """));
        test("ModifyArg on base call preserves nonvirtual dispatch", () =>
            w.Expect("Direct", 4, 43, "PC", Modify.Replace("Work", "Direct")));
        test("Inferred index and overloaded callee use exact signature", () =>
            w.Expect("Mixed", 4, 11, "M", """
                [ModifyArg("Mixed", typeof(Rate), "Score", CallParameterTypes=new[]{typeof(string),typeof(int)})]
                public static int Change(int n) => n * 2;
                """));
        test("Slice constrains Require before Ordinal", () =>
            w.Expect("Batch", 1, 58, "[]", selected));
        test("Slice on a constant excludes identical values outside the window", () =>
            w.Expect("Batch", 1, 42, "[]", Slice + "\n" + """
                [ModifyConstant("Batch", 5, Require=2)] public static int Add(int n) => n + 1;
                """));
        test("Field boundaries select only the first interior call", () =>
            w.Expect("Range", 3, 12, "", """
                [Slice(FromOwner=typeof(Model), From="Total", FromKind=At.Field, FromAccess=FieldAccess.Write,
                       ToOwner=typeof(Model), To="Total", ToKind=At.Field)]
                [Redirect("Range", typeof(Model), "Double")] public static int Single(int n) => n;
                """));
        test("Before and After can use a slice with a repeated anchor", () =>
            w.Expect("Batch", 1, 38, "[X]", """
                [Slice(FromOwner=typeof(Model), From="Double", FromOrdinal=1, FromShift=Shift.After,
                       ToOwner=typeof(Model), To="Close", ToShift=Shift.Before)]
                [Inject("Batch", At.Invoke, Owner=typeof(Model), Member="Double", Shift=Shift.After)]
                public static void Add() => Model.Trace += "X";
                """));

        test("A failed field read runs Before but no After", () => w.Expect("NullField", 0, -1, "BN", NullField));
        test("Modifiers see earlier edits to other arguments", () =>
            w.Expect("Work", 4, 159, "MAIPC", Modify, """
                [ModifyArg("Work", typeof(Rate), "Score", 0, Order=-1)]
                public static int Plus(int n) { Model.Trace += "I"; return n + 1; }
                """));
        test("Only the selected argument plus receiver can be captured", () =>
            w.Expect("Mixed", 4, 9, "M", """
                [ModifyArg("Mixed", typeof(Rate), "Score", 1, CaptureReceiver=true)]
                public static int Plus(Rate r, int n) => n + r.Bias;
                """));
        test("One-sided slice retains the final call", () =>
            w.Expect("Batch", 1, 32, "[]", """
                [Slice(FromOwner=typeof(Model), From="Close")]
                [Redirect("Batch", typeof(Model), "Double")]
                public static int Single(int n) => n;
                """));
        test("A single instruction slice includes both its boundaries", () =>
            w.Expect("Batch", 1, 37, "[]", """
                [Slice(FromOwner=typeof(Model), From="Double", FromOrdinal=0,
                       ToOwner=typeof(Model), To="Double", ToOrdinal=0)]
                [Redirect("Batch", typeof(Model), "Double")]
                public static int Single(int n) => n;
                """));
        test("Plan records member, direction, physical offsets and inferred argument", () =>
        {
            var plan = w.Plan(Fields, selected);
            var edit = plan.Hooks.Single(h => h.Point == HookKind.ModifyArg);
            var read = plan.Hooks.Single(h => h.Handler.Contains("::Loaded("));
            if (edit.ArgumentIndex != 0 || edit.Slice == null || edit.Offsets.Single() < edit.Slice.StartOffset ||
                edit.Offsets.Single() > edit.Slice.EndOffset || !edit.Members.Single().Contains("::Double(") ||
                read.Access != FieldAccess.Read || read.Shift != Shift.After || !read.Members.Single().Contains("::Total"))
                throw new Exception("Incomplete site metadata");
        });
        test("Ambiguous inferred argument refused", () =>
            w.Reject("AM133", Modify.Replace("\"Score\", 1,", "\"Score\",")));
        test("Explicit negative argument index refused", () =>
            w.Reject("AM133", Modify.Replace("\"Score\", 1,", "\"Score\", -1,")));
        test("Wrong receiver on instance redirect rejected", () =>
            w.Reject("AM133", Redirect.Replace("Rate r", "Special r")));
        test("Wrong full argument order rejected", () =>
            w.Reject("AM133", """
                [ModifyArg("Mixed", typeof(Rate), "Score", 1)]
                public static int Change(int n, string label) => n;
                """));
        test("Static calls have no receiver to capture", () =>
            w.Reject("AM133", selected.Replace("Ordinal=1", "Ordinal=1, CaptureReceiver=true")));
        test("Instance redirects remain exclusive", () => w.Reject("AM134", Redirect, Redirect));
        test("Require guards slice-local counts", () => w.Reject("AM131", selected.Replace("Require=2", "Require=4")));
        test("Slice rejects duplicate endpoints without ordinal", () =>
            w.Reject("AM137", selected.Replace("\"Open\"", "\"Double\"")));
        test("Slice rejects reversed boundaries", () =>
            w.Reject("AM137", selected.Replace("From=\"Open\"", "From=\"Close\"").Replace("To=\"Close\"", "To=\"Open\"")));
        test("Slice rejects missing boundary", () => w.Reject("AM137", selected.Replace("Open", "Gone")));
        test("Slice rejects an empty shifted window", () =>
            w.Reject("AM137", selected.Replace("From=\"Open\"", "From=\"Close\", FromShift=Shift.After")));
        test("A slice cannot silently filter a whole-method handler", () =>
            w.Reject("AM137", Slice + "\n" + """
                [ModifyReturnValue("Work")] public static int Change(int n) => n;
                """));
        test("Invalid shift refused", () => w.Reject("AM135", Observe.Replace("Shift.After", "(Shift)9")));
        test("Observer refuses missing declaring type", () =>
            w.Reject("AM135", Observe.Replace("Owner=typeof(Rate), ", "")));
        test("Observer cannot cancel an unfinished expression", () =>
            w.Reject("AM136", Observe.Replace("At.Invoke,", "At.Invoke, Cancellable=true,")));
        test("By-reference observer arguments refused", () =>
            w.Reject("AM136", Observe.Replace("Before(int n)", "Before(ref int n)")));
        test("An Invoke selector cannot specify field access", () =>
            w.Reject("AM135", Observe.Replace("Shift=Shift.After", "Access=FieldAccess.Read")));
        test("Field observation rejects invalid access enum", () =>
            w.Reject("AM135", NullField.Replace("At.Field,", "At.Field, Access=(FieldAccess)8,")));
        test("Prefixed volatile field reads are rejected", () =>
            w.Reject("AM132", """
                [Inject("Volatile", At.Field, Owner=typeof(Model), Member="Shared")]
                public static void Observe() {}
                """));
        test("Constrained or value-type receivers are rejected", () =>
            w.Reject("AM132", """
                [Inject("Unsupported", At.Invoke, Owner=typeof(int), Member="ToString")]
                public static void Observe() {}
                """));
        test("Analyzer accepts valid site observers", () =>
            f.Analyzer(null, """
                [Inject("Cost", At.Invoke, Owner=typeof(Model), Member="Scale")]
                public static void Start(int n) {}
                [Inject("Instance", At.Field, Owner=typeof(Model), Member="Offset", CaptureInstance=true)]
                public static void Field(Model self) {}
                """));
        test("Analyzer catches a missing member name", () =>
            f.Analyzer("ASA005", """
                [Inject("Cost", At.Invoke, Owner=typeof(Model))] public static void Observe() {}
                """));
        test("Analyzer catches a cancellable observer", () =>
            f.Analyzer("ASA006", """
                [Inject("Cost", At.Invoke, Owner=typeof(Model), Member="Scale", Cancellable=true)]
                public static void Observe() {}
                """));

        test("Invoke signature selects just the string overload", () =>
            w.Expect("Both", 4, 121, "MCX", Overload));
        test("An end-only slice can anchor on an exact call overload", () =>
            w.Expect("Both", 4, 16, "MR", """
                [Slice(ToOwner=typeof(Rate), To="Score", ToParameterTypes=new[]{typeof(string),typeof(int)},
                       ToShift=Shift.Before)]
                [Redirect("Both", typeof(Rate), "Score")]
                public static int First(Rate r, int n, int k) { Model.Trace+="R"; return r.Bias+n+k; }
                """));
        test("Observer Order is applied within each shift", () =>
            w.Expect("Work", 4, 121, "MA1B4CD2", Observe, """
                [Inject("Work", At.Invoke, Owner=typeof(Rate), Member="Score", Order=-3)]
                public static void First() => Model.Trace += "1";
                [Inject("Work", At.Invoke, Owner=typeof(Rate), Member="Score", Order=3, Shift=Shift.After)]
                public static void Last() => Model.Trace += "2";
                """));
        test("Selector options on Head cannot be silently ignored", () =>
            w.Reject("AM135", """
                [Inject("Work", At.Head, Shift=Shift.After)]
                public static void Invalid(CallbackInfo<int> ci) {}
                """));
        test("Site observer rejects callback payload", () =>
            w.Reject("AM136", """
                [Inject("Work", At.Invoke, Owner=typeof(Rate), Member="Score")]
                public static void Invalid(CallbackInfo<int> ci) {}
                """));
        test("Slice count error provides member and original offsets", () =>
        {
            try { w.Plan(selected.Replace("Require=2", "Require=5")); }
            catch (MixinException e) when (e.Code == "AM131" && e.Message.Contains("Model::Double") &&
                                          e.Message.Contains("slice IL_") && e.Message.Contains("First matches: IL_"))
            {
                return;
            }
            throw new Exception("Missing slice diagnostic");
        });
    }
}
