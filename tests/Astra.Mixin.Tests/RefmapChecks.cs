using System.Text;
using System.Text.Json.Nodes;
using Astra.Mixin.Generator;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Astra.Mixin.Tests;

internal static class RefmapChecks
{
    private const string Dev = """
        namespace Dev;
        public class Gauge { private int Secret = 40; public int Quote(int n) => n; }
        public class Meter
        {
            public int Value = 3;
            private int Secret = 20;
            public int Scale(int n) => Value * n;
            public int Quote(int n) => Scale(n) + Value;
            public int Quote(string s) => s.Length + 100;
            public int Twin(int n) => n;
            public static int Read(Meter m) => m.Value;
            public static Meter Echo(Meter m) => m;
            public class Cart {
                public int Amount = 3;
                public void Add(int n) => Amount += n;
            }
            public static Cart[] Batch(Cart cart) => [cart];
            public int Buy(int n) { var cart = new Cart(); cart.Add(n); cart.Amount = n+4; return cart.Amount; }
        }
        """;
    private const string Ship = """
        namespace Ship;
        public class X { private int d = 40; public int g(int n) => n; }
        public class Z
        {
            public int p = 3;
            private int w = 20;
            public int f(int n) => p * n;
            public int a(int n) => f(n) + p;
            public int b(string s) => s.Length + 100;
            public int t(int n) => n;
            public static int r(Z m) => m.p;
            public static Z e(Z m) => m;
            public class C {
                public int x = 3;
                public void u(int n) => x += n;
            }
            public static C[] v(C cart) => [cart];
            public int h(int n) { var cart = new C(); cart.u(n); cart.x = n+4; return cart.x; }
        }
        """;
    private const string Names = """
        {
          "format": 1, "environment": "ship", "types": [{
            "assembly": "MappedHost", "source": "Dev.Meter", "target": "Ship.Z",
            "fields": [{"source":"Value","target":"p"},{"source":"Secret","target":"w"}],
            "methods": [
              {"source":"Scale","target":"f"},
              {"source":"Quote","target":"a","parameters":["System.Int32"]},
              {"source":"Quote","target":"b","parameters":["System.String"]},
              {"source":"Twin","target":"t"},
              {"source":"Read","target":"r"},
              {"source":"Echo","target":"e"}
            ]
          }]
        }
        """;
    private const string Basic = """
        [ModifyReturnValue("Quote", ParameterTypes=new[] {typeof(int)})]
        public static int Plus(int value) => value + 1;
        """;
    private const string NestedMap = """
        {"format":1,"environment":"ship","types":[
          {"assembly":"MappedHost","source":"Dev.Meter+Cart","target":"Ship.Z+C",
           "fields":[{"source":"Amount","target":"x"}],"methods":[{"source":"Add","target":"u"}]},
          {"assembly":"MappedHost","source":"Dev.Meter","target":"Ship.Z",
           "methods":[{"source":"Buy","target":"h"},{"source":"Batch","target":"v"}]}
        ]}
        """;
    private const string CartOperations = """
        [ModifyReceiver(nameof(Meter.Buy), typeof(Meter.Cart), nameof(Meter.Cart.Add))]
        public static Meter.Cart Select(Meter.Cart c, int n) => n == 3 ? new Meter.Cart() : c;
        [WrapWithCondition(nameof(Meter.Buy), typeof(Meter.Cart), nameof(Meter.Cart.Add))]
        public static bool Add(Meter.Cart c, int n) => n > 1;
        [WrapWithCondition(nameof(Meter.Buy), typeof(Meter.Cart), nameof(Meter.Cart.Amount), FieldAccess.Write)]
        public static bool CanSet(Meter.Cart c, int n) => n == 8;
        [ModifyReceiver(nameof(Meter.Buy), typeof(Meter.Cart), nameof(Meter.Cart.Amount), FieldAccess.Read)]
        public static Meter.Cart Read(Meter.Cart c) => new Meter.Cart { Amount = Meter.Batch(c)[0].Amount * 2 };
        """;
    private const string Calls = """
        [Inject(nameof(Meter.Quote), At.Return, ParameterTypes=new[] {typeof(int)}, CaptureInstance=true)]
        public static void Plus(Meter m, CallbackInfo<int> result) =>
            result.ReturnValue += m.Value + Meter.Read(m) + m.Scale(2);
        """;
    private const string Stub = """
        [Shadow("Secret")] private int secret;
        [Shadow(Prefix = "Call_")] private int Call_Scale(int n) => throw new NotSupportedException();
        [ModifyReturnValue("Quote", ParameterTypes=new[] {typeof(int)})]
        private int Apply(int result) => result + secret + Call_Scale(1);
        """;
    private const string Hook = """
        [Inject("Quote", At.Invoke, Owner=typeof(Meter), Member="Scale",
            ParameterTypes=new[] {typeof(int)}, CaptureInstance=true)]
        [AlsoAt(At.Field, Owner=typeof(Meter), Member="Value")]
        public static void Observe(Meter m) => m.Value++;
        """;

