using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace Astra.Mixin.Tests;

internal static class IlChecks
{
    private const string Sites = """
        [ModifyConstant("Cost", 5)]
        public static int Replace(int n) => n + 1;
        [ModifyArg("Cost", typeof(Model), "Scale", 1)]
        public static int Scale(int n) => 2 * n;
        [Redirect("Cost", typeof(Model), "Scale")]
        public static int Redirect(int a, int b) => a + b;
        [ModifyReturnValue("Cost")]
        public static int Add(int n) => n + 3;
        [ModifyReturnValue("Scale")]
        public static int Apply(int result, int n, int factor) => result + n - factor;
        """;

    private const string Flow = """
        using System;
        public class Model
        {
            public static int Count;
            public static IComparable Choice(int n)
            {
                if (n == 0) return "left";
                return n;
            }
            public static int Compute(int n)
            {
                try
                {
                    switch (n)
                    {
                        case 0: return 13;
                        case 1: return 22;
                        case 2: return 35;
                        case 3: return 44;
                        case 4: return 1;
                        default: throw new ArgumentException();
                    }
                }
                catch (ArgumentException) when (n == -1) { return 5; }
                finally { Count++; }
            }
            public static int Many(int n)
            {
            restart:
                Count++;
                if (--n > 0) goto restart;
                return Count;
            }
        }
        """;

    private const string BackEdge = """
        [Inject("Choice", At.Return)]
        public static void Choose(CallbackInfo<IComparable> ci) { }
        [Inject("Many", At.Head)]
        public static void Start(CallbackInfo<int> ci) => Model.Count += 10;
        [Inject("Many", At.Return)]
        public static void End(CallbackInfo<int> ci) => ci.ReturnValue += 100;
        """;

    private static WeaveResult Complex(Fixture f) =>
        MixinWeaver.Weave(f.Revision(Flow), f.Plugin(Sources.Double), f.Plugin(BackEdge));

    public static void Register(Fixture f, Action<string, Action> test)
    {
        test("Tiny methods initialize the first locals added by each emission path", () =>
        {
            foreach (var (name, handler) in new[]
            {
                ("Compute", Sources.Double),
                ("Cost", """[ModifyArg("Cost", typeof(Model), "Scale", 1)] public static int Inc(int n) => n+1;""")
            })
            {
                var result = MixinWeaver.Weave(f.Host, f.Plugin(handler));
                using var pe = new PEReader(new MemoryStream(result.Host.Bytes.ToArray()));
                var metadata = pe.GetMetadataReader();
                var method = metadata.MethodDefinitions.Select(metadata.GetMethodDefinition)
                    .Single(m => metadata.GetString(m.Name) == name);
                var body = pe.GetMethodBody(method.RelativeVirtualAddress);
                if (body.LocalSignature.IsNil || !body.LocalVariablesInitialized)
                    throw new Exception($"{name} needs initlocals on its new local signature");
            }
        });
        test("Different return types share their declared interface", () =>
        {
            var result = Complex(f);
            using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(new MemoryStream(result.Host.Bytes.ToArray()));
            var body = assembly.MainModule.GetType("Model").Methods.Single(m => m.Name == "Choice").Body;
            body.SimplifyMacros();
            var exits = body.Instructions.Where(i => i.OpCode == OpCodes.Br).ToArray();
            if (exits.Length != 2 || exits.Any(i => i.Previous.OpCode != OpCodes.Stloc ||
                i.Previous.Operand is not VariableDefinition { VariableType.FullName: "System.IComparable" }))
                throw new Exception("Return expressions must be stored before their control-flow join");
            using var runtime = new MixinRuntime(result);
            if (!Equals(Fixture.Call(runtime, "Choice", 0), "left") || !Equals(Fixture.Call(runtime, "Choice", 4), 4))
                throw new Exception("Boxed return value changed");
        });
        test("Switch branches, filtered handler and loop back to entry", () =>
        {
            using var runtime = new MixinRuntime(Complex(f));
            int[] expected = [26, 44, 70, 88, 2, 10];
            for (int i = 0; i < expected.Length; i++)
            {
                if (!Equals(Fixture.Call(runtime, "Compute", i == 5 ? -1 : i), expected[i]))
                    throw new Exception("Incorrect switch result");
            }
            // Six finally blocks, one prologue, four body iterations and one return.
            if (!Equals(Fixture.Call(runtime, "Many", 4), 120)) throw new Exception("Back edge entered prologue");
        });
        test("Serialization remains valid under concurrent plan requests", () =>
        {
            var mod = f.Plugin(Sites);
            var hashes = new string[12];
            Parallel.For(0, hashes.Length, i => hashes[i] = MixinWeaver.Weave(f.Host, mod).Host.Sha256);
            if (hashes.Distinct().Count() != 1) throw new Exception("Non-deterministic weaving");
        });
    }

