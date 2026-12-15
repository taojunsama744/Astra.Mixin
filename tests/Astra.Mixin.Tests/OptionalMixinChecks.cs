using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class OptionalMixinChecks
{
    private const string Host = """
        public class Model { public static int Count() => Garden.Festival.Pick(); }
        namespace Garden { public class Festival { public static int Pick() => 4; } }
        """;
    private const string Mod = """
        using Astra.Mixin;
        [OptionalMixin("TestHost", "Garden.Festival", Id="festival")]
        public static class Gift
        {
            [ModifyReturnValue("Pick")]
            public static int Extra(int amount) => amount + 1;
        }
        """;

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var normal = f.Revision("public class Model { public static int Count() => 3; }");
        var festival = f.Revision(Host);
        // Build once, without any game reference.
        string Build(string code) => f.Component("optional", "FestivalGift", code);
        var mod = Build(Mod);
        static void Check(bool value)
        {
            if (!value) throw new Exception("Unexpected optional target decision");
        }
        static void Run(WeaveResult plan, int expected)
        {
            using var runtime = new MixinRuntime(plan);
            Check(Equals(expected, Call(runtime, "Count")));
        }
        static void Reject(string code, Action action)
        {
            try { action(); }
            catch (MixinException ex) when (ex.Code == code) { return; }
            throw new Exception($"Expected {code}");
        }
        test("One unreferenced optional class binds when available and leaves an ordinary edition intact", () =>
        {
            f.AnalyzeSource(null, Mod, festival);
            f.AnalyzeSource(null, Mod, normal);
            var skipped = MixinWeaver.Weave(normal, mod);
            var saved = PlanSnapshot.Parse(skipped.Snapshot().ToJson());
            Check(saved.Environment.Decisions is [{ Apply: false, Votes: [{ Plugin: "$optional", Apply: false }] }] &&
                  saved.MixinTargets.Length == 0 && saved.Hooks.Length == 0 &&
                  skipped.Host.Bytes.Span.SequenceEqual(File.ReadAllBytes(normal)));
            Run(skipped, 3);
            var active = MixinWeaver.Weave(festival, mod);
            var current = PlanSnapshot.Parse(active.Snapshot().ToJson());
            Check(current.MixinTargets.Single().TargetType == "Garden.Festival");
            Check(current.CompareTo(saved).Status == AuditStatus.Review &&
                  saved.CompareTo(current).Findings.Any(finding => finding.Code == "AM327"));
            Run(active, 5);
            Run(MixinWeaver.Weave(normal, mod), 3);
        });
        test("A present optional class must still match its required method", () =>
        {
            string renamed = f.Revision(Host.Replace("Pick", "Collect"));
            Reject("AM120", () => MixinWeaver.Weave(renamed, mod));
            f.AnalyzeSource("ASA034", Mod, renamed);
        });
        test("Optional names resolve only through the host's dependencies, never an unrelated folder", () =>
        {
            string lib = f.Component("garden", "Season", "namespace Garden { public class Festival { public static int Pick() => 6; } }");
            string game = f.Component("garden", "App", "public class Model { public static int Count() => Garden.Festival.Pick(); }", lib);
            string plugin = Build(Mod.Replace("TestHost", "Season"));
            var absent = MixinWeaver.Weave(new WeaveRequest(normal, [plugin], [Path.GetDirectoryName(lib)!]));
            Check(absent.Hooks.Count == 0 && absent.Dependencies.Count == 0);
            Run(absent, 3);
            var present = MixinWeaver.Weave(game, plugin);
            Check(present.Dependencies.Single().Woven);
            Run(present, 7);
        });
        test("Malformed optional selectors fail before lookup in compiler and weaver", () =>
        {
            foreach (string code in new[] { Mod.Replace("TestHost", "folder/TestHost.dll"),
                Mod.Replace("Garden.Festival", "Garden..Festival"), Mod.Replace("Garden.Festival", "  ") })
            {
                f.AnalyzeSource("ASA030", code);
                Reject("AM310", () => MixinWeaver.Weave(normal, Build(code)));
            }
        });
        test("Optional declarations in manifests keep both disabled and selected decisions", () =>
        {
            var plugin = Build(Mod);
            var dir = Path.GetDirectoryName(plugin)!;
            var profile = Path.Combine(dir, "profile.json");
            File.WriteAllText(profile, """{"schema":1,"plugins":["gift.json"]}""");
            File.WriteAllText(Path.Combine(dir, "gift.json"),
                """{"schema":1,"id":"gift","version":"1.0.0","assembly":"FestivalGift.dll","mixins":[{"id":"festival"}]}""");
            WeaveResult Load(string host) => MixinWeaver.Weave(new WeaveRequest(host, [], []) { ProfilePath = profile });
            Run(Load(festival), 5);
            var plan = Load(normal).Snapshot();
            var row = plan.Environment.Decisions.Single();
            row.Votes[0] = row.Votes[0] with { Reason = "forged" };
            Reject("AM160", () => PlanSnapshot.Parse(plan.ToJson()));
        });
    }
}
