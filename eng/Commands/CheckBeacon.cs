namespace Astra.Build;

internal static class CheckBeacon
{
    internal const string Description = "Check per-request planning, rule lifetimes, review gates and policy-free export.";

    internal static void Check(Value opt, Value work)
    {
        Value @out = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / @out) / "Astra.Mixin.Cli.dll";
        Value root = Root / (opt["bundle"].HasValue ? "demo/beacon" : "samples/Beacon");
        Value app = (opt["bundle"].HasValue ? root : root / "App" / @out) / "Beacon.App.dll";
        Value rules = (opt["bundle"].HasValue ? root / "mods" : root / "Rules" / @out) / "Beacon.Rules.dll";
        Value source = (opt["bundle"].HasValue ? root / "policy" : root / "Policy" / @out) / "Beacon.Policy.dll";
        Value originals = FromPairs(Seq(app, rules, source).Select(p => Seq(p, Hash(p.ReadBytes()))));
        Value policy = work / "策略" / source.Name;
        policy.Parent.MakeDirectory();
        Copy(source, policy);
        Value service = Seq("--service", (AsText(policy) + "::Beacon.DisplayService"));
        Value maintenance = Seq("--config-plugin", (AsText(policy) + "::Beacon.Maintenance"));
        Value client = Seq(["--side", "client", .. service]);

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 120)["stdout"].Trim();

        Value Command(Value task, Value args, Value code = default)
        {
            if (code.IsNull) code = 0;
            return Run(Seq([cli, task, app, "--mod", rules, .. args]), code: code);
        }

        Value Audit(Value label, Value args, Value code = default)
        {
            if (code.IsNull) code = 0;
            Value path = work / $"Audit-v{BuildInfo.Version}-Beacon{label}.html";
            Value data = ParseJson(Command("audit", Seq([.. args, "--json", "--html", path]), code: code));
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

        Require(AllEqual(Run(Seq(app)), Command("run", Seq()), "board=30 kiosk=30"), "neutral side");
        Require(Command("run", Seq("--side", "server")) == "board=31 kiosk=31", "server dispatch");
        Require(Command("run", client) == "board=25 kiosk=30", "partial display rollout");
        Require(Command("run", Seq([.. client, "--flag", "kiosk", "--flag", "evening"])) == "board=20 kiosk=20", "evening");
        Require(Command("run", Seq([.. client, "--flag", "kiosk", .. maintenance])) == "board=30 kiosk=25", "first veto");
        Log("PASS Beacon neutral, server and client sides, gated rollout, service points and explicit config plugin");

        Value text = Command("plan", Seq([.. client, "--json"]));
        Require(text == Command("plan", Seq("--side", "client", "--service", (AsText(source) + "::Beacon.DisplayService"), "--json")),
            "policy path leaked into plan");
        Value @base = ParseJson(text);
        Value env = @base["Environment"];
        Require((@base["SchemaVersion"] == CheckFreeze.PlanSchema && env["Side"] == "Client" && env["Flags"] == Seq()), "side");
        Require(AllEqual(
                env["Services"][0]["Id"], env["ConfigPlugins"][0]["Service"], env["ServicePoints"][0]["Service"],
                "beacon.service"),
            "extension origin");
        Require(
            (Collect(env["Decisions"].Select(d => d["Apply"])) == Seq(true, false, false, false) &&
                Collect(env["Decisions"].Select(d => d["Votes"].Length)) == Seq(1, 1, 0, 0)),
            "decision trace");
        Require((@base["Groups"].Length == 1 && @base["Groups"][0]["TargetType"] == "Beacon.Board"), "class scope");
        Value plan = work / "规划.json";
        plan.WriteText(text);
        Value baseline = Seq("--baseline", plan);
        var (ready, page) = Audit("", Seq([.. client, .. baseline]));
        Value plain = Command("plan", client);
        Require(
            (ready["Status"] == "Ready" && ready["Environment"] == env &&
                Seq("beacon.service", "beacon.line", "Kiosk rollout is closed").All(value => (plain.Has(value) && page.Has(value)))),
            "audit identity");
        (Value changed, page) = Audit("Review", Seq([.. client, .. maintenance, "--flag", "kiosk", .. baseline]), code: 3);
        Require(
            (Distinct(Seq("AM326", "AM327")) <= Distinct(changed["Findings"].Select(f => f["Code"])) &&
                page.Has("Board &lt;maintenance&gt;") &&
                !page.Has("<maintenance>")),
            "decision review and escaping");
        Require(!Truthy(Command("run", Seq([.. client, "--flag", "unused", .. baseline]), code: 3)), "unexpected launch");
        Command("weave", Seq([.. client, "--flag", "kiosk", .. baseline, "--out", work / "review"]), code: 3);
        var (invalid, _) = Audit("Blocked", Seq([.. client, "--flag", "require-both"]), code: 2);
        Require((invalid["Status"] == "Blocked" && invalid["Findings"][0]["Code"] == "AM323" &&
                invalid["Findings"][0]["Message"].Has("OnPlanReady")),
            "failed final approval");
        Command("weave", Seq([.. client, "--flag", "require-both", "--out", work / "bad"]), code: 2);
        Require((!(work / "bad").Exists() && !(work / "review").Exists() && !Truthy(Collect(work.Glob("*.stage-*")))), "partial output");
        Log("PASS Beacon deterministic context, review, escaped decision reasons, rejection and no partial output");

        foreach (var (error, args) in Seq(
            Seq("AM320", Seq("--side", "unknown")), Seq("AM320", Seq("--flag", "bad!")),
            Seq("AM324", Seq("--config-plugin", service[1])), Seq("AM324", Seq("--service", maintenance[1])),
            Seq("AM321", Seq([.. client, .. service])), Seq("AM251", Seq("--side", "client"))))
        {
            Value report = ParseJson(Command("audit", Seq([.. args, "--json"]), code: 2));
            Require(report["Findings"].Any(f => f["Code"] == error), $"expected {error} for {args}");
        }
        @base["Environment"]["Decisions"][1].Set("Apply", true);
        Value altered = work / "altered.json";
        altered.WriteText(Json(@base));
        Require(Command("audit", Seq([.. client, "--baseline", altered, "--json"]), code: 2).Has("AM160"), "tampered veto");
        Value verify = (opt["verifier"].HasValue ? Seq("--verify-il", opt["verifier"].Resolve()) : Seq());
        Value target = work / "standalone";
        Command("weave", Seq([.. client, .. baseline, "--out", target, .. verify]));
        policy.Rename(work / "unavailable");
        Require(
            (!(target / source.Name).Exists() && Run(Seq(target / app.Name)) == "board=25 kiosk=30" &&
                ParseJson((target / "astra-plan.json").ReadText()) == ParseJson(text)),
            "standalone");
        Require(originals.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "originals modified");
        Log("PASS Beacon provider validation, snapshot integrity and independent export without planning extensions");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var tmp = new Workspace(prefix: "astra-beacon-"))
        {
            Check(parser.Parse(argv), FilePath(tmp));
        }
        return 0;
    }
}
