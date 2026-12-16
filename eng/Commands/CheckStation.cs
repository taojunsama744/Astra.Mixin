namespace Astra.Build;

internal static class CheckStation
{
    internal const string Description = "Validate compile-time refmaps, named profiles, upgrade diagnostics and mapped CLI exports.";

    internal static void Check(Value opt, Value work)
    {
        Value output = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll";
        Value sample = Root / (opt["bundle"].HasValue ? "demo/station" : "samples/Station");
        var (dev, ship, upgrade) = Collect(Seq("Dev", "Ship", "Upgrade").Select(name => (opt["bundle"].HasValue ? sample / name.Lower() : sample / name / output) / "Station.App.dll"));
        Value mod = (opt["bundle"].HasValue ? sample / "mods" : sample / "Promo" / output) / "Station.Promo.dll";
        Value files = FromPairs(Seq(mod, dev, ship, upgrade).Select(p => Seq(p, Hash(p.ReadBytes()).Upper())));
        Value mods = Seq("--mod", mod);
        Value named = Seq([.. mods, "--environment", "ship"]);

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 120)["stdout"].Trim();

        Value Audit(Value name, Value host, Value args, Value code = default)
        {
            if (code.IsNull) code = 0;
            Value page = work / $"Audit-v{BuildInfo.Version}-Station{name}.html";
            Value data = ParseJson(Run(Seq([cli, "audit", host, .. args, "--html", page, "--json"]), code: code));
            if (opt["reports"].HasValue)
            {
                opt["reports"].MakeDirectory(parents: true, existOk: true);
                using (var @out = new NewFile(opt["reports"] / page.Name))
                {
                    @out.Write(page.ReadBytes());
                }
            }
            return Seq(data, page.ReadText());
        }

        Value expected = "fare=16 code=102";
        Require(Seq(dev, ship, upgrade).All(host => Run(Seq(host)) == "fare=12 code=102"), "clean versions");
        Require(Run(Seq([cli, "run", dev, .. mods])) == expected, "unmapped development host");
        Value missing = ParseJson(Run(Seq([cli, "audit", ship, .. mods, "--json"]), code: 2));
        Require(missing["Findings"].Any(f => f["Code"] == "AM112"), "implicit mapping");
        Value path = work / "车站 ship.refmap.json";
        Run(Seq(cli, "refmap", mod, "--out", path));
        Value refmap = ParseJson(path.ReadText());
        Require(ParseJson(Run(Seq(cli, "refmap", mod, "--environment", "ship"))) == refmap, "refmap export");
        Run(Seq(cli, "refmap", mod, "--out", path), code: 1);
        Run(Seq(cli, "refmap", mod, "--environment", "missing"), code: 2);
        Value method = Collect(refmap["types"][0]["methods"].Where(m => m["source"] == "Discount")).Single();
        Require((method["parameters"] == Seq("[Station.App]Station.TicketDesk") && method["static"].HasValue &&
                method["returns"] == "System.Int32"),
            "inferred CLR shape");
        Value text = Run(Seq([cli, "plan", ship, .. named, "--json"]));
        Value plan = ParseJson(text);
        Require(
            (plan["SchemaVersion"] == CheckFreeze.PlanSchema && plan["Hooks"].Length == 2 &&
                plan["Hooks"].All(h => h["Target"].Has("Shipping.K::b(System.Int32)"))),
            "integer overload");
        Value report = plan["Refmaps"].Single();
        Require(
            (report["OriginalSha256"] == files[mod] && report["OutputSha256"] != files[mod] &&
                report["OutputSha256"] == plan["Mods"][0]["Sha256"] &&
                report["Entries"].Length == 5),
            "mod images");
        Require(text == Run(Seq([cli, "plan", ship, .. mods, "--refmap", path, "--json"])), "external equivalence");
        Value baseline = work / "plan.json";
        baseline.WriteText(text);
        Value compare = Seq("--baseline", baseline);
        var (ready, page) = Audit("", ship, Seq([.. named, .. compare]));
        Require((ready["Status"] == "Ready" &&
                Seq("Refmap", "Station.TicketDesk", "Shipping.K", report["MappingSha256"]).All(s => page.Has(s))),
            "audit mapping");
        Require(Run(Seq([cli, "run", ship, .. named, .. compare])) == expected, "named deployment");

        Copy(mod, work / mod.Name);
        (work / "plugin.json").WriteText(Json(Map(
                    ("schema", 1), ("id", "station.promo"), ("version", "1.0.0"), ("assembly", mod.Name),
                    ("mixins", Seq(Map(("id", "station.promo")))))));
        Value profile = work / "station.json";
        profile.WriteText(Json(Map(("schema", 1), ("plugins", Seq("plugin.json")))));
        Require(Run(Seq(cli, "run", ship, "--profile", profile, "--environment", "ship")) == expected, "profile");
        Log("PASS Station dev and ship share one plugin, typed overloads, direct calls and an explicit profile");

        Value verify = (opt["verifier"].HasValue ? Seq("--verify-il", opt["verifier"].Resolve()) : Seq());
        Value dest = work / "export";
        Run(Seq([cli, "weave", ship, .. named, .. compare, "--out", dest, .. verify]));
        Require(
            (Run(Seq(dest / ship.Name)) == expected &&
                Hash((dest / mod.Name).ReadBytes()).Upper() == report["OutputSha256"] &&
                ParseJson((dest / "astra-plan.json").ReadText()) == plan),
            "remapped export");
        (Value failed, page) = Audit("Stale", upgrade, named, code: 2);
        Require((failed["Status"] == "Blocked" && page.Has("AM293") && page.Has("Quote")), "broken contract");
        Run(Seq([cli, "weave", upgrade, .. named, "--out", work / "blocked"]), code: 2);
        Require((!(work / "blocked").Exists() && !Truthy(Collect(work.Glob("*.stage-*")))), "partial output");

        Value modified = Clone(refmap);
        modified.Set("environment", "staging");
        path.WriteText(Json(modified));
        Value external = Seq([.. mods, "--refmap", path]);
        Value change = ParseJson(Run(Seq([cli, "audit", ship, .. external, .. compare, "--json"]), code: 3));
        Require(Collect(change["Findings"].Select(f => f["Code"])) == Seq("AM296"), "environment-only review");
        Require(!Truthy(Run(Seq([cli, "run", ship, .. external, .. compare]), code: 3)), "ran before review");
        Value replacement = Collect(refmap["types"][0]["methods"].Where(m => m["target"] == "b")).Single();
        replacement.Set("target", "q");
        path.WriteText(Json(refmap));
        (Value changed, page) = Audit("Upgrade", upgrade, Seq([.. external, .. compare]), code: 3);
        Require((changed["Status"] == "Review" && page.Has("AM296") && page.Has("Shipping.K::q")), "upgrade review");
        Require(!Truthy(Run(Seq([cli, "run", upgrade, .. external, .. compare]), code: 3)), "stale plan ran");
        Require(Run(Seq([cli, "run", upgrade, .. external])) == expected, "updated map without recompilation");
        Run(Seq([cli, "weave", upgrade, .. external, "--out", work / "migrated", .. verify]));
        Require(Run(Seq(work / "migrated" / ship.Name)) == expected, "upgraded standalone export");
        Require(files.Items().All(pair0 => Hash(pair0[0].ReadBytes()).Upper() == pair0[1]), "changed original input");
        Log("PASS Station AM293 drift, AM296 review and corrected external refmap with unchanged plugin bytes");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var folder = new Workspace(prefix: "astra-station-"))
        {
            Check(parser.Parse(argv), FilePath(folder));
        }
        return 0;
    }
}
