using System.Text.Json.Nodes;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class EnvironmentChecks
{
    private const string Body = """
        [ModifyReturnValue("Compute")] public static int Plus(int n) => n + 5;
        """;
    private const string PointPatch = """
        [ModifyArg("Pair", typeof(Model), "Scale", 1, Point="env.line")]
        public static int Double(int n) => n * 2;
        """;

    private sealed class Rule(string id = "env.rule", string revision = "1") : IMixinConfigPlugin, IDisposable
    {
        public string Id => id;
        public string Revision => revision;
        public Action<MixinContext>? Loaded { get; init; }
        public Func<MixinContext, MixinCandidate, MixinVote>? Vote { get; init; }
        public Action<MixinContext, IReadOnlyList<MixinCandidate>>? Ready { get; init; }
        public Action? Closed { get; init; }
        public void OnLoad(MixinContext context) => Loaded?.Invoke(context);
        public MixinVote ShouldApplyMixin(MixinContext context, MixinCandidate candidate) =>
            Vote == null ? MixinVote.Allow("ok") : Vote(context, candidate);
        public void OnPlanReady(MixinContext context, IReadOnlyList<MixinCandidate> selected) => Ready?.Invoke(context, selected);
        public void Dispose() => Closed?.Invoke();
    }

    private sealed class Service(Action<MixinContext, IMixinRegistry> configure, string id = "env.service",
        Action? closed = null) : IMixinService, IDisposable
    {
        public string Id => id;
        public void Configure(MixinContext context, IMixinRegistry registry) => configure(context, registry);
        public void Dispose() => closed?.Invoke();
    }

    private sealed class Line(Action? closed = null) : InjectionPoint("env.line"), IDisposable
    {
        public override IEnumerable<int> Find(InjectionPointContext context) =>
            [context.Candidates[context.Environment.HasFlag("last") ? 1 : 0].Offset];
        public void Dispose() => closed?.Invoke();
    }

    private static void Equal(object? expected, object? actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}");
    }

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MixinException e) when (e.Code == code) { return; }
        throw new Exception("Expected " + code);
    }

    private static PlanSnapshot Read(WeaveResult result) => PlanSnapshot.Parse(result.Snapshot().ToJson());
    private static Func<IMixinService> Provider() => () => new Service((_, registry) =>
    {
        registry.Add(new Rule());
        registry.Add(new Line());
    });

    internal static WeaveResult ForVerification(Fixture f) => MixinWeaver.Weave(
        new WeaveRequest(f.Host, [f.Plugin(PointPatch)], []) { Services = [Provider()] });

    public static void Register(Fixture f, Action<string, Action> test)
    {
        var mod = f.Plugin(Body, ", Id=\"env.any\"", "Neutral");
        var client = f.Plugin(Body, ", Id=\"env.client\", Side=MixinSide.Client", "Client");
        var server = f.Plugin(Body, ", Id=\"env.server\", Side=MixinSide.Server", "Server");
        var point = f.Plugin(PointPatch, ", Id=\"env.point\"", "WithPoint");
        var basic = new WeaveRequest(f.Host, [mod], []);
        var scoped = basic with { ModPaths = [client, server, mod] };
        var configured = basic with { ModPaths = [point], Services = [Provider()] };
        WeaveResult Apply(WeaveRequest r) => MixinWeaver.Weave(r);
        void Bad(string title, string code, WeaveRequest request) => test(title, () =>
        {
            Reject(code, () => Apply(request));
            var audit = MixinWeaver.Audit(request);
            Equal(AuditStatus.Blocked, audit.Status);
            Equal(true, audit.Findings.Any(f => f.Code == code));
        });
        foreach (var side in Enum.GetValues<MixinSide>())
            test($"Explicit host side {side} limits the active subset", () =>
            {
                var result = Apply(scoped with { Environment = new(side) });
                var plan = Read(result);
                Equal(side, plan.Environment.Side);
                Equal(3, plan.Environment.Decisions.Length);
                Equal(side == MixinSide.Any ? 1 : 2, plan.Hooks.Length);
                Equal(true, plan.Hooks.All(h => h.Mod == "Neutral" || h.Mod == side.ToString()));
                using var r = new MixinRuntime(result);
                Equal(side, r.Environment.Side);
                Equal(side == MixinSide.Any ? 7 : 12, Call(r, "Compute", 1));
            });
        test("All sides skipped preserves bytes and never calls a plugin for that target", () =>
        {
            var result = Apply(basic with
            {
                ModPaths = [server],
                ConfigPlugins = [() => new Rule { Vote = (_, _) => throw new Exception("wrong side") }]
            });
            var plan = Read(result);
            Equal(0, plan.Hooks.Length);
            Equal(0, plan.MixinTargets.Length);
            Equal(0, plan.Environment.Decisions.Single().Votes.Length);
            Equal(plan.OriginalSha256, plan.OutputSha256);
            Equal(AuditStatus.Ready, plan.CompareTo(plan).Status);
        });
        test("Environment freezes flags and canonicalizes caller order", () =>
        {
            var source = new List<string> { "live", "demo.guest" };
            var options = new MixinEnvironment(MixinSide.Client, source);
            source.Clear();
            Equal(true, options.HasFlag("live"));
            Equal("demo.guest,live", string.Join(",", options.Flags));
            Equal(true, ((ICollection<string>)options.Flags).IsReadOnly);
            var one = Apply(basic with { Environment = options });
            var two = Apply(basic with { Environment = new(MixinSide.Client, ["demo.guest", "live"]) });
            Equal(Read(one).ToJson(), Read(two).ToJson());
        });
        test("Config plugins see immutable metadata, profile-free inputs and selected list", () =>
        {
            MixinContext? seen = null;
            var request = basic with
            {
                ConfigPlugins = [() => new Rule
                {
                    Loaded = ctx =>
                    {
                        seen = ctx;
                        Equal("TestHost", ctx.Host);
                        Equal(64, ctx.HostSha256.Length);
                        Equal(true, ((ICollection<string>)ctx.Mods).IsReadOnly);
                        Equal("Neutral", ctx.Mods.Single());
                        Equal(0, ctx.ProfileFeatures.Count);
                        Equal(null, ctx.MappingEnvironment);
                    },
                    Vote = (ctx, item) =>
                    {
                        Equal(true, ReferenceEquals(ctx, seen));
                        Equal(new MixinCandidate("Neutral", "env.any", "Patch", "TestHost", "Model"), item);
                        return MixinVote.Allow("host available");
                    },
                    Ready = (ctx, active) =>
                    {
                        Equal(true, ReferenceEquals(ctx, seen));
                        Equal(true, ((ICollection<MixinCandidate>)active).IsReadOnly);
                        Equal("env.any", active.Single().Id);
                    }
                }]
            };
            using var runtime = MixinRuntime.Load(request);
            Equal(7, Call(runtime, "Compute", 1));
        });
        test("First veto short circuits the chain and records every preceding vote", () =>
        {
            var result = Apply(basic with
            {
                ConfigPlugins =
                [
                    () => new Rule("first"),
                    () => new Rule("stop") { Vote = (_, _) => MixinVote.Skip("hold") },
                    () => new Rule("later") { Vote = (_, _) => throw new Exception("unreachable") }
                ]
            });
            var row = Read(result).Environment.Decisions.Single();
            Equal(false, row.Apply);
            Equal("first,stop", string.Join(",", row.Votes.Select(v => v.Plugin)));
            Equal("hold", row.Votes.Last().Reason);
            Equal(result.OriginalSha256, result.Host.Sha256);
        });
        test("Plugin can skip one target before missing method and group validation", () =>
        {
            var host = f.Component("env-two", "Stores", "public class A { public int Price()=>2; } public class B {}");
            var plugin = f.Component("env-two", "Offer", """
                using Astra.Mixin;
                [Mixin(typeof(B),typeof(A))]
                public class Rates {
                    [Group("price", Max=1),ModifyReturnValue("Price")] public static int Fee(int x) => x+1;
                }
                """, host);
            var request = new WeaveRequest(host, [plugin], []);
            Reject("AM120", () => Apply(request));
            var plan = Read(Apply(request with
            {
                ConfigPlugins = [() => new Rule { Vote = (_, c) => new(c.TargetType == "A", "only A") }]
            }));
            Equal("A,B", string.Join(",", plan.Environment.Decisions.Select(d => d.Candidate.TargetType)));
            Equal("A", plan.Groups.Single().TargetType);
            Equal("A", plan.MixinTargets.Single().TargetType);
        });
        test("Services register once and all request-owned instances close in reverse order", () =>
        {
            var trace = new List<string>();
            IMixinRegistry? saved = null;
            Rule Track(string id) => new(id)
            {
                Loaded = _ => trace.Add("load-" + id),
                Vote = (_, _) => { trace.Add("vote-" + id); return MixinVote.Allow("ok"); },
                Ready = (_, _) => trace.Add("ready-" + id),
                Closed = () => trace.Add("close-" + id)
            };
            var result = Apply(configured with
            {
                ConfigPlugins = [() => Track("direct")],
                Services = [() => new Service((_, registry) =>
                {
                    trace.Add("configure");
                    saved = registry;
                    registry.Add(Track("provided"));
                    registry.Add(new Line(() => trace.Add("close-line")));
                }, closed: () => trace.Add("close-service"))]
            });
            Equal("configure,load-direct,load-provided,vote-direct,vote-provided,ready-direct,ready-provided," +
                "close-line,close-provided,close-service,close-direct", string.Join(",", trace));
            var env = Read(result).Environment;
            Equal("env.service", env.ConfigPlugins[1].Service);
            Equal("env.line", env.ServicePoints.Single().Id);
            try { saved!.Add(new Rule()); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Registry remained writable");
        });
        test("Failure during registration releases partial contributions", () =>
        {
            var trace = new List<string>();
            var request = basic with
            {
                Services = [() => new Service((_, registry) =>
            {
                registry.Add(new Rule { Closed = () => trace.Add("rule") });
                throw new Exception("interrupted");
            }, closed: () => trace.Add("service"))]
            };
            Reject("AM322", () => Apply(request));
            Equal("rule,service", string.Join(",", trace));
        });
        test("An audit with a binding error never approves the plan but still releases its plugin", () =>
        {
            bool ready = false, closed = false;
            var report = MixinWeaver.Audit(configured with
            {
                Services = [],
                ConfigPlugins = [() => new Rule { Ready = (_, _) => ready = true, Closed = () => closed = true }]
            });
            Equal(AuditStatus.Blocked, report.Status);
            Equal(false, ready);
            Equal(true, closed);
        });
        test("Caller retains ownership of direct points", () =>
        {
            bool closed = false;
            Apply(configured with { Services = [], InjectionPoints = [new Line(() => closed = true)] });
            Equal(false, closed);
        });
        test("One request can be reused concurrently without sharing services or points", () =>
        {
            int services = 0, disposed = 0;
            var request = configured with
            {
                Services = [() =>
                {
                    Interlocked.Increment(ref services);
                    return new Service((_, registry) =>
                    {
                        int votes = 0;
                        registry.Add(new Line());
                        registry.Add(new Rule { Vote = (context, _) =>
                            new(++votes == 1 && !context.Environment.HasFlag("off"), "per request") });
                    }, closed: () => Interlocked.Increment(ref disposed));
                }]
            };
            Parallel.For(0, 24, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
            {
                var local = request with
                {
                    Environment = new(MixinSide.Client,
                    (i % 3) switch { 0 => [], 1 => ["last"], _ => ["off"] })
                };
                var image = Apply(local);
                var plan = Read(image);
                Equal(1, plan.Environment.ServicePoints.Length);
                using var r = new MixinRuntime(image);
                Equal((i % 3) switch { 0 => 24, 1 => 18, _ => 14 }, Call(r, "Pair", 1));
            });
            Equal(24, services);
            Equal(24, disposed);
            Reject("AM251", () => Apply(request with { Services = [] }));
        });
        test("Profile remains the upper bound and flags do not override its features", () =>
        {
            var first = f.Plugin(Body, ", Id=\"env.on\"", "Managed");
            string root = Path.GetDirectoryName(first)!;
            var profile = Path.Combine(root, "planning.json");
            File.WriteAllText(profile, """{"schema":1,"features":["enabled"],"plugins":["managed.json","conditional.json"]}""");
            File.WriteAllText(Path.Combine(root, "managed.json"),
                """{"schema":1,"id":"managed","version":"1.0.0","assembly":"Managed.dll","mixins":[{"id":"env.on","feature":"enabled"}]}""");
            File.WriteAllText(Path.Combine(root, "conditional.json"),
                """{"schema":1,"id":"conditional","version":"1.0.0","assembly":"Server.dll","mixins":[{"id":"env.server","feature":"other"}]}""");
            var request = new WeaveRequest(f.Host, [], [])
            {
                ProfilePath = profile,
                Environment = new(MixinSide.Server, ["other"]),
                ConfigPlugins = [() => new Rule
                {
                    Vote = (ctx, candidate) =>
                    {
                        Equal("env.on", candidate.Id);
                        Equal("enabled", ctx.ProfileFeatures.Single());
                        Equal(true, ctx.Environment.HasFlag("other"));
                        return MixinVote.Skip("disabled for this request");
                    }
                }]
            };
            var plan = Read(Apply(request));
            Equal("Managed", plan.Mods.Single().Name);
            Equal(1, plan.Environment.Decisions.Length);
            Equal(0, plan.MixinTargets.Length);
            Equal(AuditStatus.Ready, MixinWeaver.Audit(request, plan).Status);
        });
        test("Concurrent factory input mutation cannot replace an already captured registry", () =>
        {
            var factories = new[] { Provider() };
            var request = configured with
            {
                Services = factories,
                ConfigPlugins = [() =>
                {
                    factories[0] = () => throw new Exception("changed");
                    return new Rule("env.first");
                }]
            };
            Equal(2, Read(Apply(request)).Environment.ConfigPlugins.Length);
        });
        test("Planning failure remains visible if extension cleanup also fails", () =>
        {
            var request = basic with
            {
                ConfigPlugins = [() => new Rule
                {
                    Vote = (_, _) => throw new Exception("bad vote"),
                    Closed = () => throw new Exception("bad cleanup")
                }]
            };
            Reject("AM323", () => Apply(request));
            var report = MixinWeaver.Audit(request);
            Equal("AM323,AM325", string.Join(",", report.Findings.Select(f => f.Code).Order()));
        });
        Bad("Invalid host side", "AM320", basic with { Environment = new((MixinSide)7) });
        Bad("Invalid mixin side", "AM320", basic with { ModPaths = [f.Plugin(Body, ", Side=(MixinSide)10")] });
        test("Analyzer detects unknown side", () => f.AnalyzeSource("ASA032", """
            using Astra.Mixin;
            [Mixin(typeof(Model), Side=(MixinSide)10)]
            public class P { [ModifyReturnValue("Compute")] public static int Plus(int n) => n+1; }
            """));
        Bad("Duplicate flags", "AM320", basic with { Environment = new(flags: ["a", "a"]) });
        Bad("Invalid flag", "AM320", basic with { Environment = new(flags: ["Demo"]) });
        Bad("Empty plugin factory result", "AM321", basic with { ConfigPlugins = [() => null!] });
        Bad("Duplicate direct plugin ID", "AM321", basic with { ConfigPlugins = [() => new Rule(), () => new Rule()] });
        Bad("Duplicate plugin from service", "AM321", configured with { ConfigPlugins = [() => new Rule()] });
        Bad("Malformed revision", "AM321", basic with { ConfigPlugins = [() => new Rule(revision: "\n")] });
        Bad("Malformed service ID", "AM321", basic with { Services = [() => new Service((_, _) => { }, "A")] });
        Bad("Duplicate service registration", "AM321", configured with { Services = [Provider(), Provider()] });
        Bad("Duplicate direct and provided points", "AM250", configured with { InjectionPoints = [new Line()] });
        Bad("Failed service creation", "AM322", configured with { Services = [() => throw new Exception("failed")] });
        Bad("Failed config plugin creation", "AM323", basic with { ConfigPlugins = [() => throw new Exception("failed")] });
        Bad("OnLoad throws", "AM323", basic with
        { ConfigPlugins = [() => new Rule { Loaded = _ => throw new Exception("load refused") }] });
        Bad("ShouldApplyMixin throws", "AM323", basic with
        { ConfigPlugins = [() => new Rule { Vote = (_, _) => throw new Exception("vote refused") }] });
        Bad("Empty vote", "AM323", basic with { ConfigPlugins = [() => new Rule { Vote = (_, _) => null! }] });
        Bad("Empty reason", "AM323", basic with { ConfigPlugins = [() => new Rule { Vote = (_, _) => MixinVote.Skip(" ") }] });
        Bad("OnPlanReady throws", "AM323", basic with
        { ConfigPlugins = [() => new Rule { Ready = (_, _) => throw new Exception("plan refused") }] });
        Bad("Cleanup failure blocks output", "AM325", basic with
        { ConfigPlugins = [() => new Rule { Closed = () => throw new Exception("close refused") }] });
        test("Service point and configuration inputs are deterministic", () =>
        {
            var plan = Read(Apply(configured));
            Equal(plan.ToJson(), Read(Apply(configured)).ToJson());
            Equal(AuditStatus.Ready, MixinWeaver.Audit(configured, plan).Status);
        });
        test("Environment-only baseline change prompts review on identical IL", () =>
        {
            var plan = Read(Apply(basic));
            var changed = basic with { Environment = new(MixinSide.Server, ["night"]) };
            var next = Read(Apply(changed));
            Equal(plan.OutputSha256, next.OutputSha256);
            Equal("AM326", next.CompareTo(plan).Findings.Single().Code);
            Equal("AM326", MixinWeaver.Audit(changed, plan).Findings.Single().Code);
        });
        test("Changing only a rule revision prompts review", () =>
        {
            var one = Read(Apply(basic with { ConfigPlugins = [() => new Rule()] }));
            var two = Read(Apply(basic with { ConfigPlugins = [() => new Rule(revision: "2")] }));
            Equal("AM326", two.CompareTo(one).Findings.Single().Code);
        });
        test("Reason-only drift can be distinguished from code or input changes", () =>
        {
            var a = Read(Apply(basic with { ConfigPlugins = [() => new Rule()] }));
            var b = Read(Apply(basic with { ConfigPlugins = [() => new Rule { Vote = (_, _) => MixinVote.Allow("other") }] }));
            Equal(a.OutputSha256, b.OutputSha256);
            Equal("AM327", b.CompareTo(a).Findings.Single().Code);
        });
        var baseline = new Lazy<string>(() => Apply(configured).Snapshot().ToJson());
        foreach (var (title, edit) in new (string, Action<JsonNode>)[]
        {
            ("unknown side", e => e["Side"]=37),
            ("duplicate flag", e => e["Flags"]=new JsonArray("a","a")),
            ("unsorted flags", e => e["Flags"]=new JsonArray("z","a")),
            ("missing services", e => e["Services"]=new JsonArray()),
            ("invalid rule origin", e => e["ConfigPlugins"]![0]!["Service"]="missing"),
            ("invalid provider identity", e => e["ConfigPlugins"]![0]!["ModuleVersionId"]=Guid.Empty),
            ("different point revision", e => e["ServicePoints"]![0]!["Revision"]="other"),
            ("wrong assembly", e => e["Decisions"]![0]!["Candidate"]!["TargetAssembly"]="missing"),
            ("wrong side", e => e["Decisions"]![0]!["RequiredSide"]="Client"),
            ("unknown vote", e => e["Decisions"]![0]!["Votes"]![0]!["Plugin"]="other"),
            ("missing vote", e => e["Decisions"]![0]!["Votes"]=new JsonArray()),
            ("invalid vote", e => e["Decisions"]![0]!["Votes"]![0]!["Apply"]=false),
            ("missing reason", e => e["Decisions"]![0]!["Votes"]![0]!["Reason"]=""),
            ("inconsistent result", e => e["Decisions"]![0]!["Apply"]=false),
            ("excluded but active", e => {e["Decisions"]![0]!["Apply"]=false;e["Decisions"]![0]!["Votes"]![0]!["Apply"]=false;}),
            ("duplicate decision", e => e["Decisions"]!.AsArray().Add(e["Decisions"]![0]!.DeepClone())),
            ("empty declarations", e => e["Decisions"]=new JsonArray())
        })
            test("Environment snapshot rejects " + title, () =>
            {
                var json = JsonNode.Parse(baseline.Value)!;
                edit(json["Environment"]!);
                Reject("AM160", () => PlanSnapshot.Parse(json.ToJsonString()));
            });
    }
}