    private sealed class MappingPolicy : IMixinConfigPlugin
    {
        public string Id => "ship.policy";
        public MixinVote ShouldApplyMixin(MixinContext context, MixinCandidate candidate) =>
            new(context.MappingEnvironment == "ship" && candidate.TargetType == "Ship.Z", "check deployment name");
    }

    private sealed class Input(string path, string text) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text, Encoding.UTF8);
    }

    private sealed class World
    {
        private readonly Fixture _f;
        private readonly MetadataReference _reference;
        public string Host { get; }
        public string Development { get; }
        private int _sequence;

        public World(Fixture f, string folder)
        {
            _f = f;
            Host = f.Component(folder + "-production", "MappedHost", Ship);
            Development = f.Component(folder + "-development", "MappedHost", Dev);
            _reference = MetadataReference.CreateFromImage(File.ReadAllBytes(Development));
        }

        public string Build(string body, string? input = Names, string? extra = null, string? diagnostic = null,
            string? helper = null, string additional = "")
        {
            string name = "MappedPlugin" + _sequence++;
            var compilation = _f.Compile(name, $$"""
                using Astra.Mixin;
                using System;
                using Dev;
                [Mixin(typeof(Meter){{additional}})]
                public sealed class Patch
                {
                   {{body}}
                }
                {{helper}}
                """).AddReferences(_reference);
            var files = new List<AdditionalText>();
            if (input != null) files.Add(new Input("primary.astra-map.json", input));
            if (extra != null) files.Add(new Input("extra.astra-map.json", extra));
            var driver = CSharpGeneratorDriver.Create([new RefmapGenerator().AsSourceGenerator(),
                new BridgeGenerator().AsSourceGenerator()], additionalTexts: files);
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            if (diagnostic != null)
            {
                Equal(diagnostic, string.Join(",", diagnostics.Select(d => d.Id)));
                return "";
            }
            if (diagnostics.Length > 0) throw new Exception(string.Join("\n", diagnostics));
            using var bytes = new MemoryStream();
            var result = output.Emit(bytes);
            if (!result.Success) throw new Exception(string.Join("\n", result.Diagnostics));
            return _f.TemporaryFile(name + ".dll", bytes.ToArray());
        }

        public WeaveRequest Request(string plugin) => new(Host, [plugin], []) { MappingEnvironment = "ship" };
        public WeaveResult Apply(string body) => MixinWeaver.Weave(Request(Build(body)));
        public string FileFor(string json) => _f.TemporaryFile($"test-{_sequence++}.json", Encoding.UTF8.GetBytes(json));
    }

    private static void Equal(object expected, object? actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}.");
    }

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MixinException e) when (e.Code == code) { return; }
        throw new Exception($"Expected {code}.");
    }

    private static int Run(WeaveResult image, string method = "a", object? arg = null)
    {
        using var runtime = new MixinRuntime(image);
        var type = runtime.Host.GetType("Ship.Z", true)!;
        var receiver = Activator.CreateInstance(type);
        return (int)type.GetMethod(method)!.Invoke(receiver, [arg ?? 2])!;
    }

    internal static WeaveResult ForVerification(Fixture f)
    {
        var world = new World(f, "refmap-il");
        var request = world.Request(world.Build(Calls));
        return MixinWeaver.Weave(request with { ModPaths = [.. request.ModPaths, world.Build(CartOperations, NestedMap)] });
    }

    internal static void Register(Fixture f, Action<string, Action> test)
    {
        var w = new World(f, "refmap");
        string mod = w.Build(Basic);
        test("Inferred members and constructor factories keep their binding through renaming", () =>
        {
            var input = w.Build("""
                [ModifyReturnValue("Quote", ParameterTypes=new[]{ typeof(int) })]
                public static int Edit(int result, int n) {
                    var m = Access.Make();
                    return result + Access.GetSecret(m) + Access.InvokeScale(m, n) + Access.CallRead(m);
                }
                """, helper: """
                public static partial class Access {
                    [Invoker(Constructors.Instance)] public static partial Meter Make();
                    [Accessor] public static partial int GetSecret(Meter m);
                    [Invoker] public static partial int InvokeScale(Meter m, int n);
                    [Invoker(typeof(Meter))] public static partial int CallRead(Meter m);
                }
                """);
            Equal(38, Run(MixinWeaver.Weave(w.Request(input))));
            var missing = f.Component("factory-missing", "MappedHost",
                Ship.Replace("public int p = 3;", "private Z(int n) {} public int p = 3;"));
            Reject("AM313", () => MixinWeaver.Weave(w.Request(input) with { HostPath = missing }));
        });
        var request = w.Request(mod);
        string json = Refmaps.Extract(mod);
        static JsonObject Obj(string value) => JsonNode.Parse(value)!.AsObject();
        JsonObject Map() => Obj(json);
        static PlanSnapshot Read(WeaveResult result) => PlanSnapshot.Parse(result.Snapshot().ToJson());

        test("Nested maps preserve method receivers, guards, field directions and vector signatures", () =>
        {
            var plugin = w.Build(CartOperations, NestedMap);
            var mapped = MixinWeaver.Weave(w.Request(plugin));
            var dev = MixinWeaver.Weave(w.Development, plugin);
            using var runtime = new MixinRuntime(dev);
            var type = runtime.Host.GetType("Dev.Meter", true)!;
            var instance = Activator.CreateInstance(type);
            foreach (var (n, expected) in new[] { (1, 6), (2, 10), (3, 6), (4, 16) })
            {
                Equal(expected, type.GetMethod("Buy")!.Invoke(instance, [n]));
                Equal(expected, Run(mapped, "h", n));
            }
            Equal(true, Read(mapped).Refmaps.Single().Entries.Any(e => e.Target ==
                "static [MappedHost]Ship.Z+C[] [MappedHost]Ship.Z::v([MappedHost]Ship.Z+C)"));
            var stale = f.Component("nested-signature", "MappedHost",
                Ship.Replace("void u(int n) => x += n", "void u(long n) => x += (int)n"));
            Reject("AM293", () => MixinWeaver.Weave(w.Request(plugin) with { HostPath = stale }));
        });
        test("A nested class can itself be a renamed target", () =>
        {
            var plugin = w.Build("""
                [WrapWithCondition("Buy", typeof(Meter.Cart), "Amount", FieldAccess.Write)]
                public static bool Keep(Meter.Cart c, int n) => false;
                """, NestedMap,
                helper: """
                [Mixin(typeof(Meter.Cart))]
                public sealed class Extra {
                    [Inject("Add", At.Return, CaptureInstance=true)]
                    public static void Log(Meter.Cart c, CallbackRef callback) => c.Amount += 10;
                }
                """);
            var result = MixinWeaver.Weave(w.Request(plugin));
            Equal(true, Read(result).Selections.Any(s => s.TargetType == "Ship.Z/C" && s.Method == "u"));
            Equal(15, Run(result, "h"));
        });
        test("Refmap generator infers type identities, staticness and signatures", () =>
        {
            var entries = Read(MixinWeaver.Weave(request)).Refmaps.Single().Entries;
            Equal(9, entries.Length);
            Equal(true, entries.Any(e => e.Source == "static [MappedHost]Dev.Meter [MappedHost]Dev.Meter::Echo([MappedHost]Dev.Meter)" &&
                e.Target == "static [MappedHost]Ship.Z [MappedHost]Ship.Z::e([MappedHost]Ship.Z)"));
        });
        test("Planning policy receives deployed class names and the effective embedded or external mapping", () =>
        {
            var selected = request with { ConfigPlugins = [() => new MappingPolicy()] };
            var external = selected with { MappingEnvironment = null, RefmapPaths = [w.FileFor(json)] };
            foreach (var item in new[] { selected, external })
            {
                var result = MixinWeaver.Weave(item);
                Equal(10, Run(result));
                Equal("Ship.Z", Read(result).Environment.Decisions.Single().Candidate.TargetType);
            }
            var dev = selected with { HostPath = w.Development, MappingEnvironment = null };
            Equal(false, Read(MixinWeaver.Weave(dev)).Environment.Decisions.Single().Apply);
        });
        test("One compiled plugin binds to either development or deployment names", () =>
        {
            var original = File.ReadAllBytes(mod);
            var noMap = MixinWeaver.Weave(w.Development, mod);
            Equal(0, noMap.Refmaps.Count);
            Equal(true, original.SequenceEqual(noMap.Mods[0].Bytes.ToArray()));
            var mapped = MixinWeaver.Weave(request);
            Equal(10, Run(mapped));
            Equal(102, Run(mapped, "b", "XZ"));
            Equal(true, File.ReadAllBytes(mod).SequenceEqual(original));
            Equal(false, original.SequenceEqual(mapped.Mods[0].Bytes.ToArray()));
        });
        test("Mapped field, instance call, static call and method parameter", () => Equal(21, Run(w.Apply(Calls))));
        test("Expression definitions remap exact members while the captured pattern keeps its aliases", () =>
            Equal(6, Run(w.Apply("""
                [Definition("rate", Type=typeof(Meter), Field=nameof(Meter.Value))]
                [Definition("multiply", Type=typeof(Meter), Method=nameof(Meter.Scale), ParameterTypes=new[] { typeof(int) })]
                [ModifyExpressionValue(nameof(Meter.Quote), ParameterTypes=new[] { typeof(int) })]
                [Expression("@(this.multiply(?)) + this.rate")]
                public static int Half(int n) => n / 2;
                """))));
        test("Mapped method shadows and private fields retain host context", () => Equal(32, Run(w.Apply(Stub))));
        test("Mapped Shadow aliases fall back to the actual private field", () =>
            Equal(32, Run(w.Apply(Stub.Replace("Shadow(\"Secret\")", "Shadow(\"Old\", Aliases=new[]{\"Secret\"})")))));
        test("Mapped overwrite selects the correct overload", () =>
            Equal(12, Run(w.Apply("""[Overwrite("Quote")] private int Replace(int x) => 10+x;"""))));
        test("Mapped AlsoTarget uses each method's own signature", () =>
        {
            var result = w.Apply("[AlsoTarget(\"Twin\")]\n" + Basic);
            Equal(10, Run(result));
            Equal(3, Run(result, "t"));
        });
        test("Mapped field redirect changes a read using a translated receiver", () =>
            Equal(11, Run(w.Apply("""
                [Redirect("Quote", typeof(Meter), "Value", FieldAccess.Read, ParameterTypes=new[]{typeof(int)})]
                public static int Get(Meter m) => m.Value + 2;
                """))));
        test("Mapped invocation redirect preserves call arguments", () =>
            Equal(8, Run(w.Apply("""
                [Redirect("Quote", typeof(Meter), "Scale", ParameterTypes=new[]{typeof(int)})]
                public static int Scale(Meter m, int n) => m.Value + n;
                """))));
        test("Mapped Slice boundaries and ModifyArg bind to the original IL", () =>
            Equal(12, Run(w.Apply("""
                [Slice(FromOwner=typeof(Meter), From="Scale", ToOwner=typeof(Meter), To="Value", ToKind=At.Field)]
                [ModifyArg("Quote", typeof(Meter), "Scale", 0, ParameterTypes=new[]{typeof(int)})]
                public static int Change(int n) => n+1;
                """))));
        test("Named slices and their member predicates are remapped independently", () =>
        {
            var result = w.Apply("""
                [Slice(Id="before", ToOwner=typeof(Meter), To="Scale")]
                [Slice(Id="after", FromOwner=typeof(Meter), From="Value", FromKind=At.Field)]
                [Inject("Quote", At.Invoke, Owner=typeof(Meter), Member="Scale", Slice="before",
                    ParameterTypes=new[]{typeof(int)}, CaptureInstance=true, Require=2)]
                [AlsoAt(At.Field, Owner=typeof(Meter), Member="Value", Slice="after")]
                public static void Observe(Meter m) => m.Value++;
                """);
            var rows = Read(result).Selections.Single().Slices;
            Equal(true, rows.Single(s => s.Id == "before").To!.Contains("Ship.Z::f"));
            Equal(true, rows.Single(s => s.Id == "after").From!.Contains("Ship.Z::p"));
            Equal(13, Run(result));
        });
        test("Mapped AlsoAt covers calls and fields", () =>
            Equal(13, Run(w.Apply(Hook.Replace("CaptureInstance=true", "CaptureInstance=true, Require=2")))));
        test("Mapped custom parameter in a selector and generic callback result", () =>
        {
            using var runtime = new MixinRuntime(w.Apply("""
                [Inject("Echo", At.Return, ParameterTypes = new[] {typeof(Meter)})]
                public static void Edit(CallbackInfo<Meter> result) => result.ReturnValue.Value++;
                """));
            var target = runtime.Host.GetType("Ship.Z")!;
            object boxed = target.GetMethod("e")!.Invoke(null, [Activator.CreateInstance(target)])!;
            Equal(4, target.GetField("p")!.GetValue(boxed));
        });
        test("Generated accessors and invokers use deployment names", () =>
        {
            var bridge = w.Build("""
                [Inject("Quote", At.Return, ParameterTypes=new[]{typeof(int)}, CaptureInstance=true)]
                public static void Edit(Meter m, CallbackInfo<int> result) => result.ReturnValue = Access.Read(m)+Access.Compute(m,2);
                """, helper: """
                public static partial class Access
                {
                    [Accessor("Secret")] public static partial int Read(Meter m);
                    [Invoker("Scale")] public static partial int Compute(Meter m, int n);
                }
                """);
            Equal(26, Run(MixinWeaver.Weave(w.Request(bridge))));
        });

        test("A single mixed class maps method and shadow names separately for both targets", () =>
        {
            var map = Obj(Names);
            map["types"]!.AsArray().Add(JsonNode.Parse("""
                {"assembly":"MappedHost","source":"Dev.Gauge","target":"Ship.X",
                "fields":[{"source":"Secret","target":"d"}],"methods":[{"source":"Quote","target":"g"}]}
                """));
            var both = w.Build("""
                [Shadow("Secret")] private int secret;
                [ModifyReturnValue("Quote", ParameterTypes=new[]{typeof(int)})]
                private int Edit(int n) => n + secret;
                """, input: map.ToJsonString(), additional: ",typeof(Gauge)");
            var image = MixinWeaver.Weave(w.Request(both));
            var plan = Read(image);
            Equal("a,g", string.Join(",", plan.Selections.Select(x => x.Method).Order()));
            Equal(29, Run(image));
            using var r = new MixinRuntime(image);
            var x = r.Host.GetType("Ship.X", true)!;
            Equal(42, x.GetMethod("g")!.Invoke(Activator.CreateInstance(x), [2]));
        });
        test("Mapped field setters and static invokers use the deployed signatures", () =>
        {
            var bridge = w.Build("""
                [Inject("Quote", At.Return, ParameterTypes=new[]{typeof(int)}, CaptureInstance=true)]
                public static void Edit(Meter m, CallbackInfo<int> result)
                {
                    Access.Set(m, 15);
                    result.ReturnValue = Access.Read(m) + Access.Get(m);
                }
                """, helper: """
                public static partial class Access
                {
                    [Accessor("Secret")] public static partial void Set(Meter m, int n);
                    [Accessor("Secret")] public static partial int Read(Meter m);
                    [Invoker(typeof(Meter), "Read")] public static partial int Get(Meter m);
                }
                """);
            Equal(18, Run(MixinWeaver.Weave(w.Request(bridge))));
        });
        test("A host changing its private field to readonly blocks a reachable generated setter", () =>
        {
            var bridge = w.Build("""
                [Inject("Quote", At.Return, ParameterTypes=new[]{typeof(int)}, CaptureInstance=true)]
                public static void Edit(Meter m, CallbackInfo<int> result) => Access.Set(m, 4);
                """, helper: """
                public static partial class Access
                {
                    [Accessor("Secret")] public static partial void Set(Meter m, int n);
                }
                """);
            var upgraded = f.Component("readonly-shop", "MappedHost", Ship.Replace("private int w", "private readonly int w"));
            Reject("AM313", () => MixinWeaver.Weave(w.Request(bridge) with { HostPath = upgraded }));
        });
        test("Multiple embedded environments require an explicit choice", () =>
        {
            var many = w.Build(Basic, Names, Names.Replace("\"ship\"", "\"trial\""));
            Reject("AM291", () => Refmaps.Extract(many));
            Equal("trial", Obj(Refmaps.Extract(many, "trial"))["environment"]!.GetValue<string>());
            Equal(10, Run(MixinWeaver.Weave(w.Request(many))));
        });
        test("No map is selected implicitly on a renamed host", () =>
            Reject("AM112", () => MixinWeaver.Weave(w.Host, mod)));
        test("Unknown environment is rejected at extraction", () =>
            Reject("AM291", () => Refmaps.Extract(mod, "trial")));
        test("Map-free plugin has nothing to extract", () =>
            Reject("AM291", () => Refmaps.Extract(w.Build(Basic, null))));
        test("Explicit environment requires at least one mapping", () =>
            Reject("AM291", () => MixinWeaver.Weave(w.Request(w.Build(Basic, null)))));
        test("Unknown environment is rejected during weaving", () =>
            Reject("AM291", () => MixinWeaver.Weave(request with { MappingEnvironment = "trial" })));
        test("External mapping cannot be applied twice", () =>
        {
            var file = w.FileFor(json);
            Reject("AM291", () => MixinWeaver.Weave(request with { RefmapPaths = [file, file] }));
        });
        test("Mapping file must be readable", () =>
            Reject("AM290", () => MixinWeaver.Weave(request with { RefmapPaths = [mod + ".missing"] })));
        test("Overloaded method selector needs an exact signature", () =>
            Reject("AM294", () => w.Apply(Basic.Replace(", ParameterTypes=new[] {typeof(int)}", ""))));
        test("Optional selector cannot conceal a stale mapping", () =>
        {
            var plugin = w.Build(Basic.Replace("ParameterTypes=", "Require=0, ParameterTypes="),
                Names.Replace("\"target\":\"f\"", "\"target\":\"absent\""));
            Reject("AM293", () => MixinWeaver.Weave(w.Request(plugin)));
        });
        test("Direct call must agree with deployment map descriptor", () =>
        {
            var plugin = w.Build(Calls);
            var doc = Obj(Refmaps.Extract(plugin));
            var methods = doc["types"]![0]!["methods"]!.AsArray();
            methods.Single(m => (string?)m!["source"] == "Scale")!["source"] = "OriginalScale";
            methods.Single(m => (string?)m!["source"] == "Read")!["source"] = "Scale";
            Reject("AM295", () => MixinWeaver.Weave(w.Request(plugin) with { RefmapPaths = [w.FileFor(doc.ToJsonString())] }));
        });
        test("External mapping works for an independently compiled map-free plugin", () =>
        {
            var plugin = w.Build(Basic, null);
            var doc = Map();
            doc["mod"] = Path.GetFileNameWithoutExtension(plugin);
            Equal(10, Run(MixinWeaver.Weave(w.Request(plugin) with
            {
                MappingEnvironment = null,
                RefmapPaths = [w.FileFor(doc.ToJsonString())]
            })));
        });
        test("Formatting and map row order do not affect binaries or plans", () =>
        {
            var doc = Map();
            var fields = doc["types"]![0]!["fields"]!.AsArray();
            fields.Add(fields[0]!.DeepClone());
            fields.RemoveAt(0);
            Equal(Read(MixinWeaver.Weave(request)).ToJson(), Read(MixinWeaver.Weave(request with
            {
                RefmapPaths = [w.FileFor(doc.ToJsonString())]
            })).ToJson());
        });
        test("Environment-only drift requires review even when plugin bytes are identical", () =>
        {
            var doc = Map();
            doc["environment"] = "trial";
            var trial = Read(MixinWeaver.Weave(request with
            {
                MappingEnvironment = null,
                RefmapPaths = [w.FileFor(doc.ToJsonString())]
            }));
            var original = Read(MixinWeaver.Weave(request));
            Equal(original.Mods[0].Sha256, trial.Mods[0].Sha256);
            var audit = trial.CompareTo(original);
            Equal(AuditStatus.Review, audit.Status);
            Equal("AM296", string.Join(",", audit.Findings.Select(f => f.Code)));
        });

        void InvalidFile(string reason, string code, Action<JsonObject> edit) =>
            test("Refmap rejects " + reason, () =>
            {
                var doc = Map();
                edit(doc);
                var file = w.FileFor(doc.ToJsonString());
                Reject(code, () => MixinWeaver.Weave(request with { RefmapPaths = [file] }));
            });
        static JsonNode Type(JsonObject doc) => doc["types"]![0]!;
        static JsonNode Field(JsonObject doc) => Type(doc)["fields"]![0]!;
        static JsonNode Method(JsonObject doc) => Type(doc)["methods"]![0]!;
        InvalidFile("an unknown property", "AM290", m => m["unused"] = 123);
        InvalidFile("an unsupported format", "AM290", m => m["format"] = 2);
        InvalidFile("missing plugin", "AM290", m => m.Remove("mod"));
        InvalidFile("an empty types list", "AM290", m => m["types"] = new JsonArray());
        InvalidFile("null type entry", "AM290", m => m["types"]![0] = null);
        InvalidFile("null field entry", "AM290", m => Type(m)["fields"]![0] = null);
        InvalidFile("null method entry", "AM290", m => Type(m)["methods"]![0] = null);
        InvalidFile("null parameter", "AM290", m => Method(m)["parameters"]![0] = null);
        InvalidFile("non-CLR parameter", "AM290", m => Method(m)["parameters"]![0] = "int");
        InvalidFile("void field", "AM290", m => Field(m)["type"] = "System.Void");
        InvalidFile("invalid target type", "AM290", m => Type(m)["target"] = "Ship..Z");
        InvalidFile("duplicate type", "AM290", m => m["types"]!.AsArray().Add(Type(m).DeepClone()));
        InvalidFile("duplicate field destination", "AM290", m => Field(m)["target"] = "p");
        InvalidFile("duplicate method", "AM290", m => Type(m)["methods"]!.AsArray().Add(Method(m).DeepClone()));
        InvalidFile("a different plugin", "AM291", m => m["mod"] = "Other");
        InvalidFile("a different environment", "AM291", m => m["environment"] = "trial");
        InvalidFile("another assembly", "AM292", m => Type(m)["assembly"] = "Unknown");
        InvalidFile("absent deployment type", "AM292", m => Type(m)["target"] = "Ship.Unknown");
        InvalidFile("field type drift", "AM293", m => Field(m)["type"] = "System.Int64");
        InvalidFile("field staticness drift", "AM293", m => Field(m)["static"] = true);
        InvalidFile("method result drift", "AM293", m => Method(m)["returns"] = "System.Int32");
        InvalidFile("method parameter drift", "AM293", m => Method(m)["parameters"]![0] = "System.Int32");
        InvalidFile("method staticness drift", "AM293", m => Method(m)["static"] = false);

        void BadPlan(string name, Func<RefmapReport, RefmapReport> mutate) =>
            test("Refmap plan rejects " + name, () =>
            {
                var snapshot = Read(MixinWeaver.Weave(request));
                snapshot.Refmaps[0] = mutate(snapshot.Refmaps[0]);
                Reject("AM160", () => PlanSnapshot.Parse(snapshot.ToJson()));
            });
        BadPlan("environment drift", r => r with { Environment = "another" });
        BadPlan("a stale output hash", r => r with { OutputSha256 = r.OriginalSha256 });
        BadPlan("an invalid input hash", r => r with { OriginalSha256 = "x" });
        BadPlan("a deleted entry", r => r with { Entries = r.Entries[1..] });
        BadPlan("an edited destination", r => r with
        {
            Entries = [r.Entries[0] with { Target = "Other" }, .. r.Entries[1..]]
        });
        test("Plan requires the new refmap list", () =>
        {
            var doc = Obj(Read(MixinWeaver.Weave(request)).ToJson());
            doc.Remove("Refmaps");
            Reject("AM160", () => PlanSnapshot.Parse(doc.ToJsonString()));
        });
        test("Plan rejects duplicate plugin maps", () =>
        {
            var plan = Read(MixinWeaver.Weave(request));
            var duplicate = plan with { Refmaps = [.. plan.Refmaps, .. plan.Refmaps] };
            Reject("AM160", () => PlanSnapshot.Parse(duplicate.ToJson()));
        });

        void BadSource(string reason, string code, string input, string? extra = null) =>
            test("Mapping generator diagnoses " + reason, () => w.Build(Basic, input, extra, code));
        BadSource("duplicate environment", "ASG004", Names, Names);
        BadSource("mismatched nested parent", "ASG004", NestedMap.Replace("Ship.Z+C", "Ship.X+C"));
        BadSource("flattened nested name", "ASG004", NestedMap.Replace("Ship.Z+C", "Ship.C"));
        BadSource("empty nested component", "ASG004", NestedMap.Replace("Ship.Z+C", "Ship.Z+"));
        BadSource("invalid environment", "ASG004", Names.Replace("\"ship\"", "\"a b\""));
        BadSource("malformed JSON", "ASG004", "{");
        BadSource("unknown format version", "ASG004", Names.Replace("\"format\": 1", "\"format\": 5"));
        BadSource("duplicate field destinations", "ASG004", Names.Replace("\"w\"", "\"p\""));
        BadSource("missing development assembly", "ASG005", Names.Replace("MappedHost", "OtherHost"));
        BadSource("missing development class", "ASG005", Names.Replace("Dev.Meter", "Dev.NotFound"));
        BadSource("missing development field", "ASG005", Names.Replace("\"Value\"", "\"Price\""));
        BadSource("missing development method", "ASG005", Names.Replace("\"Scale\"", "\"Price\""));
        BadSource("overload ambiguity", "ASG005", Names.Replace(",\"parameters\":[\"System.Int32\"]", ""));
        BadSource("incomplete overload set", "ASG005", Names.Replace(
            "{\"source\":\"Quote\",\"target\":\"b\",\"parameters\":[\"System.String\"]},", ""));
        BadSource("incorrect parameter types", "ASG005", Names.Replace("System.Int32", "System.UInt32"));
    }
}