    public static int Verify(Fixture f, string verifier)
    {
        // MemberLookup is compiled into both the analyzer and the generator.
        // Woven hosts do not reference these build-time assemblies.
        int editorStatus = VerifyFiles(verifier, AppContext.BaseDirectory,
            ["Astra.Mixin.Analyzers.dll", "Astra.Mixin.Generator.dll", "Astra.Mixin.CodeFixes.dll"]);
        if (editorStatus != 0) return editorStatus;
        var main = MixinWeaver.Weave(f.Host, f.Plugin(Sources.Hooks), f.Plugin(Sites));
        return VerifyImages(verifier, false, [main, Complex(f), InvokeCancellationChecks.ForVerification(f),
            StringArgumentChecks.ForVerification(f), AdvancedSiteChecks.ForVerification(f),
            OperationChecks.ForVerification(f), MemberChecks.ForVerification(f), MemberChecks.Batch(f), MemberResolutionChecks.ForVerification(f),
            InterfaceChecks.ForVerification(f), OverwriteChecks.ForVerification(f), LifecycleChecks.ForVerification(f),
            SelectionChecks.ForVerification(f), CaptureChecks.ForVerification(f), CaptureChecks.Hundred(f),
            CaptureChecks.VerifyWriteBack(f), ShareChecks.ForVerification(f), SurrogateChecks.ForVerification(f), NamedLocalChecks.ForVerification(f),
            DeepChecks.ForVerification(f), InjectionPointChecks.ForVerification(f), AdvancedPointChecks.ForVerification(f),
            TypedOperationChecks.ForVerification(f), RefmapChecks.ForVerification(f), .. SignatureChecks.ForVerification(f),
            ExpressionChecks.ForVerification(f), ContextChecks.ForVerification(f),
            ValueExpressionChecks.ForVerification(f),
            ExpressionOperationChecks.ForVerification(f),
            AutoMergeChecks.ForVerification(f),
            AdvancedMemberChecks.ForVerification(f),
            .. AssociatedChecks.ForVerification(f),
            EnvironmentChecks.ForVerification(f), MultiTargetChecks.ForVerification(f), NamedSliceChecks.ForVerification(f), GenericChecks.ForVerification(f), .. CallbackRefChecks.ForVerification(f)]);
    }

    internal static int VerifyImages(string verifier, bool includeMods, params WeaveResult[] results)
    {
        var status = 0;
        foreach (var result in results)
        {
            var folder = Directory.CreateTempSubdirectory("astra-il-");
            try
            {
                foreach (var image in result.Mods.Prepend(result.Host).Concat(result.Dependencies.Select(d => d.Image)))
                    File.WriteAllBytes(Path.Combine(folder.FullName, image.Name + ".dll"), image.Bytes.Span);
                File.Copy(typeof(CallbackInfo).Assembly.Location, Path.Combine(folder.FullName, "Astra.Mixin.dll"));
                var files = new List<string> { result.Host.Name + ".dll" };
                if (includeMods) files.AddRange(result.Mods.Select(mod => mod.Name + ".dll"));
                int exit = VerifyFiles(verifier, folder.FullName, files);
                if (exit != 0) status = exit;
            }
            finally { folder.Delete(recursive: true); }
        }
        return status;
    }

    private static int VerifyFiles(string verifier, string folder, IEnumerable<string> files)
    {
        // Short input names keep large plugin batches below the Windows command line limit.
        var command = string.IsNullOrEmpty(Path.GetDirectoryName(verifier)) ? verifier : Path.GetFullPath(verifier);
        var start = new ProcessStartInfo(command)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            ArgumentList =
            {
                "-s", "System.Private.CoreLib", "-r", Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll"),
                "-r", Path.Combine(folder, "*.dll"), "-c", "--statistics"
            }
        };
        foreach (string file in files) start.ArgumentList.Add(file);
        using var process = Process.Start(start)!;
        process.WaitForExit();
        return process.ExitCode;
    }
}
