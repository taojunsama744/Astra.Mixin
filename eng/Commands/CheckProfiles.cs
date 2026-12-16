namespace Astra.Build;

internal static class CheckProfiles
{
    internal const string Description = "Run two profiles against real plugin DLLs, including drift, conflicts and standalone export.";

    internal static void Check(Value opt, Value work)
    {
        Value output = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll";
        Value pulse = Root / (opt["bundle"].HasValue ? "demo/pulse" : "samples/Pulse");
        Value app = (opt["bundle"].HasValue ? pulse : pulse / "App" / output) / "Pulse.App.dll";
        Value source = pulse / (opt["bundle"].HasValue ? "profile" : "Profiles");
        Value folder = work / "带空格 profiles";
        CopyTree(source, folder);
        if (!opt["bundle"].HasValue)
        {
            foreach (var name in Seq([.. CheckPulse.MODS, "Fixed"]))
            {
                Copy(pulse / name / output / $"Pulse.{name}.dll", folder);
            }
        }
        var (standard, lite) = Seq(folder / "standard.json", folder / "lite.json");
        Value inputs = FromPairs(Seq([app, .. folder.Glob("*.dll")]).Select(p => Seq(p, Hash(p.ReadBytes()))));

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 120);

        Value Audit(Value name, Value path, Value code, Value extra)
        {
            Value report = work / $"Audit-v{BuildInfo.Version}-{name}.html";
            Value result = ParseJson(Run(Seq([cli, "audit", app, "--profile", path, .. extra, "--json", "--html", report]), code: code)["stdout"]);
            Value page = report.ReadText();
            if (opt["reports"].HasValue)
            {
                opt["reports"].MakeDirectory(parents: true, existOk: true);
                using (var stream = new NewFile(opt["reports"] / report.Name))
                {
                    stream.Write(report.ReadBytes());
                }
            }
            return Seq(result, page);
        }

        Value Read(Value path)
        {
            return ParseJson(path.ReadText());
        }

        void Save(Value path, Value data)
        {
            path.WriteText(Json(data));
        }

        Value resolved = ParseJson(Run(Seq(cli, "resolve", standard, "--json"))["stdout"]);
        Value order = Seq("pulse.guard", "pulse.scale", "pulse.stats", "pulse.tariff");
        Require(resolved["LoadOrder"] == order, "unexpected order");
        Value args = Seq("--profile", standard);
        Require(Run(Seq(cli, "resolve", standard))["stdout"].Has("Disabled"), "disabled plugin absent");
        Require(Run(Seq(cli, "plan", app, "--profile", lite))["stdout"].Has("FeatureOff"), "feature absent");
        Require(Run(Seq([cli, "run", app, .. args]))["stdout"].Trim() == CheckPulse.Expected(CheckPulse.MODS), "standard");
        Require(Run(Seq(cli, "run", app, "--profile", lite))["stdout"].Trim() == CheckPulse.Expected(Seq("Guard", "Scale")), "lite");
        Value baseline = work / "baseline.json";
        Value original = Run(Seq([cli, "plan", app, .. args, "--json"]))["stdout"];
        baseline.WriteText(original);
        Value plan = Read(baseline);
        Require((plan["SchemaVersion"] == CheckFreeze.PlanSchema && plan["Profile"] == resolved && plan["Hooks"].Length == 5), "plan");
        Require(!original.Has(AsText(work)), "plan includes path");
        var (report, page) = Audit("Profile", standard, 0, Seq("--baseline", baseline));
        Require((report["Profile"] == resolved && report["Status"] == "Ready" && page.Has("插件已禁用")), "report");
        Value copy = work / "relocated";
        CopyTree(folder, copy);
        Value config = Read(standard);
        config["plugins"].ReverseItems();
        Save(copy / standard.Name, config);
        Require(Run(Seq(cli, "plan", app, "--profile", copy / standard.Name, "--json"))["stdout"] == original, "path/order drift");
        Log("PASS profile order, full and lite execution, CLI reports, path-independent plan");

