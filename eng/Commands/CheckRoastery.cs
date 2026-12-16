namespace Astra.Build;

internal static class CheckRoastery
{
    internal const string Description = "Exercise typed local capture, literal changes and exclusive operation redirects in the CLI.";

    internal static void Check(Value opt, Value work)
    {
        Value @out = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / @out) / "Astra.Mixin.Cli.dll";
        Value sample = Root / (opt["bundle"].HasValue ? "demo/roastery" : "samples/Roastery");

        Value Image(Value name, Value folder = default)
        {
            if (folder.IsNull) folder = "mods";
            Value parent = (opt["bundle"].HasValue ? sample / folder : sample / name / @out);
            return parent / $"Roastery.{name}.dll";
        }

        var (app, rates, labels, exact) = Seq(Image("App", ""), Image("Rates"), Image("Labels"), Image("Exact", "extra"));
        Value inputs = FromPairs(Seq(app, rates, labels, exact).Select(p => Seq(p, Hash(p.ReadBytes()))));
        Value mods = Seq("--mod", rates, "--mod", labels);

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 120)["stdout"].Trim();

        Value Audit(Value name, Value args, Value code = default)
        {
            if (code.IsNull) code = 0;
            Value path = work / $"Audit-v{BuildInfo.Version}-Roastery{name}.html";
            Value Audit = ParseJson(Run(Seq([cli, "audit", app, .. mods, .. args, "--json", "--html", path]), code: code));
            if (opt["reports"].HasValue)
            {
                opt["reports"].MakeDirectory(parents: true, existOk: true);
                using (var output = new NewFile(opt["reports"] / path.Name))
                {
                    output.Write(path.ReadBytes());
                }
            }
            return Seq(Audit, path.ReadText());
        }

        Require(Run(Seq(app)) == "retail total=9", "original order");
        Require(Run(Seq(cli, "run", app, "--mod", rates)) == "retail total=13", "special price and wrap");
        Require(Run(Seq(cli, "run", app, "--mod", labels)).Lines() == Seq("beans=8 packing=1", "retail-gift total=10"), "label only");
        Value expected = Seq("beans=10 packing=3", "retail-gift total=15");
        Value text = Run(Seq([cli, "plan", app, .. mods, "--json"]));
        Require(text == Run(Seq(cli, "plan", app, "--mod", labels, "--mod", rates, "--json")), "plugin order");
        Value plan = ParseJson(text);
        Require((plan["SchemaVersion"] == CheckFreeze.PlanSchema && plan["Hooks"].Length == 5), "schema and hook count");
        Value typed = Collect(plan["Hooks"].Where(h => h["Point"] == "ModifyVariable")).Single();
        Value capture = Collect(plan["Hooks"].Where(h => h["Point"] == "InvokeAssign")).Single();
        Require(
            (typed["LocalTypeOrdinal"] == 1 && typed["LocalIndex"] == 1 && typed["Offsets"] == capture["Offsets"] &&
                Collect(capture["CapturedLocals"].Select(c => c["TypeOrdinal"])) == Seq(0, 1)),
            "slot and assignment");
        Value view = ParseJson(Run(Seq(cli, "locals", app, "Roastery.Order::Prepare", "--json"))).Single();
        Value store = Collect(view["Sites"].Where(s => s["Offset"] == typed["Offsets"][0])).Single();
        Require((store["Live"] == Seq(0) && store["LiveAfter"] == Seq(0, 1) && view["Sites"].Any(s => s["LoadedLocal"] == 1)),
            "live before and after");
        Require((!text.Has("retail") && text.Has("ldstr sha256=")), "literal privacy");
        Value baseline = work / "original.json";
        baseline.WriteText(text);
        Value compare = Seq("--baseline", baseline);
        var (ready, page) = Audit("", compare);
        Require((ready["Status"] == "Ready" &&
                Seq("Field Read", "ArrayWrite", "TypeOrdinal=1", "ldstr sha256=").All(s => page.Has(s))),
            "audit labels");
        Require(Run(Seq([cli, "run", app, .. mods, .. compare])).Lines() == expected, "joint behavior");
        Log("PASS Roastery exact types, post-store liveness and four plugin combinations");

        Value dest = work / "export";
        Value verify = (opt["verifier"].HasValue ? Seq("--verify-il", opt["verifier"].Resolve()) : Seq());
        Run(Seq([cli, "weave", app, .. mods, .. compare, "--out", dest, .. verify]));
        Require((Run(Seq(dest / app.Name)).Lines() == expected && ParseJson((dest / "astra-plan.json").ReadText()) == plan),
            "standalone result");
        (Value blocked, page) = Audit("Conflict", Seq("--mod", exact), code: 2);
        Value conflict = Collect(blocked["Findings"].Where(x => x["Code"] == "AM134")).Single();
        Require(
            (blocked["Status"] == "Blocked" &&
                Distinct(conflict["Participants"].Select(p => p["Id"])) == Distinct(Seq("roastery.labels", "roastery.exact")) &&
                page.Has("ModifyArray")),
            "array claims");
        Run(Seq([cli, "weave", app, .. mods, "--mod", exact, "--out", work / "blocked"]), code: 2);
        Require((!(work / "blocked").Exists() && !Truthy(Collect(work.Glob("*.stage-*")))), "partial output");

        typed.Set("LocalTypeOrdinal", Nil);
        baseline.WriteText(Json(plan));
        Value changed = ParseJson(Run(Seq([cli, "audit", app, .. mods, .. compare, "--json"]), code: 3));
        Require((changed["Status"] == "Review" && changed["Findings"].Any(f => f["Code"] == "AM163")), "rank drift");
        Require(!Truthy(Run(Seq([cli, "run", app, .. mods, .. compare]), code: 3)), "ran after selector change");
        Require(inputs.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "modified inputs");
        Log("PASS verified export, AM134 array write conflict and AM163 on changed policy at the same slot");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var folder = new Workspace(prefix: "astra-roastery-"))
        {
            Check(parser.Parse(argv), FilePath(folder));
        }
        return 0;
    }
}
