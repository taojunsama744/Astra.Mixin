using System.Reflection;
using System.Runtime.ExceptionServices;
using Astra.Mixin.Analyzers;
using Astra.Mixin.Generator;
using Astra.Mixin.Runtime;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Astra.Mixin.Tests;

// Compile independent assemblies as real files. No tests load the host into the default context.
internal sealed class Fixture : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("astra-check-");
    private readonly List<MetadataReference> _references;
    private int _next;
    public string Host { get; }

    public Fixture()
    {
        var platform = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        _references = platform.Split(Path.PathSeparator)
            .Where(p => Path.GetFileNameWithoutExtension(p) is "System.Private.CoreLib" or "System.Runtime" or
                "System.Collections" or "System.Console" or "System.Linq")
            .Select(p => MetadataReference.CreateFromFile(p)).ToList<MetadataReference>();
        Host = Build("TestHost", Sources.Host);
        _references.Add(MetadataReference.CreateFromFile(Host));
        _references.Add(MetadataReference.CreateFromFile(typeof(CallbackInfo).Assembly.Location));
    }

    internal CSharpCompilation Compile(string name, string code) =>
        CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(code)], _references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Release, deterministic: true));

    public string Build(string name, string code)
    {
        var path = Path.Combine(_directory.FullName, name + ".dll");
        using var stream = File.Create(path);
        var result = Compile(name, code).Emit(stream);
        if (!result.Success) throw new Exception(string.Join("\n", result.Diagnostics));
        return path;
    }

    // The mod always references v1. Compile a second host with the same assembly identity independently.
    public string Revision(string code)
    {
        var folder = _directory.CreateSubdirectory($"revision-{_next++}");
        var path = Path.Combine(folder.FullName, "TestHost.dll");
        var compilation = Compile("TestHost", code);
        var self = compilation.References.Where(r => r.Display == Host).ToArray();
        var result = compilation.RemoveReferences(self).Emit(path);
        if (!result.Success) throw new Exception(string.Join("\n", result.Diagnostics));
        return path;
    }

    public string TemporaryFile(string name, byte[] contents)
    {
        var path = Path.Combine(_directory.FullName, name);
        File.WriteAllBytes(path, contents);
        return path;
    }

    public string Component(string directory, string name, string code, params string[] references)
    {
        var output = Path.Combine(_directory.CreateSubdirectory(directory).FullName, name + ".dll");
        var compilation = Compile(name, code);
        var app = compilation.References.Single(r => r.Display == Host);
        var extras = references.Select(path => MetadataReference.CreateFromImage(File.ReadAllBytes(path)));
        var result = compilation.RemoveReferences(app).AddReferences(extras).Emit(output);
        if (!result.Success) throw new Exception(string.Join("\n", result.Diagnostics));
        return output;
    }

    public string Plugin(string methods, string settings = "", string? name = null) =>
        Build(name ?? "Plugin" + _next++, Wrap(methods, settings));

    private static string Wrap(string methods, string settings = "") => $$"""
        using System;
        using Astra.Mixin;
        [Mixin(typeof(Model){{settings}})]
        public static class Patch
        {
            {{methods}}
        }
        """;

    public void Analyzer(string? id, string methods, bool instance = false, string? hostPath = null)
    {
        var code = Wrap(methods);
        if (instance) code = code.Replace("static class Patch", "class Patch");
        AnalyzeSource(id, code, hostPath);
    }

    public void AnalyzeSource(string? id, string code, string? hostPath = null)
    {
        var probe = Compile("Probe", code);
        if (hostPath != null)
            probe = probe.ReplaceReference(probe.References.Single(r => r.Display == Host),
                MetadataReference.CreateFromImage(File.ReadAllBytes(hostPath)));
        var result = probe.WithAnalyzers([new HookAnalyzer()])
            .GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
        if (id == null ? result.Length != 0 : result.Length != 1 || result[0].Id != id)
            throw new Exception($"Expected {id}, saw {string.Join(", ", result)}");
    }

    public void Generate(string code, string? error = null)
    {
        var input = Compile("Composition", "using Astra.Mixin;\n" + code);
        var driver = CSharpGeneratorDriver.Create(new MemberGenerator(), new BridgeGenerator());
        driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        if (error != null)
        {
            if (diagnostics.Length != 1 || diagnostics[0].Id != error)
                throw new Exception($"Expected {error}, saw {string.Join(", ", diagnostics)}");
            return;
        }
        using var stream = new MemoryStream();
        var built = output.Emit(stream);
        if (!diagnostics.IsEmpty || !built.Success)
            throw new Exception(string.Join("\n", diagnostics.Concat(built.Diagnostics)));
        var value = Assembly.Load(stream.ToArray()).GetType("Check")!.GetMethod("Run")!.Invoke(null, null);
        if (!Equals(34, value)) throw new Exception($"Generated result: {value}");
    }

    public static object? Call(MixinRuntime runtime, string method, params object[] values)
    {
        var type = runtime.Host.GetType("Model", true)!;
        var target = type.GetMethod(method, values.Select(v => v.GetType()).ToArray())!;
        try { return target.Invoke(target.IsStatic ? null : Activator.CreateInstance(type), values); }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
