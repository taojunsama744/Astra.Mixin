using Astra.Mixin.Analyzers;
using Astra.Mixin.CodeFixes;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Astra.Mixin.Tests;

/// <summary>Exercise the same Workspace, CodeFixContext and document changes an editor uses.</summary>
internal static class EditorChecks
{
    private static string Plugin(string body) => $$"""
        using System;
        using Astra.Mixin;
        [Mixin(typeof(Model))]
        public static class Edits
        {
            {{body}}
        }
        """;

    private static async Task<string> Apply(Fixture f, string source, string id, string? expected,
        string? span = null)
    {
        using var workspace = new AdhocWorkspace();
        var original = f.Compile("EditorProbe", source);
        var project = workspace.AddProject("EditorProbe", LanguageNames.CSharp)
            .WithCompilationOptions(original.Options).WithMetadataReferences(original.References);
        var document = project.AddDocument("Plugin.cs", SourceText.From(source));
        static async Task<Diagnostic[]> Analyze(Document doc)
        {
            var compilation = (await doc.Project.GetCompilationAsync())!;
            return (await compilation.WithAnalyzers([new HookAnalyzer()]).GetAnalyzerDiagnosticsAsync()).ToArray();
        }
        var diagnostics = await Analyze(document);
        if (diagnostics.Length != 1 || diagnostics[0].Id != id)
            throw new Exception($"Expected {id}, got {string.Join(", ", diagnostics.Select(d => d.ToString()))}");
        var diagnostic = diagnostics.Single();
        var marked = source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
        if (span != null && !marked.Contains(span, StringComparison.Ordinal))
            throw new Exception($"Expected location {span}, got {marked}");
        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), CancellationToken.None);
        var provider = new MixinCodeFixProvider();
        await provider.RegisterCodeFixesAsync(context);
        if (expected == null)
        {
            if (actions.Count != 0) throw new Exception("Unsafe automatic change");
            return source;
        }
        var action = actions.Single();
        if (provider.GetFixAllProvider() == null || string.IsNullOrEmpty(action.EquivalenceKey))
            throw new Exception("Missing batch fix identity");
        var operations = await action.GetOperationsAsync(CancellationToken.None);
        var fixedDocument = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(document.Id)!;
        string updated = (await fixedDocument.GetTextAsync()).ToString();
        if (!updated.Contains(expected, StringComparison.Ordinal)) throw new Exception(updated);
        var after = await Analyze(fixedDocument);
        var errors = (await fixedDocument.Project.GetCompilationAsync())!.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error).Concat(after).ToArray();
        if (errors.Length > 0) throw new Exception(string.Join(", ", errors.Select(d => d.ToString())));
        return updated;
    }

    private sealed class Issues(Diagnostic[] diagnostics) : FixAllContext.DiagnosticProvider
    {
        public override Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken token) =>
            Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);
        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken token) =>
            Task.FromResult(Enumerable.Empty<Diagnostic>());
        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken token) =>
            Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);
    }

    private static async Task Batch(Fixture f)
    {
        var source = Plugin("""
            [Inject("Compute", At.Return)] public static void A(CallbackRef<string> value) {}
            [Inject("Touch", At.Head)] public static void B() {}
            [Inject("Compute", At.Head)] public static void C(CallbackInfo<long> info) {}
            """);
        using var workspace = new AdhocWorkspace();
        var compilation = f.Compile("BatchEdit", source);
        var document = workspace.AddProject("BatchEdit", LanguageNames.CSharp)
            .WithCompilationOptions(compilation.Options).WithMetadataReferences(compilation.References)
            .AddDocument("Plugin.cs", SourceText.From(source));
        var project = (await document.Project.GetCompilationAsync())!;
        var issues = (await project.WithAnalyzers([new HookAnalyzer()]).GetAnalyzerDiagnosticsAsync()).ToArray();
        if (issues.Length != 3 || issues.Any(d => d.Id != "ASA002")) throw new Exception("Expected three callback issues");
        var provider = new MixinCodeFixProvider();
        var actions = new List<CodeAction>();
        foreach (var issue in issues)
            await provider.RegisterCodeFixesAsync(new CodeFixContext(document, issue, (a, _) => actions.Add(a), CancellationToken.None));
        if (actions.Count != 3) throw new Exception("Missing individual callback fix");
        string key = actions.Select(a => a.EquivalenceKey!).Distinct().Single();
        var context = new FixAllContext(document, provider, FixAllScope.Document, key, ["ASA002"],
            new Issues(issues), CancellationToken.None);
        var fix = await provider.GetFixAllProvider().GetFixAsync(context);
        var operations = await fix!.GetOperationsAsync(CancellationToken.None);
        var updated = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(document.Id)!;
        var output = (await updated.GetTextAsync()).ToString();
        f.AnalyzeSource(null, output);
        MixinWeaver.Weave(f.Host, f.Component("editor", "BatchEdit", output, f.Host));
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        test("Editor fixes missing and mistyped callbacks in one pass", () => Batch(f).GetAwaiter().GetResult());
        void Repair(string name, string body, string id, string? expected, string span, bool invoke = false) =>
            test("Editor " + name, () =>
            {
                var source = Apply(f, Plugin(body), id, expected, span).GetAwaiter().GetResult();
                if (expected == null) return;
                var plugin = f.Component("editor", "FromFix", source, f.Host);
                using var runtime = MixinRuntime.Load(f.Host, plugin);
                if (invoke && !Equals(Fixture.Call(runtime, "Pick", 7), 12))
                    throw new Exception("Repaired overload did not run");
            });
        Repair("retains callback name and comments",
            """[Inject("Compute", At.Return)] public static void Edit(/*before*/ CallbackInfo<long> /*after*/ value) {}""",
            "ASA002", "/*before*/ global::Astra.Mixin.CallbackInfo<int> /*after*/ value", "CallbackInfo<long>");
        Repair("preserves stack contract",
            """[Inject("Compute", At.Return)] public static void Edit(CallbackRef<string> view) {}""",
            "ASA002", "global::Astra.Mixin.CallbackRef<int> view", "CallbackRef<string>");
        Repair("void result",
            """[Inject("Touch", At.Head)] public static void Edit(CallbackInfo<string> info) {}""",
            "ASA002", "global::Astra.Mixin.CallbackInfo info", "CallbackInfo<string>");
        Repair("closed return type",
            """[Inject("Values", At.Return)] public static void Edit(CallbackInfo<int> info) {}""",
            "ASA002", "global::Astra.Mixin.CallbackInfo<global::System.Collections.Generic.List<int>>", "CallbackInfo<int>");
        Repair("appends a missing callback",
            """[Inject("Touch", At.Head)] public static void Edit() {}""",
            "ASA002", "global::Astra.Mixin.CallbackInfo callback", "Edit");
        Repair("chooses a fresh callback name",
            """[Inject("Compute", At.Head)] public static void Edit(int callback) { int callback2 = 0; }""",
            "ASA002", "global::Astra.Mixin.CallbackInfo<int> callback3", "Edit");
        Repair("selects one compatible overload and runs it",
            """[Inject(nameof(Model.Pick), At.Return)] public static void Edit(CallbackInfo<int> value) => value.ReturnValue += 5;""",
            "ASA003", "ParameterTypes = new global::System.Type[] { typeof(int) }", "nameof(Model.Pick)", true);
        Repair("supports a direct return transform",
            """[ModifyReturnValue("Pick")] public static string Edit(string value) => value;""",
            "ASA003", "typeof(string)", "ModifyReturnValue");
        Repair("matches the original arguments after a direct result",
            """[ModifyReturnValue("Zero")] public static int Edit(int value, int n) => value + n;""",
            "ASA003", "typeof(int)", "ModifyReturnValue");
        Repair("uses supplied target inputs",
            """[Inject("Zero", At.Head)] public static void Edit(int n, CallbackRef<int> info) {}""",
            "ASA003", "typeof(int)", "Inject");
        Repair("does not guess between compatible overloads",
            """[Inject("Zero", At.Return)] public static void Edit(CallbackInfo<int> info) {}""",
            "ASA003", null, "Inject");
        Repair("does not turn a mismatched input into a callback",
            """[Inject("Compute", At.Head)] public static void Edit(string other) {}""",
            "ASA002", null, "Edit");
        Repair("adds ref at the shared parameter, preserving attributes",
            """[Inject("Compute", At.Head)] public static void Edit([Share("state")] int saved, CallbackInfo<int> cb) {}""",
            "ASA043", """[Share("state")] ref int saved""", "saved");
        Repair("adds ref only to explicitly writable captures",
            """[Inject("Guarded", At.Return)] public static void Edit([LocalCapture(0, Writable = true)] int local, CallbackRef<int> cb) {}""",
            "ASA018", "ref int local", "local");
        Repair("does not add ref to an invalid shared ID",
            """[Inject("Compute", At.Head)] public static void Edit([Share("")] int saved, CallbackRef<int> cb) {}""",
            "ASA043", null, "Edit");
        Repair("does not silently change read-only captures into writes",
            """[Inject("Guarded", At.Return)] public static void Edit([LocalCapture(0)] ref int local, CallbackRef<int> cb) {}""",
            "ASA018", null, "Edit");
        Repair("does not replace in with ref",
            """[Inject("Compute", At.Head)] public static void Edit([Share("state")] in int saved, CallbackInfo<int> cb) {}""",
            "ASA043", null, "Edit");
        Repair("does not edit a ref callback",
            """[Inject("Compute", At.Return)] public static void Edit(ref CallbackInfo<long> info) {}""",
            "ASA002", null, "CallbackInfo<long>");
        Repair("does not change a shared handler",
            """[Inject("Compute", At.Return)] [AlsoTarget("Text")] public static void Edit(CallbackInfo<string> info) {}""",
            "ASA002", null, "CallbackInfo<string>");
    }
}
