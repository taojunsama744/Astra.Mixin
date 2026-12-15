using System.Text;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Astra.Mixin.Tests;

internal static class NamedLocalChecks
{
    private const string Source = """
        public class Model
        {
            private static void Keep(ref int n) { }
            private static void Check() { }
            public static int Quote(int n)
            {
                int apples = n;
                int pears = n + 1;
                Keep(ref apples);
                Keep(ref pears);
                Check();
                return 10 * apples + pears;
            }
            public static int Separate(int n)
            {
                int total = 0;
                { int price = n; Keep(ref price); Check(); total += price; }
                { int price = n + 1; Keep(ref price); Check(); total += price; }
                return total;
            }
        }
        """;
    private const string Rules = """
        [ModifyVariable("Quote", "apples", LocalAccess.Store)]
        public static int Double(int n) => n * 2;
        [Inject("Quote", At.Invoke, Owner=typeof(Model), Member="Check")]
        public static void Add([LocalCapture("apples")] int value, [LocalCapture("pears", Writable=true)] ref int other) =>
            other += value;
        """;

    private static string Host(Fixture f, string name, DebugInformationFormat format)
    {
        var compilation = f.Compile(name, Source);
        var old = compilation.SyntaxTrees.Single();
        // Different assembly names alone need not change the deterministic PDB content ID.
        var tree = CSharpSyntaxTree.ParseText(SourceText.From(Source, Encoding.UTF8), path: $"private/{name}/Store.cs");
        compilation = compilation.ReplaceSyntaxTree(old, tree)
            .RemoveReferences(compilation.References.Where(r => r.Display == f.Host))
            .WithOptions(compilation.Options.WithOptimizationLevel(OptimizationLevel.Debug));
        string file = f.TemporaryFile(name + ".dll", []);
        using var pe = File.Create(file);
        using var pdb = format == DebugInformationFormat.Embedded ? null : File.Create(Path.ChangeExtension(file, ".pdb"));
        var result = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: format, pdbFilePath: name + ".pdb"));
        if (!result.Success) throw new Exception(string.Join("\n", result.Diagnostics));
        return file;
    }

    internal static WeaveResult ForVerification(Fixture f)
    {
        var host = Host(f, "NamedProof", DebugInformationFormat.Embedded);
        return MixinWeaver.Weave(host, f.Component("named-il", "NamedRule", Wrap(Rules), host));
    }

    private static string Wrap(string body) =>
        "using Astra.Mixin; [Mixin(typeof(Model))] public static class Rule { " + body + " }";

    internal static void Register(Fixture f, Action<string, Action> test)
    {
        static void Assert(bool value, string why) { if (!value) throw new Exception(why); }
        static void Reject(string code, Action action)
        {
            try { action(); }
            catch (MixinException e) when (e.Code == code) { return; }
            throw new Exception("Expected " + code);
        }
        int index = 0;
        var external = Host(f, "NamedExternal", DebugInformationFormat.PortablePdb);
        var embedded = Host(f, "NamedInside", DebugInformationFormat.Embedded);
        string Rule(string file, string body) => f.Component("named", "Rule" + index++, Wrap(body), file);
        foreach (string file in new[] { external, embedded })
            test($"Local names and write-back with {Path.GetFileName(file)}", () =>
            {
                f.AnalyzeSource(null, Wrap(Rules), file);
                var locals = LocalInspection.Inspect(file, "Model", "Quote").Single();
                Assert(locals.Locals.SelectMany(l => l.Names).Any(n => n.Name == "apples"), "missing symbol");
                var image = MixinWeaver.Weave(file, Rule(file, Rules));
                var json = image.Snapshot().ToJson();
                Assert(!json.Contains("Store.cs") && !json.Contains("private/"), "leaked source path");
                var plan = PlanSnapshot.Parse(json);
                var selected = plan.Hooks.Single(h => h.LocalSymbol != null);
                Assert(selected.LocalSymbol!.Name == "apples" && selected.LocalIndex != null, "wrong variable");
                Assert(plan.Hooks.Any(h => h.CapturedLocals is [{ Symbol.Name:"apples" },{ Symbol.Name:"pears", Writable:true }]), "wrong capture");
                using var runtime = new MixinRuntime(image);
                Assert(Equals(Fixture.Call(runtime, "Quote", 3), 70), "captured wrong value");
                plan.Hooks[Array.IndexOf(plan.Hooks, selected)] = selected with
                { LocalSymbol = selected.LocalSymbol with { EndOffset = selected.Offsets[0] } };
                Reject("AM160", () => PlanSnapshot.Parse(plan.ToJson()));
            });
        test("Same local spelling in disjoint scopes cannot silently select both", () =>
        {
            const string patch = """
                [Inject("Separate", At.Invoke, Owner=typeof(Model), Member="Check", Require=2)]
                public static void Add([LocalCapture("price", Writable=true)] ref int price) => price *= 3;
                """;
            Reject("AM283", () => MixinWeaver.Weave(embedded, Rule(embedded, patch)));
            using var r = MixinRuntime.Load(embedded, Rule(embedded, patch.Replace("Require=2", "AtOrdinal=1")));
            Assert(Equals(Fixture.Call(r, "Separate", 2), 11), "wrong lexical block");
            Reject("AM283", () => MixinWeaver.Weave(embedded, Rule(embedded,
                """[ModifyVariable("Separate", "price", LocalAccess.Store)] public static int Triple(int n) => 3*n;""")));
        });
        test("Missing or mismatched host symbols never guess a local", () =>
        {
            var file = Host(f, "WithoutNames", DebugInformationFormat.PortablePdb);
            string symbol = Path.ChangeExtension(file, ".pdb");
            string saved = symbol + ".saved";
            var plugin = Rule(file, Rules);
            File.Move(symbol, saved);
            Reject("AM283", () => MixinWeaver.Weave(file, plugin));
            File.Copy(Path.ChangeExtension(external, ".pdb"), symbol);
            Assert(!File.ReadAllBytes(saved).SequenceEqual(File.ReadAllBytes(symbol)), "identical symbol fixture");
            Assert(LocalInspection.Inspect(file, "Model", "Quote").Single().Locals.All(l => l.Names.Length == 0), "stale names");
            Reject("AM283", () => MixinWeaver.Weave(file, plugin));
            File.Copy(saved, symbol, overwrite:true);
            Assert(MixinWeaver.Weave(file, plugin).Hooks.Count == 2, "retry failed");
        });
        test("A named capture is still type checked", () =>
            Reject("AM212", () => MixinWeaver.Weave(embedded, Rule(embedded,
                """[Inject("Quote", At.Invoke, Owner=typeof(Model), Member="Check")] public static void Wrong([LocalCapture("pears")] string text) {}"""))));
    }
}
