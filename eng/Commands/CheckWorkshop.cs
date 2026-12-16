namespace Astra.Build;

internal static class CheckWorkshop
{
    internal const string Description = "Check the offline diagnostic catalogue, overload fix and packaged runtime behavior.";

    internal static void Check(Value opt, Value work)
    {
        Value @out = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / @out) / "Astra.Mixin.Cli.dll";
        Value root = Root / (opt["bundle"].HasValue ? "demo/workshop" : "samples/Workshop");
        Value app = (opt["bundle"].HasValue ? root : root / "App" / @out) / "Workshop.App.dll";
        Value rules = (opt["bundle"].HasValue ? root / "mods" : root / "Rules" / @out) / "Workshop.Rules.dll";
        Value originals = FromPairs(Seq(app, rules).Select(p => Seq(p, Hash(p.ReadBytes()))));

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 120)["stdout"].Trim();

        Value Command(Value task, Value host, Value args, Value code = default)
        {
            if (code.IsNull) code = 0;
            return Run(Seq([cli, task, host, "--mod", rules, .. args]), code: code);
        }

        Value Audit(Value label, Value host, Value args, Value code = default)
        {
            if (code.IsNull) code = 0;
            Value path = work / $"Audit-v{BuildInfo.Version}-Workshop{label}.html";
            Value data = ParseJson(Command("audit", host, Seq([.. args, "--json", "--html", path]), code: code));
            if (opt["reports"].HasValue)
            {
                opt["reports"].MakeDirectory(parents: true, existOk: true);
                using (var output = new NewFile(opt["reports"] / path.Name))
                {
                    output.Write(path.ReadBytes());
                }
            }
            return Seq(data, path.ReadText());
        }

        Value catalog = ParseJson(Run(Seq(cli, "explain", "--json")));
        Value entries = FromPairs(catalog.Select(e => Seq(e["Code"], e)));
        Require((AllEqual(entries.Length, catalog.Length, 56) && catalog.All(e => e["Advice"].HasValue)), "missing diagnostic");
        Require(
            Distinct(entries) == ((Distinct(Range(1, 48).Select(i => $"ASA{i:D3}")) | Distinct(Range(1, 9).Select(i => $"ASG{i:D3}"))) | Distinct(Seq("ASB001"))),
            "incomplete catalog");
        Require(
            Distinct(entries.Items().Where(pair0 => Truthy(pair0[1]["EditorFix"])).Select(pair0 => pair0[0])) == Distinct(Seq("ASA002", "ASA003", "ASA018", "ASA043")),
            "wrong fix list");
        Require(
            (Run(Seq(cli, "explain", "asa003")).Has("ParameterTypes") &&
                Distinct(ParseJson(Run(Seq(cli, "explain", "AM120", "--json"))).Select(e => e["Code"])) == Distinct(Seq("ASA003", "ASA034"))),
            "missing overload advice");
        Require(Run(Seq(cli, "explain", "ASG007")).Has("AM313"), "bridge link");
        Require(Run(Seq(cli, "explain", "ASB001")).Has("net11.0"), "mod target guidance");
        Run(Seq(cli, "explain", "ASA999"), code: 1);
        Run(Seq(cli, "explain", "ASA003", "ASA002"), code: 1);
        Log("PASS Workshop compiler catalog, reverse lookup and invalid codes");

        Value expected = "total=13 label=A fee=3";
        Require((Run(Seq(app)) == "total=15 label=A fee=4" && Command("run", app, Seq()) == expected), "bad totals");
        Value text = Command("plan", app, Seq("--json"));
        Value plan = ParseJson(text);
        Require(
            (plan["SchemaVersion"] == CheckFreeze.PlanSchema && plan["Hooks"].Length == 3 &&
                Total(Collect(plan["Hooks"].Select(hook => hook["Target"].Has("::Quote(System.Int32)")))) == 1 &&
                plan["Hooks"].All(hook => !hook["Target"].Has("::Quote(System.String)"))),
            "wrong overload");
        Value baseline = work / "plan.json";
        baseline.WriteText(text);
        var (ready, page) = Audit("", app, Seq("--baseline", baseline));
        Require((ready["Status"] == "Ready" && page.Has("workshop.offers")), "audit");
        Value verify = (opt["verifier"].HasValue ? Seq("--verify-il", opt["verifier"].Resolve()) : Seq());
        Value target = work / "standalone";
        Command("weave", app, Seq(["--baseline", baseline, "--out", target, .. verify]));
        Require(Run(Seq(target / app.Name)) == expected, "standalone");
        Require(originals.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "originals modified");
        Log("PASS Workshop int overload, unchanged label, stack callback, private static invoker and export");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var tmp = new Workspace(prefix: "astra-workshop-"))
        {
            Check(parser.Parse(argv), FilePath(tmp));
        }
        return 0;
    }
}
