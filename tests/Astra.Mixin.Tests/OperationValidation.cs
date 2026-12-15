using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static partial class OperationChecks
{
    private static void Validate(World w, Fixture f, Action<string, Action> test)
    {
        test("Wrapper rejects a mismatched delegate", () => w.Reject("AM138", """
            [WrapOperation("Static",typeof(Model),"Twice")]
            public static int Bad(int n, Func<long,int> next) => next(n);
            """));
        test("Wrapper requires a continuation", () => w.Reject("AM138", """
            [WrapOperation("Static",typeof(Model),"Twice")]
            public static int Bad(int n) => n;
            """));
        test("Wrapper rejects receiver omission", () => w.Reject("AM138", """
            [WrapOperation("Work",typeof(Rate),"Apply")]
            public static int Bad(int n, int k, Func<int,int,int> next) => next(n,k);
            """));
        test("Wrapper rejects ref continuation", () => w.Reject("AM138", """
            [WrapOperation("Static",typeof(Model),"Twice")]
            public static int Bad(int n, ref Func<int,int> next) => next(n);
            """));
        test("Wrapper rejects a custom delegate even with a matching Invoke", () => w.Reject("AM138", """
            public delegate int Custom(int n);
            [WrapOperation("Static",typeof(Model),"Twice")]
            public static int Bad(int n, Custom next) => next(n);
            """));
        test("Direct base dispatch cannot silently become virtual", () =>
            w.Reject("AM138", Inner.Replace("Work", "BaseCall")));
        test("Wrapping does not hide conflicting redirects", () =>
            w.Reject("AM134", Outer, Redirect, Inner, Redirect));
        test("Value transform rejects a void call", () => w.Reject("AM139", """
            [ModifyExpressionValue("NoArgs", typeof(Model), "Open")]
            public static int Nope(int x) => x;
            """));
        test("Expression transform requires exact return type", () => w.Reject("AM139", """
            [ModifyExpressionValue("Static", typeof(Model), "Twice")]
            public static long Nope(int x) => x;
            """));
        test("Field selector rejects call parameter filters", () => w.Reject("AM135",
            Field.Replace("Kind=At.Field", "Kind=At.Field, CallParameterTypes=new Type[0]")));
        test("Expression selector rejects Head", () => w.Reject("AM135", Field.Replace("At.Field", "At.Head")));
        test("Invalid local index fails before weaving", () =>
            w.Reject("AM139", Store.Replace("0, LocalAccess", "99, LocalAccess")));
        test("Invalid local access does not default to Store", () =>
            w.Reject("AM139", Store.Replace("LocalAccess.Store", "(LocalAccess)9")));
        test("Local access checks candidate count before ordinal", () =>
            w.Reject("AM131", Load.Replace("Require=2", "Require=1")));
        test("Local transform must match the original slot type", () =>
            w.Reject("AM139", Store.Replace("int Set(int", "long Set(long")));
        test("Analyzer accepts typed wrappers, expressions and local transforms", () =>
            f.Analyzer(null, Static + "\n" + Field + "\n" + Store, hostPath: w.Path));
        test("Analyzer accepts non-generic Action", () => f.Analyzer(null, NoArgs, hostPath: w.Path));
        test("Analyzer detects wrong continuation shape", () =>
            f.Analyzer("ASA007", Static.Replace("Func<int,int>", "Func<long,int>")));
        test("Analyzer detects missing Action", () => f.Analyzer("ASA007", """
            [WrapOperation("Touch",typeof(Model),"Touch")]
            public static void Bad(int n) {}
            """));
        test("Analyzer detects a mismatched expression result", () =>
            f.Analyzer("ASA008", Field.Replace("typeof(Rate)", "typeof(Model)").Replace("int Read", "long Read")));
        test("Analyzer detects local by-ref input", () =>
            f.Analyzer("ASA008", Store.Replace("Set(int", "Set(ref int")));
        test("Analyzer detects an invalid local slot", () =>
            f.Analyzer("ASA005", Store.Replace("0, LocalAccess", "-1, LocalAccess")));
        test("Analyzer catches invalid wrapper ordinal", () =>
            f.Analyzer("ASA005", Static.Replace("\"Twice\")", "\"Twice\", Ordinal=1)")));
    }
}
