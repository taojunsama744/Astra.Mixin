using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class AuditChecks
{
    private sealed class OpaqueMemory(byte[] bytes) : MemoryManager<byte>
    {
        public override Span<byte> GetSpan() => bytes;
        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }

    private const string ReadHost = """
        [Inject(nameof(Model.Compute), At.Return)]
        public static void Read(CallbackInfo<int> ci) => ci.ReturnValue = Helper(ci.ReturnValue);
        private static int Helper(int value) => value + Model.GetCount();
        """;
    private const string ReadField = """
        [Inject(nameof(Model.Compute), At.Return)]
        public static void Read(CallbackInfo<int> ci) => ci.ReturnValue += Model.Count;
        """;

    private static void Reject(string code, string expected, string host, params string[] plugins)
    {
        try { MixinWeaver.Weave(host, plugins); }
        catch (MixinException ex) when (ex.Code == code && ex.Message.Contains(expected, StringComparison.Ordinal))
        {
            return;
        }
        throw new Exception($"Missing {code} for {expected}");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference UseContext(WeaveResult result)
    {
        using var runtime = new MixinRuntime(result);
        var weak = new WeakReference(AssemblyLoadContext.GetLoadContext(runtime.Host)!);
        Check(Equals(Fixture.Call(runtime, "Compute", 4), 10), "wrong result");
        return weak;
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var helper = f.Plugin(ReadHost, ", Id = \"old-helper\"");
        var field = f.Plugin(ReadField, ", Id = \"old-field\"");
        var twice = f.Plugin(Sources.Double);
        string Change(string before, string after) => f.Revision(Sources.Host.Replace(before, after));
        const string getter = "public static int GetCount() => Count;";
        test("v1 plugin accepts a v2 implementation change", () =>
        {
            using var runtime = MixinRuntime.Load(Change(getter, "public static int GetCount() => 7;"), helper);
            Check(Equals(Fixture.Call(runtime, "Compute", 4), 12), "old plugin should use the new value");
        });
        test("v1 plugin rejects missing method reached through a helper", () =>
            Reject("AM140", "GetCount", Change(getter, ""), twice, helper));
        test("v1 plugin rejects changed method return type", () =>
            Reject("AM140", "old-helper", Change(getter, "public static long GetCount() => Count;"), helper));
        test("v1 plugin rejects internalized method", () =>
            Reject("AM141", "GetCount", Change(getter, "internal static int GetCount() => Count;"), helper));
        test("Internal host methods can still be used by an explicit friend", () =>
        {
            const string declaration = """[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Friend")]""";
            var next = f.Revision(Sources.Host.Replace("public class Model", declaration + " public class Model")
                .Replace(getter, "internal static int GetCount() => 8;"));
            using var runtime = MixinRuntime.Load(next, f.Plugin(ReadHost, name: "Friend"));
            Check(Equals(Fixture.Call(runtime, "Compute", 4), 13), "friend assembly rejected");
        });
        test("Host references used by the plugin initializer are checked", () =>
            Reject("AM140", "GetCount", Change(getter, ""), f.Plugin("""
                private static readonly int First = Model.GetCount();
                [ModifyReturnValue("Compute")] public static int Read(int n) => n + First;
                """)));
        test("v1 plugin rejects field renamed in v2", () =>
            Reject("AM140", "Count", Change("Count", "Counter"), field));
        test("v1 plugin rejects field made private", () =>
            Reject("AM141", "old-field", Change("public static int Count;", "private static int Count;"), field));
        test("v1 plugin rejects static-to-instance field change", () =>
            Reject("AM140", "Count", f.Revision("public class Model { public int Count; public static int Compute(int n) => n; }"), field));
        test("v1 plugin permits inherited public member", () =>
        {
            var next = f.Revision("public class Parent { public static int GetCount() => 8; } " +
                                  "public class Model : Parent { public static int Compute(int n) => n; }");
            using var runtime = MixinRuntime.Load(next, helper);
            Check(Equals(Fixture.Call(runtime, "Compute", 4), 12), "inherited method should bind");
        });
        test("New overload requires explicit signature, old pinned mod still works", () =>
        {
            var next = Change("public int Offset", "public static int Compute() => 0; public int Offset");
            Reject("AM120", "matched 2", next, twice);
            var pinned = f.Plugin(Sources.Double.Replace("At.Return", "At.Return, ParameterTypes = new[]{typeof(int)}"));
            using var runtime = MixinRuntime.Load(next, pinned);
            Check(Equals(Fixture.Call(runtime, "Compute", 4), 10), "pinned method failed");
        });
        test("Bad plugin diagnostic identifies the actual file", () =>
        {
            var bad = f.TemporaryFile("Broken.dll", [1, 2, 3]);
            Reject("AM106", "Broken.dll", f.Host, twice, bad);
        });
        test("Native-only method cannot be emitted as a managed call", () =>
            Reject("AM116", "NativeOnly", f.Host, f.Plugin("""
                [System.Runtime.InteropServices.UnmanagedCallersOnly]
                [ModifyReturnValue("Compute")]
                public static int NativeOnly(int value) => value;
                """)));
        test("Varargs handler cannot be emitted as a fixed call", () =>
            Reject("AM116", "Variadic", f.Host, f.Plugin("""
                [Inject("Compute", At.Return)]
                public static void Variadic(CallbackInfo<int> info, __arglist) {}
                """)));
        test("Analyzer rejects varargs callbacks", () =>
            f.Analyzer("ASA001", Sources.Double.Replace("int> ci)", "int> ci, __arglist)")));
        test("Repeated contexts can be collected after release", () =>
        {
            var result = MixinWeaver.Weave(f.Host, twice);
            var references = Enumerable.Range(0, 16).Select(_ => UseContext(result)).ToArray();
            for (int i = 0; i < 10 && references.Any(r => r.IsAlive); i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
            Check(references.All(r => !r.IsAlive), "unreleased contexts: " + references.Count(r => r.IsAlive));
        });
        test("Dispose is idempotent and prevents new entry", () =>
        {
            var runtime = MixinRuntime.Load(f.Host, twice);
            runtime.Dispose();
            runtime.Dispose();
            try { _ = runtime.Host; } catch (ObjectDisposedException) { return; }
            throw new Exception("disposed host still readable");
        });
        test("Execution uses the plugin bytes that were planned", () =>
        {
            var path = f.Plugin(Sources.Double);
            var planned = MixinWeaver.Weave(f.Host, path);
            File.WriteAllBytes(path, [0]);
            using var r = new MixinRuntime(planned);
            Check(Equals(Fixture.Call(r, "Compute", 4), 10), "plugin snapshot changed");
        });
        test("Loading respects host and plugin memory slices", () =>
        {
            static ModuleImage Slice(ModuleImage image)
            {
                var padded = new byte[image.Bytes.Length + 64];
                var bytes = padded.AsMemory(37, image.Bytes.Length);
                image.Bytes.CopyTo(bytes);
                return image with { Bytes = bytes };
            }
            var plan = MixinWeaver.Weave(f.Host, twice);
            using var runtime = new MixinRuntime(plan with
            {
                Host = Slice(plan.Host),
                Mods = plan.Mods.Select(Slice).ToArray()
            });
            Check(Equals(Fixture.Call(runtime, "Compute", 4), 10), "Incorrect image offsets");
        });
        test("Loading falls back for memory without an exposed array", () =>
        {
            var plan = MixinWeaver.Weave(f.Host, twice);
            using var owner = new OpaqueMemory(plan.Host.Bytes.ToArray());
            using var runtime = new MixinRuntime(plan with { Host = plan.Host with { Bytes = owner.Memory } });
            Check(Equals(Fixture.Call(runtime, "Compute", 4), 10), "Non-array image failed");
        });
        test("Generated conditional member survives #if and #endif", () => f.Generate("""
            [GenerateMixin] public class Part {
            #if true
                public int Read() => 34;
            #endif
            }
            [AddMixin(typeof(Part))] public partial class Destination { }
            public class Check { public static int Run() => new Destination().Read(); }
            """));
        test("Generated member preserves a type alias inside nameof", () => f.Generate("""
            using Token = Origin.TokenType;
            namespace Origin { public class TokenType {} }
            [GenerateMixin] public class Part { public int Read() => nameof(Token) == "Token" ? 34 : -1; }
            [AddMixin(typeof(Part))] public partial class Destination {}
            public class Check { public static int Run() => new Destination().Read(); }
            """));
        test("Generated generic types preserve nested nullability", () => f.Generate("""
            #nullable enable
            using System.Collections.Generic;
            using System.Reflection;
            [GenerateMixin] public class Part { public List<string?>? Items => null; }
            [AddMixin(typeof(Part))] public partial class Destination {}
            public class Check {
                public static int Run() {
                    var info = new NullabilityInfoContext().Create(typeof(Destination).GetProperty("Items")!);
                    return info.ReadState == NullabilityState.Nullable &&
                        info.GenericTypeArguments[0].ReadState == NullabilityState.Nullable ? 34 : -1;
                }
            }
            """));
        test("A conditional expression with named types keeps just the active branch", () => f.Generate("""
            public static class Values { public static int Answer => 34; }
            [GenerateMixin] public class Part {
                public int Read() =>
            #if true
                    Values.Answer;
            #else
                    Values.Missing;
            #endif
            }
            [AddMixin(typeof(Part))] public partial class Destination {}
            public class Check { public static int Run() => new Destination().Read(); }
            """));
        test("Generated type reference keeps donor namespace", () => f.Generate("""
            namespace Origin {
                public static class Constants { public const int Answer = 34; }
                [GenerateMixin] public class Part { public int Read() => Constants.Answer; }
            }
            namespace Destination {
                public static class Constants { public const int Answer = 5; }
                [AddMixin(typeof(Origin.Part))] public partial class Target {}
            }
            public class Check { public static int Run() => new Destination.Target().Read(); }
            """));
        test("A return callback respects exception filters and finally", () =>
        {
            var host = f.Revision("""
                using System;
                public class Model {
                    public static int Count;
                    public static int Compute(int n) {
                        try {
                            if (n < 0) throw new ArgumentException();
                            return n;
                        } catch (ArgumentException) when (n == -1) { return 5; }
                        finally { Count++; }
                    }
                }
                """);
            using var r = MixinRuntime.Load(host, twice);
            Check(Equals(Fixture.Call(r, "Compute", -1), 10), "filtered result");
            try { Fixture.Call(r, "Compute", -2); throw new Exception("exception swallowed"); }
            catch (ArgumentException) {}
            Check(Equals(r.Host.GetType("Model")!.GetField("Count")!.GetValue(null), 2), "finally count");
        });
    }
}
