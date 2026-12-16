namespace Astra.Build;

internal static class CheckPoints
{
    internal const string Description = "Exercise trusted InjectionPoint providers in real CLI processes and an exported application.";

    internal static void Check(Value opt, Value work)
    {
        Value output = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll";
        Value receipt = Root / (opt["bundle"].HasValue ? "demo/receipt" : "samples/Receipt");
        Value app = (opt["bundle"].HasValue ? receipt : receipt / "App" / output) / "Receipt.App.dll";
        Value rule = (opt["bundle"].HasValue ? receipt / "mods" : receipt / "Rules" / output) / "Receipt.Rules.dll";
        Value extension = (opt["bundle"].HasValue ? receipt / "points" : receipt / "Points" / output) / "Receipt.Points.dll";
        Value originals = FromPairs(Seq(app, rule, extension).Select(p => Seq(p, Hash(p.ReadBytes()))));
        Value points = work / "扩展 tools";
        points.MakeDirectory();
        Value provider = points / extension.Name;
        Copy(extension, provider);
        Value use = Seq("--point", (AsText(provider) + "::Receipt.Points.NamedLine"));
        Value other = Seq("--point", (AsText(provider) + "::Receipt.Points.RevisedLine"));
        Value mods = Seq("--mod", rule);

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 120);

        Value Audit(Value title, Value code, Value args)
        {
            Value path = work / $"Audit-v{BuildInfo.Version}-{title}.html";
            Value report = ParseJson(Run(Seq([cli, "audit", app, .. mods, .. args, "--html", path, "--json"]), code: code)["stdout"]);
            if (opt["reports"].HasValue)
            {
                opt["reports"].MakeDirectory(parents: true, existOk: true);
                using (var @out = new NewFile(opt["reports"] / path.Name))
                {
                    @out.Write(path.ReadBytes());
                }
            }
            return Seq(report, path.ReadText());
        }

        Require(Run(Seq(app))["stdout"].Trim() == "total=45 observed=0", "original");
        var (blocked, page) = Audit("PointMissing", 2, Seq());
        Require((blocked["Status"] == "Blocked" && page.Has("AM251")), "implicit executable discovery");
        Run(Seq([cli, "plan", app, .. mods, "--point", AsText(provider)]), code: 1);
        Value invalid = ParseJson(Run(Seq([cli, "audit", app, .. mods, "--point", (AsText(provider) + "::Missing"), "--json"]), code: 2)["stdout"]);
        Require(invalid["Findings"][0]["Code"] == "AM255", "provider loader");
        Require(Run(Seq([cli, "plan", app, .. mods, .. use, .. other]), code: 2)["stderr"].Has("AM250"), "duplicate provider");
        Log("PASS missing, malformed, nonexistent and duplicate point registrations");

        Require(Run(Seq([cli, "run", app, .. mods, .. use]))["stdout"].Trim() == "total=60 observed=1", "runtime");
        Value text = Run(Seq([cli, "plan", app, .. mods, .. use, "--json"]))["stdout"];
        Value plan = ParseJson(text);
        Require((plan["SchemaVersion"] == CheckFreeze.PlanSchema && plan["Hooks"].Length == 2), "hook count");
        Require(Collect(plan["Hooks"].Select(h => h["Point"])) == Seq("ModifyArg", "Custom"), "point order");
        Require(plan["Hooks"][0]["Offsets"] == plan["Hooks"][1]["Offsets"], "different site");
        foreach (var h in (plan["Hooks"] + plan["Selections"]))
        {
            Value p = h["CustomPoint"];
            Require((p["Id"] == "receipt.named" && p["Argument"] == "ink" && p["Revision"] == "1" &&
                    p["Provider"] == "Receipt.Points/Receipt.Points.NamedLine"),
                "missing point details");
        }
        Require((!text.Has("paper") && !text.Has(AsText(work))), "nonselected literal or temporary path in plan");
        Require(Run(Seq([cli, "plan", app, .. mods, .. use]))["stdout"].Has("receipt.named"), "text plan");
        Value local = Seq("--point", (AsText(extension) + "::Receipt.Points.NamedLine"));
        Require(Run(Seq([cli, "plan", app, .. mods, .. local, "--json"]))["stdout"] == text, "relocation");
        Value baseline = work / "known.json";
        baseline.WriteText(text);
        Value compare = Seq("--baseline", baseline);
        (Value ready, page) = Audit("Point", 0, Seq([.. use, .. compare]));
        Require((ready["Status"] == "Ready" && page.Has("自定义注入点") && page.Has("receipt.named")), "ready report");
        Require(ready["Sites"][0]["Chain"].All(h => h["CustomPoint"]["Id"] == "receipt.named"), "site metadata");
        Log("PASS custom point, literal match, typed argument filter, stable offsets and path-independent plan");

        (Value drift, page) = Audit("PointChange", 3, Seq([.. other, .. compare]));
        Require((drift["Status"] == "Review" && Distinct(drift["Findings"].Select(f => f["Code"])) == Distinct(Seq("AM254")) &&
                page.Has("RevisedLine")),
            "review");
        Value stop = work / "blocked";
        Require(!Truthy(Run(Seq([cli, "run", app, .. mods, .. other, .. compare]), code: 3)["stdout"]), "executed after review");
        Run(Seq([cli, "weave", app, .. mods, .. other, .. compare, "--out", stop]), code: 3);
        Run(Seq([cli, "weave", app, .. mods, "--out", stop]), code: 2);
        Require((!stop.Exists() && !Truthy(Collect(work.Glob("*.stage-*")))), "partial export");

        Copy(rule, work);
        (work / "rules.json").WriteText(Json(Map(
                    ("schema", 1), ("id", "receipt"), ("version", "1.0.0"), ("assembly", rule.Name),
                    ("mixins", Seq(Map(("id", "receipt.ink"), ("feature", "ink")))))));
        Value profile = work / "profile.json";
        foreach (var flags in Seq(Seq(), Seq("ink")))
        {
            profile.WriteText(Json(Map(("schema", 1), ("plugins", Seq("rules.json")), ("features", flags))));
            Value expected = (flags.HasValue ? "total=60 observed=1" : "total=45 observed=0");
            Require(Run(Seq([cli, "run", app, "--profile", profile, .. (flags.HasValue ? use : Seq())]))["stdout"].Trim() == expected,
                "profile selection");
        }
        Require(Run(Seq(cli, "audit", app, "--profile", profile), code: 2)["stdout"].Has("AM251"), "implicit registration in profile");
        Log("PASS AM254 review despite identical host bytes, no partial output and per-profile activation");

        Value export = work / "standalone";
        Value verifier = (opt["verifier"].HasValue ? Seq("--verify-il", opt["verifier"].Resolve()) : Seq());
        Run(Seq([cli, "weave", app, .. mods, .. use, .. compare, "--out", export, .. verifier]));
        Require(ParseJson((export / "astra-plan.json").ReadText()) == plan, "exported plan");
        Require(!(export / provider.Name).Exists(), "unexpected planning dependency");
        provider.Rename(points / "offline");
        Require(Run(Seq(export / app.Name))["stdout"].Trim() == "total=60 observed=1", "standalone after provider removal");
        Require(originals.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "changed input");
        Log("PASS exported application runs with the registered provider removed and original inputs intact");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var tmp = new Workspace(prefix: "astra-points-"))
        {
            Check(parser.Parse(argv), FilePath(tmp));
        }
        return 0;
    }
}