        (report, page) = Audit("ProfileChange", lite, 3, Seq("--baseline", baseline));
        Require((report["Status"] == "Review" && page.Has("AM248") && page.Has("功能未开启")), "drift");
        Value blocked = work / "blocked";
        Require(!Truthy(Run(Seq(cli, "run", app, "--profile", lite, "--baseline", baseline), code: 3)["stdout"]), "ran host");
        Run(Seq(cli, "weave", app, "--profile", lite, "--baseline", baseline, "--out", blocked), code: 3);
        Value empty = work / "empty";
        empty.MakeDirectory();
        foreach (var extra in Seq(Seq("--mod", folder / "Pulse.Guard.dll"), Seq("--mods", empty), args))
        {
            Run(Seq([cli, "plan", app, .. args, .. extra]), code: 1);
        }
        Require(!blocked.Exists(), "drift published a directory");
        Log("PASS AM248 review gate, no host execution or partial output, no mixed modes");

        Value export = work / "standalone";
        Value verifier = (opt["verifier"].HasValue ? Seq("--verify-il", opt["verifier"].Resolve()) : Seq());
        Run(Seq([cli, "weave", app, .. args, "--baseline", baseline, .. verifier, "--out", export]));
        Require((Read(export / "astra-plan.json") == plan && !(export / "Pulse.Fixed.dll").Exists()), "export");
        Require(Run(Seq(export / app.Name))["stdout"].Trim() == CheckPulse.Expected(CheckPulse.MODS), "standalone");
        Require(inputs.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "input mutation");

        config.Set("disabled", Seq("pulse.guard", "pulse.fixed"));
        Value custom = folder / "custom.json";
        Save(custom, config);
        Require(Run(Seq(cli, "resolve", custom))["stdout"].Has("PluginAbsent"), "inactive optional");
        Require(Run(Seq(cli, "run", app, "--profile", custom))["stdout"].Trim() == CheckPulse.Expected(Seq("Scale", "Tariff")),
            "disabled guard");
        config.Set("disabled", Seq("pulse.scale", "pulse.fixed"));
        Save(custom, config);
        Require(Run(Seq(cli, "resolve", custom), code: 2)["stderr"].Has("AM242"), "required dependency");
        config.Set("disabled", Seq());
        Save(custom, config);
        Require(Run(Seq(cli, "audit", app, "--profile", custom), code: 2)["stdout"].Has("AM184"), "exclusive ownership");
        Value scale = folder / "scale.json";
        Value data = Read(scale);
        data.Set("version", "2.0.0");
        Save(scale, data);
        Require(Run(Seq(cli, "resolve", standard), code: 2)["stderr"].Has("AM243"), "exclusive upper bound");
        data.Set("version", "1.2.0");
        data.Set("before", Seq("pulse.guard"));
        Save(scale, data);
        (report, page) = Audit("ProfileCycle", standard, 2, Seq());
        Require((report["Status"] == "Blocked" && page.Has("AM244") &&
                report["Findings"][0]["Message"].Has("pulse.guard -> pulse.scale -> pulse.guard")),
            "cycle path");
        Run(Seq([cli, "weave", app, .. args, "--out", blocked]), code: 2);
        Require((!blocked.Exists() && !Truthy(Collect(work.Glob("*.stage-*")))), "partial output");
        data.Pop("before");
        data.Set("name", "<script>alert(0)</script>");
        Save(scale, data);
        Value escaped = work / "escaped.html";
        Run(Seq([cli, "audit", app, .. args, "--html", escaped]));
        Value html = escaped.ReadText();
        Require((html.Has("&lt;script&gt;") && !html.Has("<script>")), "unescaped metadata");
        Log("PASS export, disabled dependency, optional integration, conflict, versions, cycle and HTML escaping");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var tmp = new Workspace(prefix: "astra-profile-"))
        {
            Check(parser.Parse(argv), FilePath(tmp));
        }
        return 0;
    }
}
