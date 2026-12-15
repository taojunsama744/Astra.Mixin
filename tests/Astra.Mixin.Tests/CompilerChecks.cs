using Astra.Mixin.Analyzers;
using Astra.Mixin.Generator;
using Astra.Mixin.Weaver;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;

namespace Astra.Mixin.Tests;

internal static class CompilerChecks
{
    public static void Register(Fixture f, Action<string, Action> test)
    {
        int sequence = 0;
        string Plugin(string body, string target = "Model") =>
            $$"""
            using System;
            using Astra.Mixin;
            [Mixin(typeof({{target}}))]
            public class Check
            {
                {{body}}
            }
            """;

        void Pair(string label, string rule, string code, string declaration, string? other = null, string target = "Model")
        {
            string source = Plugin(declaration, target);
            test("Compiler and weaver agree on " + label, () =>
            {
                f.AnalyzeSource(rule, source, other);
                var host = other ?? f.Host;
                var plugin = f.Component("binding", "Incorrect" + (++sequence), source, host);
                try { MixinWeaver.Weave(host, plugin); }
                catch (MixinException error) when (error.Code == code) { return; }
                throw new Exception("Expected " + code);
            });
        }

        const string change = "public static int Change(int n) => n;";
        const string valid = """[ModifyReturnValue("Compute")] public static int More(int n) => n + 1;""";
        Pair("missing method", "ASA034", "AM120", valid.Replace("Compute", "Missing"));
        Pair("wrong parameter filter", "ASA034", "AM120", valid.Replace("Compute\"", "Compute\",ParameterTypes=new[]{typeof(string)}"));
        Pair("second target", "ASA034", "AM120", """[AlsoTarget("Nonexistent")] """ + valid);
        Pair("partial ModifyReturnValue inputs", "ASA004", "AM128",
            """[ModifyReturnValue("Scale")] public static int Bad(int price, int n) => price;""");
        Pair("ref ModifyReturnValue input", "ASA004", "AM128",
            """[ModifyReturnValue("Compute")] public static int Bad(int price, ref int n) => price;""");
        Pair("wrong ModifyReturnValue input type", "ASA004", "AM128",
            """[ModifyReturnValue("Text")] public static string Bad(string value, int n) => value;""");
        Pair("extra ModifyReturnValue input", "ASA004", "AM128",
            """[ModifyReturnValue("GetCount")] public static int Bad(int value, int n) => value;""");
        Pair("required instruction target", "ASA034", "AM120", """[ModifyConstant("Missing", 1)] """ + change);
        Pair("missing required operation host", "ASA034", "AM120", """[ModifyArg("Absent", typeof(Model), "Scale", 0)] """ + change);
        Pair("reference parameter", "ASA039", "AM121", valid.Replace("Compute", "Take"));
        Pair("ambiguous target", "ASA003", "AM120", valid.Replace("Compute", "Pick"));
        Pair("ambiguous argument inference", "ASA037", "AM133", """[ModifyArg("Cost", typeof(Model), "Scale")] """ + change);
        Pair("negative index", "ASA037", "AM133", """[ModifyArg("Cost", typeof(Model), "Scale", -1)] """ + change);
        Pair("out of bounds", "ASA037", "AM133", """[ModifyArg("Cost", typeof(Model), "Scale", 2)] """ + change);
        Pair("wrong input", "ASA037", "AM133", """[ModifyArg("Cost", typeof(Model), "Scale", 1)] public static int X(string n) => 1;""");
        Pair("void transform", "ASA037", "AM133", """[ModifyArg("Cost", typeof(Model), "Scale", 1)] public static void X(int n) {}""");
        Pair("private transform", "ASA037", "AM130", """[ModifyArg("Cost", typeof(Model), "Scale", 1)] private static int X(int n) => n;""");
        Pair("static call receiver", "ASA037", "AM133",
            """[ModifyArg("Cost", typeof(Model), "Scale", 0, CaptureReceiver=true)] public static int X(Model m, int n) => n;""");
        Pair("wrong call parameter filter", "ASA037", "AM131",
            """[ModifyArg("Cost", typeof(Model), "Scale", 1, CallParameterTypes = new[] { typeof(string) })] """ + change);
        Pair("redirect missing argument", "ASA038", "AM133", """[Redirect("Cost", typeof(Model), "Scale")] """ + change);
        Pair("redirect return type", "ASA038", "AM133",
            """[Redirect("Cost", typeof(Model), "Scale")] public static string X(int n, int factor) => "";""");
        Pair("redirect private handler", "ASA038", "AM130",
            """[Redirect("Cost", typeof(Model), "Scale")] private static int X(int n, int factor) => 0;""");
        Pair("redirect static receiver", "ASA038", "AM133",
            """[Redirect("Cost", typeof(Model), "Scale")] public static int X(Model m, int n, int factor) => 0;""");
        Pair("redirect missing call", "ASA038", "AM131", """[Redirect("Cost", typeof(Model), "Missing")] """ + change);
        Pair("shadow missing", "ASA040", "AM171", "[Shadow] private int absent; " + valid);
        Pair("shadow type", "ASA040", "AM171", "[Shadow] private string Offset; " + valid);
        Pair("shadow staticness", "ASA040", "AM171", "[Shadow] private int Count; " + valid);
        Pair("shadow method", "ASA040", "AM171",
            """[Shadow("Compute")] private static int Read(string s) => throw new NotSupportedException(); """ + valid);
        Pair("overwrite type", "ASA040", "AM183", """[Overwrite("Compute")] private static long X(int n) => 1;""");
        Pair("overwrite mode", "ASA040", "AM183", """[Overwrite("Compute")] private int X(int n) => 1;""");
        Pair("callback", "ASA002", "AM125", """[Inject("Compute",At.Return)] public static void Bad(CallbackInfo<long> info) {}""");

        const string classes = """
            using System;
            public class Store<T>
            {
                public int Read() => 1;
                public int Compare<U>() where U : IComparable<T> => 1;
                public int Reference<U>() where U : class => 1;
                public int Create<U>() where U : new() => 1;
                public int Number<U>() where U : struct => 1;
                public int Pair<U,V>() where U : V => 1;
                public int Call() => Echo(1);
                public int Echo(int n) => n;
            }
            public class Numbers
            {
                private readonly int entry;
                private int Secret(int n) => entry + n;
                public int Read() => Secret(2);
                public static T Keep<T>(T n) => n;
                public static int Use() => Keep(1);
            }
            """;
        var library = f.Component("compiler", "Library", classes);
        const string box = "Store<int>";
        const string read = """[ModifyReturnValue("Read")] public static int Edit(int n) => n;""";
        string Close(string name, string args) =>
            $"[ModifyReturnValue(\"{name}\", GenericArguments = new[]{{{args}}})] " + change;
        foreach (var (name, args) in new (string, string)[]
        {
            ("Compare","typeof(string)"), ("Reference","typeof(int)"), ("Create","typeof(string)"),
            ("Number","typeof(string)"), ("Number","typeof(int?)"), ("Pair","typeof(string),typeof(IDisposable)")
        })
            Pair("constraint " + name + " " + args, "ASA035", "AM332", Close(name, args), library, box);
        Pair("closed member field", "ASA036", "AM333", "[Unique] private int state;" + read, library, box);
        Pair("closed overwrite", "ASA036", "AM333", """[Overwrite("Read")] private int X() => 1;""", library, box);
        Pair("closed inherited shadow", "ASA036", "AM333",
            """[Shadow(SearchBaseTypes=true)] private int Read() => throw new NotSupportedException(); """ + read, library, box);
        Pair("closed wrapper", "ASA036", "AM333",
            """[WrapMethod("Read")] public static int X(Store<int> self, Func<Store<int>,int> next) => next(self);""", library, box);
        Pair("closed operation wrapper", "ASA036", "AM333",
            """[WrapOperation("Call",typeof(Store<int>),"Echo")] public static int X(Store<int> m,int n,Func<Store<int>,int,int> next) => n;""", library, box);
        Pair("generic call index", "ASA037", "AM133",
            """[ModifyArg("Use",typeof(Numbers),"Keep",1,CallGenericArguments=new[]{typeof(int)})] """ + change, library, "Numbers");
        Pair("private redirect receiver", "ASA038", "AM133",
            """[Redirect("Read",typeof(Numbers),"Secret")] """ + change, library, "Numbers");

        void Valid(string label, string declaration, string target = "Model", string? other = null)
        {
            string source = Plugin(declaration, target);
            test("Compiler accepts " + label, () =>
            {
                f.AnalyzeSource(null, source, other);
                var host = other ?? f.Host;
                MixinWeaver.Weave(host, f.Component("binding", "Correct" + (++sequence), source, host));
            });
        }
        Valid("optional absent method", """[ModifyReturnValue("Missing",Require=0)] """ + change);
        Valid("optional absent call", """[ModifyArg("Cost",typeof(Model),"Absent",0,Require=0)] """ + change);
        Valid("optional absent redirect", """[Redirect("Cost",typeof(Model),"Absent",Require=0)] """ + change);
        Valid("all arguments", """[ModifyArg("Cost",typeof(Model),"Scale",1)] public static int X(int n,int k)=>n+k;""");
        Valid("redirect", """[Redirect("Cost",typeof(Model),"Scale")] public static int X(int n,int k)=>n+k;""");
        Valid("closed interface constraint", Close("Compare", "typeof(int)"), box, library);
        Valid("type parameter constraint", Close("Pair", "typeof(string),typeof(object)"), box, library);
        Valid("private target", """[ModifyReturnValue("Secret")] """ + change, "Numbers", library);
        Valid("private call with receiver", """
            [ModifyArg("Read",typeof(Numbers),"Secret",CaptureReceiver=true)]
            public static int X(Numbers self, int n) => n;
            """, "Numbers", library);
        Valid("private redirect", """[Redirect("Read",typeof(Numbers),"Secret")] public static int X(Numbers self,int n)=>n;""", "Numbers", library);
        Valid("private shadow alias", """[Shadow("old",Aliases=new[]{"entry"})] private int value; """ + read, "Numbers", library);
        Valid("private shadow prefix", """[Shadow(Prefix="x_")] private int x_Secret(int n) => throw new NotSupportedException(); """ + read, "Numbers", library);
        Valid("private overwrite", """[Overwrite("Secret")] private int Replace(int n) => n;""", "Numbers", library);
        Valid("closed generic call", """[ModifyArg("Use",typeof(Numbers),"Keep",0,CallGenericArguments=new[]{typeof(int)})] """ + change, "Numbers", library);

        foreach (string bridge in new[]
        {
            """[Invoker("Missing")] public static partial int Call(Model model);""",
            """[Invoker("Compute")] public static partial int Call(Model model, int n);""",
            """[Invoker(typeof(Model),"Instance")] public static partial int Call(int n);""",
            """[Invoker(typeof(Model),"Compute")] public static partial string Call(int n);""",
            """[Invoker(typeof(Model),"Pick")] public static partial int Call(string s);""",
            """[Invoker(typeof(Model),"Take")] public static partial int Call(int n);""",
            """[Invoker(typeof(Model),"Unsupported")] public static partial int Call(int n);"""
        })
            test("Generator rejects " + bridge, () => f.Generate("public static partial class Access {" + bridge + "}", "ASG007"));
        test("Generator and analyzer defer absent private reference metadata", () =>
        {
            var host = f.Compile("ReferenceOnly", classes);
            using var stream = new MemoryStream();
            var emit = host.Emit(stream, options: new EmitOptions(metadataOnly: true, includePrivateMembers: false));
            if (!emit.Success) throw new Exception(string.Join(", ", emit.Diagnostics));
            var reference = MetadataReference.CreateFromImage(stream.ToArray());
            var probe = f.Compile("Consumer", Plugin("""
                [Shadow] private int entry;
                [ModifyReturnValue("Secret")] private int Edit(int n) => n+entry;
                """, "Numbers") + """
                public static partial class Access
                {
                    [Invoker("Secret")] public static partial int Read(Numbers self,int n);
                    [Accessor("entry")] public static partial int Entry(Numbers self);
                }
                """).AddReferences(reference);
            var warnings = probe.WithAnalyzers([new HookAnalyzer()]).GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
            var driver = CSharpGeneratorDriver.Create(new BridgeGenerator());
            driver.RunGeneratorsAndUpdateCompilation(probe, out var output, out var diagnostics);
            var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)
                .Concat(warnings).Concat(diagnostics).ToArray();
            if (errors.Length != 0) throw new Exception(string.Join(", ", errors.Select(d => d.ToString())));
        });
    }
}
