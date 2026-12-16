namespace Astra.Build;

internal static class CheckAdvanced
{
    internal const string Description = "Validate built-in instruction selectors and their assignment anchors in the standalone CLI.";

    internal static void Check(Value opt, Value work)
    {
        Value output = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll";
        Value sample = Root / (opt["bundle"].HasValue ? "demo/signal" : "samples/Signal");
        Value app = (opt["bundle"].HasValue ? sample : sample / "App" / output) / "Signal.App.dll";
        Value rule = (opt["bundle"].HasValue ? sample / "mods" : sample / "Rules" / output) / "Signal.Rules.dll";
        Value files = FromPairs(Seq(app, rule).Select(p => Seq(p, Hash(p.ReadBytes()))));
        Value mods = Seq("--mod", rule);

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 120)["stdout"];

        Value expected = Seq("·scaled=4·check", "·scaled=10·check", "low=0 high=11");
        Require(Run(Seq(app)).Trim() == "low=0 high=10", "original");
        Value text = Run(Seq([cli, "plan", app, .. mods, "--json"]));
        Value plan = ParseJson(text);
        Value hooks = FromPairs(plan["Hooks"].Select(h => Seq(h["Point"], h)));
        Require((plan["SchemaVersion"] == CheckFreeze.PlanSchema && AllEqual(hooks.Length, plan["Hooks"].Length, 4)),
            "schema and hooks");
        Require(AllEqual(hooks["Tail"]["Sites"], hooks["Jump"]["Sites"], 1), "tail and conditional branch");
        Require(hooks["Multi"]["Sites"] == 2, "constant and invoke union");
        Value assigned = hooks["InvokeAssign"];
        Value store = assigned["Offsets"][0];
        Require((assigned["Assignments"] == Seq(Map(("CallOffset", (store - 5)), ("LocalIndex", 0))) &&
                assigned["CapturedLocals"][0]["Index"] == 0),
            "store after call");
        Value view = ParseJson(Run(Seq(cli, "locals", app, "Signal.Sensor::Read", "--json"))).Single();
        Value sites = FromPairs(view["Sites"].Select(row => Seq(row["Offset"], row)));
        Require(
            (sites[store]["StoredLocal"] == 0 && Truthy(sites[hooks["Jump"]["Offsets"][0]]["Jump"]) &&
                hooks.Values().All(hook => hook["Offsets"].All(offset => sites.Has(offset)))),
            "locals lookup");
        Require(Run(Seq([cli, "plan", app, .. mods])).Has("Constant(int 7)"), "selector omitted from text");
        Require(Run(Seq([cli, "run", app, .. mods])).Lines() == expected, "runtime");
        Log("PASS Signal selects Tail, Jump, Constant, InvokeAssign and de-duplicated sites");

        Value baseline = work / "signal.json";
        baseline.WriteText(text);
        Value compare = Seq("--baseline", baseline);
        Value page = work / $"Audit-v{BuildInfo.Version}-Signal.html";
        Value audit = ParseJson(Run(Seq([cli, "audit", app, .. mods, .. compare, "--html", page, "--json"])));
        Require((audit["Status"] == "Ready" && audit["Sites"].Length == 5), "audit");
        Value chain = Collect(audit["Sites"].Where(row => row["Offset"] == store).Select(row => row["Chain"])).First();
        Require(chain[0]["Assignment"] == assigned["Assignments"][0], "assignment metadata");
        Value html = page.ReadText();
        Require(Seq("Jump(Conditional)", "Constant(int 7)", "call IL_", "Tail").All(label => html.Has(label)), "audit labels");
        if (opt["reports"].HasValue)
        {
            opt["reports"].MakeDirectory(parents: true, existOk: true);
            using (var @out = new NewFile(opt["reports"] / page.Name))
            {
                @out.Write(page.ReadBytes());
            }
        }
        Value export = work / "standalone";
        Value verifier = (opt["verifier"].HasValue ? Seq("--verify-il", opt["verifier"].Resolve()) : Seq());
        Run(Seq([cli, "weave", app, .. mods, .. compare, "--out", export, .. verifier]));
        Require(ParseJson((export / "astra-plan.json").ReadText()) == plan, "export plan");
        Require(Run(Seq(export / app.Name)).Lines() == expected, "export behavior");

        baseline.WriteText(text.Replace("Jump(Conditional)", "Jump(Any)"));
        Value review = ParseJson(Run(Seq([cli, "audit", app, .. mods, .. compare, "--json"]), code: 3));
        Require(Collect(review["Findings"].Select(f => f["Code"])) == Seq("AM198"), "selector-only change");
        Require(!Truthy(Run(Seq([cli, "run", app, .. mods, .. compare]), code: 3)), "ran despite changed selector");
        Require(files.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "mutated input");
        Log("PASS assignment audit, standalone export and AM198 for selector drift at identical offsets");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var tmp = new Workspace(prefix: "astra-signal-"))
        {
            Check(parser.Parse(argv), FilePath(tmp));
        }
        return 0;
    }
}
