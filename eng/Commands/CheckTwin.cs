namespace Astra.Build;

internal static class CheckTwin
{
    internal const string Description = "Verify per-class planning, callback cancellation and transactional export in Twin.";

    internal static void Check(Value opt, Value work)
    {
        Value @out = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / @out) / "Astra.Mixin.Cli.dll";
        Value root = Root / (opt["bundle"].HasValue ? "demo/twin" : "samples/Twin");
        Value app = (opt["bundle"].HasValue ? root / "app" : root / "App" / @out) / "Twin.App.dll";
        Value broken = (opt["bundle"].HasValue ? root / "broken" : root / "Broken" / @out) / app.Name;
        Value rules = (opt["bundle"].HasValue ? root / "mods" : root / "Rules" / @out) / "Twin.Rules.dll";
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
            Value path = work / $"Audit-v{BuildInfo.Version}-Twin{label}.html";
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

        Require(AllEqual(Run(Seq(app)), Run(Seq(broken)), "north=12 south=18"), "unexpected original prices");
        Value expected = "north=10 south=19";
        Value text = Command("plan", app, Seq("--json"));
        Value plan = ParseJson(text);
        Value names = Seq("Twin.North", "Twin.South");
        Require((plan["SchemaVersion"] == CheckFreeze.PlanSchema &&
                Collect(plan["MixinTargets"].Select(m => m["TargetType"])) == names),
            "owners");
        Require(Collect(plan["Groups"].Select(g => Seq(g["TargetType"], g["Matched"]))) == Collect(names.Select(s => Seq(s, 1))),
            "group bounds");
        Require((plan["Hooks"].Length == 4 &&
                Total(Collect(plan["Hooks"].Select(h => (h["CallbackId"] == "voucher" && h["CancelOnSet"].HasValue)))) == 2),
            "callback dispatch");
        Value baseline = work / "双店 plan.json";
        baseline.WriteText(text);
        var (ready, page) = Audit("", app, Seq("--baseline", baseline));
        Value plain = Command("plan", app, Seq());
        Require(
            (ready["Status"] == "Ready" && ready["MixinTargets"] == plan["MixinTargets"] &&
                ((names + Seq("voucher", "CancelOnSet"))).All(s => (page.Has(s) && plain.Has(s)))),
            "missing diagnostic");
        Require(Command("run", app, Seq("--baseline", baseline)) == expected, "independent branches");
        Log("PASS Twin shared ID, interface receiver, static bridges, cancellation and two group bounds");

        (Value invalid, page) = Audit("Broken", broken, Seq(), code: 2);
        Value finding = Collect(invalid["Findings"].Where(f => f["Code"] == "AM196")).Single();
        Require(
            (finding["Target"] == "Twin.South" && invalid["Status"] == "Blocked" && page.Has("AM196") &&
                Collect(invalid["Groups"].Select(g => g["Matched"])) == Seq(1, 0)),
            "wrong failed class");
        Command("weave", broken, Seq("--out", work / "bad"), code: 2);
        Require((!(work / "bad").Exists() && !Truthy(Collect(work.Glob("*.stage-*")))), "partial output");
        Value verify = (opt["verifier"].HasValue ? Seq("--verify-il", opt["verifier"].Resolve()) : Seq());
        Value target = work / "standalone";
        Command("weave", app, Seq(["--baseline", baseline, "--out", target, .. verify]));
        Require((Run(Seq(target / app.Name)) == expected && ParseJson((target / "astra-plan.json").ReadText()) == plan), "standalone");
        Require(originals.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "originals modified");
        Log("PASS Twin AM196 isolates the missing second method, no partial output, verified standalone");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var tmp = new Workspace(prefix: "astra-twin-"))
        {
            Check(parser.Parse(argv), FilePath(tmp));
        }
        return 0;
    }
}
