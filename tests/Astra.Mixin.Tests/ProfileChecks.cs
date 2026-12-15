using System.Text.Json;
using System.Text.Json.Nodes;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class ProfileChecks
{
    private static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception(what);
    }

    private static MixinException Reject(string code, Action run)
    {
        try { run(); }
        catch (MixinException e) when (e.Code == code) { return e; }
        throw new Exception($"Expected {code}");
    }

    internal static void Register(Fixture f, Action<string, Action> test)
    {
        string root = Path.GetDirectoryName(f.Host)!;
        string Save(string file, object data)
        {
            var path = Path.Combine(root, file);
            File.WriteAllText(path, data as string ?? JsonSerializer.Serialize(data));
            return path;
        }
        string Setup(string[] plugins, string[]? features = null, string[]? disabled = null) =>
            Save("profile.json", new { schema = 1, plugins, features = features ?? [], disabled = disabled ?? [] });
        static object Manifest(string id, string assembly, string mixin, string version = "1.0.0") =>
            new { schema = 1, id, version, assembly = assembly + ".dll", mixins = new[] { new { id = mixin } } };
        const string times = "times.json", plus = "plus.json";
        const string doubleIt = """[ModifyReturnValue("Compute")] public static int Double(int n) => n * 2;""";
        const string add = """[ModifyReturnValue("Compute")] public static int Plus(int n) => n + 3;""";
        var z = f.Plugin(doubleIt, ", Id = \"z\"", "ZTimes");
        var a = f.Plugin(add, ", Id = \"a\"", "APlus");
        string Pair(string version = "1.10.0", string mod = "APlus", bool optional = false)
        {
            Save(times, Manifest("times", "ZTimes", "z", version));
            var entry = JsonSerializer.SerializeToNode(Manifest("plus", mod, "a"))!;
            entry[optional ? "optional" : "requires"] = JsonNode.Parse("""{"times":{"min":"1.9.0","maxExclusive":"2.0.0"}}""");
            Save(plus, entry);
            return Setup([plus, times]);
        }
        WeaveRequest Request(string file) => new(f.Host, [], []) { ProfilePath = file };
        WeaveResult Apply(string file) => MixinWeaver.Weave(Request(file));
        static int Run(WeaveResult result)
        {
            using var runtime = new MixinRuntime(result);
            return (int)Call(runtime, "Compute", 4)!;
        }
        static PlanSnapshot Parse(WeaveResult result) => PlanSnapshot.Parse(result.Snapshot().ToJson());

        test("Same-named manifests identify the failing relative path and JSON field", () =>
        {
            Directory.CreateDirectory(Path.Combine(root, "good"));
            Directory.CreateDirectory(Path.Combine(root, "broken"));
            Save("good/astra.mod.json", Manifest("times", "ZTimes", "z"));
            Save("broken/astra.mod.json", """{"schema":"oops"}""");
            var profile = Setup(["good/astra.mod.json", "broken/astra.mod.json"]);
            var error = Reject("AM240", () => PluginProfile.Resolve(profile));
            Check(error.Message.Contains("broken/astra.mod.json") && error.Message.Contains("$.schema") &&
                !error.Message.Contains(root), "ambiguous manifest path");
        });

        test("Profile orders equal-priority handlers by actual dependency", () =>
        {
            var result = Apply(Pair());
            Check(Run(result) == 13 && result.Hooks.Select(h => h.Id).SequenceEqual(["z", "a"]), "5*2+3");
            Check(Parse(result).Profile!.LoadOrder is ["times", "plus"], "order");
            var raw = MixinWeaver.Weave(f.Host, z, a);
            Check(Run(raw) == 16 && Parse(raw).Profile == null, "legacy tie order");
        });
        test("Profile has no effect on explicit priority or order", () =>
        {
            f.Plugin(add, ", Id = \"a\", Priority = 10", "PHigh");
            f.Plugin(add.Replace(")]", ", Order = -1)]"), ", Id = \"a\"", "PFirst");
            Check(Run(Apply(Pair(mod: "PHigh"))) == 16, "priority");
            Check(Run(Apply(Pair(mod: "PFirst"))) == 16, "order");
        });
        test("Profile order includes unique field initializers", () =>
        {
            foreach (string id in new[] { "a", "z" })
            {
                f.Build("Init" + id, $$"""
                    using Astra.Mixin;
                    [Mixin(typeof(Model), Id = "{{id}}")]
                    public class Init {
                        [Unique] private int bonus = 3;
                        [ModifyReturnValue("Instance")] private int Read(int n) => n + bonus;
                    }
                    """);
                Save(id + ".json", new
                {
                    schema = 1,
                    id,
                    version = "1.0.0",
                    assembly = "Init" + id + ".dll",
                    before = id == "z" ? new[] { "a" } : [],
                    mixins = new[] { new { id } }
                });
            }
            var plan = Parse(Apply(Setup(["a.json", "z.json"])));
            Check(plan.Constructors.Single().Initializers.Select(i => i.Id).SequenceEqual(["z", "a"]), "store order");
            Array.Reverse(plan.Constructors.Single().Initializers);
            Reject("AM160", () => PlanSnapshot.Parse(plan.ToJson()));
        });
        test("Profile order and output are invariant across file order and concurrent runs", () =>
        {
            var plan = Apply(Pair()).Snapshot().ToJson();
            var file = Setup([times, plus]);
            Check(!plan.Contains(root, StringComparison.Ordinal), "absolute path");
            Parallel.For(0, 6, _ => Check(Apply(file).Snapshot().ToJson() == plan, "order changed"));
            Check(MixinWeaver.Audit(Request(file), PlanSnapshot.Parse(plan)).Status == AuditStatus.Ready, "review");
        });
        test("Profile-only version drift is reviewable without a DLL change", () =>
        {
            var plan = Parse(Apply(Pair()));
            var request = Request(Pair("1.11.0"));
            var result = MixinWeaver.Weave(request);
            Check(result.Host.Sha256 == plan.OutputSha256, "unexpected IL drift");
            foreach (var audit in new[] { result.Snapshot().CompareTo(plan), MixinWeaver.Audit(request, plan) })
                Check(audit is { Status: AuditStatus.Review, ComparedToBaseline: true, Profile: not null } &&
                    audit.Findings is [{ Code: "AM248" }], audit.ToJson());
        });
        test("Profile filters classes before selector validation, including inside an active DLL", () =>
        {
            f.Build("Part", """
                using Astra.Mixin;
                [Mixin(typeof(Model))] public static class Ok {
                    [ModifyReturnValue("Compute")] public static int Twice(int n) => n * 2;
                }
                [Mixin(typeof(Model), Id="broken")] public static class Broken {
                    [ModifyReturnValue("Missing")] public static int Bad(int n) => n;
                }
                """);
            Save("part.json", """
                {"schema":1,"id":"part","assembly":"Part.dll","version":"1.0.0",
                 "mixins":[{"id":"broken","feature":"extra"},{"id":"Part/Ok"}]}
                """);
            var result = Apply(Setup(["part.json"]));
            Check(Run(result) == 10 && Parse(result).Profile!.Plugins[0].Mixins.Last().Status == MixinStatus.FeatureOff, "skipped");
            Reject("AM120", () => Apply(Setup(["part.json"], ["extra"])));
            Save("part.json", Manifest("part", "Part", "Part/Ok"));
            Reject("AM245", () => Apply(Setup(["part.json"])));
        });
        test("Inactive DLLs may be absent and zero active mods preserve the input", () =>
        {
            Save("absent.json", Manifest("absent", "Missing", "missing"));
            var result = Apply(Setup(["absent.json"], disabled: ["absent"]));
            Check(result.Mods.Count == 0 && result.Host.Sha256 == result.OriginalSha256 &&
                Parse(result).Profile!.Plugins.Single().Mixins[0].Status == MixinStatus.Disabled, "empty");
            var file = Setup(["absent.json"]);
            Check(PluginProfile.Resolve(file).LoadOrder is ["absent"], "metadata-only resolve");
            Reject("AM245", () => Apply(file));
        });
        test("Plugin ID matches but assembly identity differs", () =>
        {
            File.Copy(z, Path.Combine(root, "Wrong.dll"));
            Save("wrong.json", Manifest("times", "Wrong", "z"));
            Reject("AM245", () => Apply(Setup(["wrong.json"])));
        });
        test("An inactive plugin cannot return as an assembly dependency", () =>
        {
            var lib = f.Component("indirect", "Hidden", "public static class Shared { public static int Get() => 3; }");
            f.Component("indirect", "NeedsLib", """
                using Astra.Mixin;
                [Mixin(typeof(Model), Id="caller")] public static class Patch {
                    [ModifyReturnValue("Compute")] public static int Adjust(int n) => n + Shared.Get();
                }
                """, lib, f.Host);
            Save("indirect/one.json", Manifest("caller", "NeedsLib", "caller"));
            Save("indirect/two.json", Manifest("hidden", "Hidden", "hidden"));
            Reject("AM246", () => Apply(Setup(["indirect/one.json", "indirect/two.json"], disabled: ["hidden"])));
        });
        test("An inactive DLL cannot be resolved by simple name via the runtime directory probe", () =>
        {
            Pair(optional: true);
            using var runtime = new MixinRuntime(Apply(Setup([times, plus], disabled: ["times"])));
            var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(runtime.Host)!;
            try { context.LoadFromAssemblyName(new("ZTimes")); }
            catch (FileLoadException) { return; }
            throw new Exception("inactive plugin loaded");
        });
        test("Required and optional dependencies use numeric half-open version intervals", () =>
        {
            foreach (bool optional in new[] { true, false })
            {
                Check(Run(Apply(Pair("1.9.0", optional: optional))) == 13, "inclusive");
                Reject("AM243", () => PluginProfile.Resolve(Pair("2.0.0", optional: optional)));
                var file = Setup([plus, times], disabled: ["times"]);
                if (optional) Check(Run(Apply(file)) == 8, "inactive optional");
                else Reject("AM242", () => Apply(file));
                file = Setup([plus]);
                if (optional) Check(Run(Apply(file)) == 8, "missing optional");
                else Reject("AM242", () => Apply(file));
            }
        });
        test("Conditional plugins activate transitively from enabled seeds only", () =>
        {
            static object Link(string id, string other, bool seed = false) => new
            {
                schema = 1,
                id,
                assembly = id + ".dll",
                version = "1.0.0",
                optional = new Dictionary<string, object> { [other] = new { } },
                mixins = new[] { new { id, whenPlugin = seed ? null : other, feature = "demo" } }
            };
            Save("a.json", Link("a", "b"));
            Save("b.json", Link("b", "c"));
            Save("c.json", Link("c", "a"));
            var file = Setup(["a.json", "b.json", "c.json"], ["demo"]);
            Check(PluginProfile.Resolve(file).Plugins.All(p => p.Mixins[0].Status == MixinStatus.PluginAbsent), "self enable");
            Save("c.json", Link("c", "outside", true));
            Check(PluginProfile.Resolve(file).LoadOrder is ["c", "b", "a"], "closure");
            var empty = Apply(Setup(["a.json", "b.json", "c.json"]));
            Check(Parse(empty).Profile!.LoadOrder.Length == 0, "feature off");
        });
        test("Cycle diagnostics exclude downstream plugins and show a closed path", () =>
        {
            static object Order(string id, params string[] before) => new
            {
                schema = 1,
                id,
                assembly = id + ".dll",
                version = "1.0.0",
                before,
                mixins = new[] { new { id } }
            };
            Save("a.json", Order("a"));
            Save("b.json", Order("b", "a", "c"));
            Save("c.json", Order("c", "d"));
            Save("d.json", Order("d", "b"));
            var file = Setup(["a.json", "d.json", "c.json", "b.json"]);
            var error = Reject("AM244", () => Apply(file));
            Check(error.Message.Contains("b -> c -> d -> b"), error.Message);
            Check(MixinWeaver.Audit(Request(file)).Findings is [{ Code: "AM244" }], "cycle audit");
        });
        test("Audit collects missing, incompatible and independent cyclic dependencies before opening DLLs", () =>
        {
            var baseline = Parse(Apply(Pair()));
            Directory.CreateDirectory(Path.Combine(root, "one"));
            Directory.CreateDirectory(Path.Combine(root, "two"));
            Save("one/plugin.json", """
                {"schema":1,"id":"one","assembly":"Vendor.One.dll","version":"1.0.0","before":["two"],
                 "requires":{"absent":{},"two":{"min":"2.0.0"}},"mixins":[{"id":"one.rule"}]}
                """);
            Save("two/plugin.json", """
                {"schema":1,"id":"two","assembly":"Vendor.Two.dll","version":"1.0.0","after":["one"],
                 "optional":{"one":{}},"before":["x"],"mixins":[{"id":"two.rule"}]}
                """);
            Save("x.json", """
                {"schema":1,"id":"x","assembly":"X.dll","version":"1.0.0","after":["y"],"before":["y"],
                 "mixins":[{"id":"x"}]}
                """);
            Save("y.json", """
                {"schema":1,"id":"y","assembly":"Y.dll","version":"1.0.0","mixins":[{"id":"y"}]}
                """);
            string[] files = ["x.json", "two/plugin.json", "y.json", "one/plugin.json"];
            AuditReport Inspect() => MixinWeaver.Audit(new WeaveRequest("no-host.dll", [], [])
                { ProfilePath = Setup(files) }, baseline);
            var report = Inspect();
            Check(report is { Status: AuditStatus.Blocked, Profile: null, HookCount: 0, Sites.Length: 0,
                ComparedToBaseline: false }, "partial plan");
            Check(report.Findings.Select(x => x.Code).SequenceEqual(["AM242", "AM243", "AM244", "AM244"]),
                report.ToJson());
            var message = report.Findings[2].Message;
            Check(message.Contains("one -> two -> one") && message.Contains("one/plugin.json before 'two'") &&
                message.Contains("two/plugin.json after 'one'") && message.Contains("two/plugin.json optional 'one'") &&
                message.Contains("one/plugin.json requires 'two'") && report.Findings[3].Message.Contains("x -> y -> x"),
                message);
            Check(report.Findings.All(x => x.Resolution != null) && !report.ToJson().Contains(root), "location");
            Array.Reverse(files);
            Check(Inspect().ToJson() == report.ToJson(), "input order changed the report");
            Reject("AM242", () => PluginProfile.Resolve(Setup(files)));
            Reject("AM242", () => Apply(Setup(files)));
        });
        test("Missing dependency reports distinguish disabled, feature-off, conditional and unlisted plugins", () =>
        {
            Save("gates.json", """
                {"schema":1,"id":"gates","assembly":"Gates.dll","version":"1.0.0","optional":{"other":{}},
                 "mixins":[{"id":"one","feature":"bonus"},{"id":"two","whenPlugin":"other"}]}
                """);
            Save("client.json", """
                {"schema":1,"id":"client","assembly":"Client.dll","version":"1.0.0",
                 "requires":{"gates":{}},"optional":{"missing":{}},"mixins":[{"id":"client"}]}
                """);
            string Why(string[] files, params string[] disabled) =>
                MixinWeaver.Audit(Request(Setup(files, disabled: disabled))).Findings.Single().Message;
            string[] all = ["client.json", "gates.json"];
            Check(Why(all).Contains("feature 'bonus' is off") && Why(all).Contains("whenPlugin 'other' is inactive") &&
                Why(all, "gates").Contains("gates.json is disabled") &&
                Why(["client.json"]).Contains("manifest is missing"), "reason");
            Save("gates.json", new { schema = 1, id = "gates", assembly = "Gates.dll", version = "1.0.0",
                mixins = Enumerable.Range(0, 100).Select(i => new { id = $"m{i:D2}", feature = $"flag{i / 2}" }) });
            string many = Why(all);
            Check(many.Contains("flag4") && !many.Contains("flag5") && many.Contains('…'), "unbounded conditions");
        });
        test("Audit reports one reproducible witness for overlapping cycles", () =>
        {
            foreach (string id in new[] { "small", "left", "right" })
                Save(id + ".json", new { schema = 1, id, version = "1.0.0", assembly = id + ".dll",
                    mixins = new[] { new { id } }, before = new[] { "small", "right", "left" }.Where(s => s != id) });
            var audit = MixinWeaver.Audit(Request(Setup(["small.json", "right.json", "left.json"])));
            Check(audit.Findings.Single().Message.Contains("left -> right -> left"), audit.ToJson());
        });
        test("Ordering edges coalesce, ignore absent peers and break ties ordinally", () =>
        {
            Pair();
            Save(plus, """
                {"schema":1,"id":"plus","assembly":"APlus.dll","version":"1.0.0","requires":{"times":{}},
                 "after":["times","missing"],"before":["unused"],"mixins":[{"id":"a"}]}
                """);
            Check(Run(Apply(Setup([plus, times]))) == 13, "coalesce");
            Save(plus, Manifest("plus", "APlus", "a"));
            Check(Run(Apply(Setup([times, plus]))) == 16, "ordinal");
        });
        test("Explicit mods and a profile are mutually exclusive", () =>
        {
            var request = Request(Pair()) with { ModPaths = [z] };
            Reject("AM247", () => MixinWeaver.Weave(request));
        });
        test("Unknown switches, unbound conditions and duplicate IDs fail early", () =>
        {
            Pair();
            Reject("AM247", () => Apply(Setup([times], ["extra"])));
            Reject("AM247", () => Apply(Setup([times], disabled: ["other"])));
            Reject("AM241", () => Apply(Setup([times, times])));
            Save(plus, Manifest("plus", "ztimes", "a"));
            Reject("AM241", () => Apply(Setup([times, plus])));
            Save(plus, Manifest("plus", "APlus", "missing"));
            Reject("AM245", () => Apply(Setup([times, plus])));
        });
        test("Profile plan validates ordering, activation, identities, schema and required fields", () =>
        {
            var plan = Parse(Apply(Pair()));
            void Bad(Action<JsonNode> change)
            {
                var json = JsonNode.Parse(plan.ToJson())!;
                change(json);
                Reject("AM160", () => PlanSnapshot.Parse(json.ToJsonString()));
            }
            Bad(p =>
            {
                var hooks = p["Hooks"]!.AsArray();
                var first = hooks[0];
                hooks.RemoveAt(0);
                hooks.Add(first);
            });
            Bad(p => p["SchemaVersion"] = 7);
            Bad(p => p.AsObject().Remove("Profile"));
            Bad(p => p["Profile"]!["LoadOrder"]![0] = "plus");
            Bad(p => p["Profile"]!["Plugins"]![0] = null);
            Bad(p => p["Profile"]!["Plugins"]![0]!["Mixins"]![0] = null);
            Bad(p => p["Profile"]!["Plugins"]![0]!["Mixins"]![0]!["Status"] = "Disabled");
            Bad(p => p["Profile"]!["Plugins"]![0]!["Mixins"]![0]!["Id"] = "wrong");
            Bad(p => p["Profile"]!["Plugins"]![0]!["Version"] = "1");
            Bad(p => p["Profile"]!["Plugins"]![0]!["Assembly"] = "Other");
        });

        test("Optional target and overwrite-only mixins survive profile round-trip", () =>
        {
            f.Build("Only", """
                using Astra.Mixin;
                [Mixin(typeof(Model), Id = "opt")] public static class Optional {
                    [Inject("Removed", At.Head, Require = 0)] public static void Missing(CallbackInfo c) { }
                }
                [Mixin(typeof(Model), Id = "rep")] public class Replacement {
                    [Overwrite("Compute")] private static int Replace(int n) => 42;
                }
                """);
            Save("only.json", """
                {"schema":1,"id":"only","assembly":"Only.dll","version":"1.0.0","mixins":[{"id":"rep"},{"id":"opt"}]}
                """);
            var result = Apply(Setup(["only.json"]));
            Check(Parse(result).Hooks.Length == 0 && Run(result) == 42, "zero-hook mixins");
        });
        test("Two feature alternatives may share a Mixin ID only when one is active", () =>
        {
            Save(times, Manifest("times", "ZTimes", "z"));
            f.Plugin(add, ", Id = \"z\"", "AlsoZ");
            Save(plus, """
                {"schema":1,"id":"plus","assembly":"AlsoZ.dll","version":"1.0.0","mixins":[{"id":"z","feature":"alt"}]}
                """);
            Check(Run(Apply(Setup([times, plus]))) == 10, "inactive alternative");
            Check(Run(Apply(Setup([times, plus], ["alt"], ["times"]))) == 8, "alternative");
            var audit = MixinWeaver.Audit(Request(Setup([times, plus], ["alt"])));
            Check(audit.Findings.Any(f => f is { Code: "AM111", Participants.Length: 2 }), "duplicate conflict");
        });
        foreach (var version in new[] { "1.2", "01.2.3", "1.2.3.4", "1.2.-1", "1.2.3-beta", "2147483648.1.1", "1.2.3 " })
            test("Profile rejects malformed version " + version, () =>
                Reject("AM243", () => PluginProfile.Resolve(Pair(version))));
        foreach (var path in new[] { "../a.json", "dir/../a.json", "/root.json", "C:/a.json", "x\\a.json", "a.dll", "" })
            test("Profile rejects nonportable manifest path " + path, () =>
                Reject("AM240", () => PluginProfile.Resolve(Setup([path]))));
        foreach (var json in new[]
        {
            """{"schema":1,"plugins":[],"plugins":[]}""", """{"schema":1,"plugins":[],"Features":[]}""",
            """{"schema":1,"plugins":null}""", """{"schema":1,"plugins":[null]}""",
            """{"schema":2,"plugins":[]}""", """{"plugins":[]}""", "null", "{"
        })
            test("Strict profile JSON " + json, () =>
                Reject("AM240", () => PluginProfile.Resolve(Save("bad.json", json))));
        const string valid = """
            {"schema":1,"id":"id","version":"1.0.0","assembly":"File.dll","mixins":[{"id":"ok"}]}
            """;
        foreach (var (code, field) in new[]
        {
            ("AM240", "\"requires\":{\"other\":null}"),
            ("AM240", "\"optional\":{\"other\":{\"max\":\"2.0.0\"}}"),
            ("AM240", "\"optional\":{\"x\":{},\"x\":{}}"),
            ("AM241", "\"requires\":{\"x\":{}},\"optional\":{\"x\":{}}"),
            ("AM241", "\"before\":[\"id\"]"), ("AM241", "\"after\":[null]"),
            ("AM243", "\"requires\":{\"x\":{\"min\":\"1.0.0\",\"maxExclusive\":\"1.0.0\"}}")
        })
            test("Strict manifest JSON " + field, () =>
            {
                Save(times, valid.Insert(1, field + ","));
                Reject(code, () => PluginProfile.Resolve(Setup([times])));
            });
        foreach (var (code, rules) in new[]
        {
            ("AM240", "null"), ("AM240", "[null]"), ("AM245", "[]"),
            ("AM245", "[{\"id\":\"m\"},{\"id\":\"m\"}]"),
            ("AM247", "[{\"id\":\"m\",\"whenPlugin\":\"x\"}]"),
            ("AM247", "[{\"id\":\"m\",\"feature\":\"Wrong\"}]")
        })
            test("Strict mixin rules " + rules, () =>
            {
                Save(times, valid.Replace("[{\"id\":\"ok\"}]", rules));
                Reject(code, () => PluginProfile.Resolve(Setup([times])));
            });
    }
}
