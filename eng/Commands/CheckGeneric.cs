namespace Astra.Build;

internal static class CheckGeneric
{
    internal const string Description = "Verify closed generic dispatch, signature validation and transactional export.";

    internal static void Check(Value opt, Value work)
    {
        Value @out = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / @out) / "Astra.Mixin.Cli.dll";
        Value root = Root / (opt["bundle"].HasValue ? "demo/generic" : "samples/Generic");
        Value app = (opt["bundle"].HasValue ? root / "app" : root / "App" / @out) / "Generic.App.dll";
        Value broken = (opt["bundle"].HasValue ? root / "broken" : root / "Broken" / @out) / app.Name;
        Value rules = (opt["bundle"].HasValue ? root / "mods" : root / "Rules" / @out) / "Generic.Rules.dll";
        Value originals = FromPairs(Seq(app, broken, rules).Select(p => Seq(p, Hash(p.ReadBytes()))));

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
            Value path = work / $"Audit-v{BuildInfo.Version}-Generic{label}.html";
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

        Value original = "boxes=4,red tags=A,7,A cost=10,10 units=5";
        Value expected = "boxes=8,red tags=A!,7,A cost=8,10 units=6";
        Require(AllEqual(Run(Seq(app)), Run(Seq(broken)), original), "unexpected original output");
        Value text = Command("plan", app, Seq("--json"));
        Value plan = ParseJson(text);
        Value hooks = plan["Hooks"];
        Value bindings = Collect(hooks.Where(h => h["GenericBinding"].HasValue).Select(h => h["GenericBinding"]));
        Require((plan["SchemaVersion"] == CheckFreeze.PlanSchema && hooks.Length == 4 && bindings.Length == 3), "generic bindings");
        Require(
            (Distinct(bindings.Select(b => b["Helper"])).Length == 3 &&
                Ordered(Collect(bindings.Select(b => Seq(b["TypeArguments"].Length, b["MethodArguments"].Length)))) == Seq(Seq(0, 1), Seq(1, 0), Seq(1, 1))),
            "wrong helper identity");
        Require(hooks.Any(h => h["Members"].Any(m => m.Has("Keep<System.Int32>(System.Int32)"))), "call view");
        Value baseline = work / "绑定 plan.json";
        baseline.WriteText(text);
        var (ready, page) = Audit("", app, Seq("--baseline", baseline));
        Value plain = Command("plan", app, Seq());
        Require(
            (ready["Status"] == "Ready" && page.Has("Box`1&lt;System.Int32&gt;") &&
                bindings.All(b => (plain.Has(b["Helper"]) && page.Has(Html(b["Helper"]))))),
            "missing closed identity");
        Require(Command("run", app, Seq("--baseline", baseline)) == expected, "wrong closed dispatch");
        Log("PASS Generic class, method, shadow, call selector and fallback isolation");

        (Value invalid, page) = Audit("Broken", broken, Seq(), code: 2);
        Require(
            (invalid["Status"] == "Blocked" && page.Has("AM332") &&
                invalid["Findings"].Any(f => (f["Code"] == "AM332" && f["Id"] == "inventory.packing"))),
            "changed constraint did not block");
        Value altered = ParseJson(text);
        Collect(altered["Hooks"].Where(h => h["GenericBinding"].HasValue)).First()["GenericBinding"].Set("Helper", "fake");
        Value bad = work / "tampered.json";
        bad.WriteText(Json(altered));
        Require(Command("audit", app, Seq("--baseline", bad, "--json"), code: 2).Has("AM160"), "tampered helper");
        Command("weave", broken, Seq("--out", work / "bad"), code: 2);
        Require((!(work / "bad").Exists() && !Truthy(Collect(work.Glob("*.stage-*")))), "partial output");
        Value verify = (opt["verifier"].HasValue ? Seq("--verify-il", opt["verifier"].Resolve()) : Seq());
        Value target = work / "standalone";
        Command("weave", app, Seq(["--baseline", baseline, "--out", target, .. verify]));
        Require((Run(Seq(target / app.Name)) == expected && ParseJson((target / "astra-plan.json").ReadText()) == plan), "standalone");
        Require(originals.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "originals modified");
        Log("PASS Generic AM332 blocks changed constraints, no partial output, verified standalone");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var tmp = new Workspace(prefix: "astra-generic-"))
        {
            Check(parser.Parse(argv), FilePath(tmp));
        }
        return 0;
    }
}
