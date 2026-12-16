namespace Astra.Build;

internal static class CheckMembers
{
    internal const string Description = "Verify independent member mixins, upgrade guards and the standalone Ledger export.";

    internal static void Check(Value opt, Value work)
    {
        Value output = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll";

        Value Sample(Value name)
        {
            Value path = Root / "samples/Ledger" / name / output;
            if (opt["bundle"].HasValue)
            {
                path = Root / "demo/ledger" / (name == "App" ? "" : "mods");
            }
            return path / $"Ledger.{name}.dll";
        }

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 90)["stdout"].Trim();

        var (host, bonus, pair) = Collect(Seq("App", "Bonus", "Pair").Select(Sample));
        Value original = FromPairs(Seq(host, bonus, pair).Select(f => Seq(f, Hash(f.ReadBytes()))));
        Value mods = Seq("--mod", bonus, "--mod", pair);
        Value expected = "A=12,31 B=12 balances=31,12";
        Require(Run(Seq(host)) == "A=10,20 B=10 balances=20,10", "clean host");
        Require(Run(Seq([cli, "run", host, .. mods.Slice(Nil, 2)])) == "A=12,26 B=12 balances=26,12", "bonus in isolation");
        Require(Run(Seq([cli, "run", host, .. mods.Slice(2, Nil)])) == "A=10,25 B=10 balances=25,10", "pair in isolation");
        Value initial = Run(Seq([cli, "plan", host, .. mods, "--json"]));
        Require(initial == Run(Seq(cli, "plan", host, "--mod", pair, "--mod", bonus, "--json")), "different input order");
        Value saved = work / "saved.json";
        saved.WriteText(initial);
        Value baseline = Seq("--baseline", saved);
        Value plan = ParseJson(initial);
        Value members = plan["Members"];
        Require((plan["SchemaVersion"] == CheckFreeze.PlanSchema && plan["Hooks"].Length == 2 && members.Length == 8), "member plan");
        foreach (var kind in Seq("UniqueField", "UniqueMethod"))
        {
            Value names = Collect(members.Where(m => m["Kind"] == kind).Select(m => m["Name"]));
            Require(AllEqual(names.Length, Distinct(names).Length, 2), $"{kind} collision");
        }
        Require(Run(Seq([cli, "run", host, .. mods, .. baseline])) == expected, "guarded launch");
        Value report = work / $"Audit-v{BuildInfo.Version}-Members.html";
        Value reply = ParseJson(Run(Seq([cli, "audit", host, .. mods, .. baseline, "--json", "--html", report])));
        Value page = report.ReadText();
        Require(
            (reply["Status"] == "Ready" && reply["Members"] == members && page.Has("ShadowMethod") &&
                page.Has("&lt;&gt;Astra_") &&
                !page.Has("<>Astra_")),
            "audit lost bindings or escaped them incorrectly");
        if (opt["reports"].HasValue)
        {
            opt["reports"].MakeDirectory(parents: true, existOk: true);
            using (var reportOutput = new NewFile(opt["reports"] / report.Name))
            {
                reportOutput.Write(report.ReadBytes());
            }
        }
        Log("PASS two isolated plugins, two accounts, reversed plan order, guarded launch and member reports");

        // Change only the private calculation used through Shadow. Earn itself is unchanged.
        Value revised = work / "revised";
        revised.MakeDirectory();
        Value cs = (Root / "samples/Ledger/App/Program.cs").ReadText();
        (revised / "Program.cs").WriteText(cs.Replace("2 * visit", "3 * visit"));
        (revised / "Ledger.App.csproj").WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n      <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework>\n        <ImplicitUsings>enable</ImplicitUsings>\n        <AssemblyVersion>{BuildInfo.Properties.FindText("PropertyGroup/AssemblyVersion")}</AssemblyVersion>\n      </PropertyGroup></Project>");
        Run(Seq("build", revised, "--disable-build-servers", "-m:1", "--source", work, "-c", opt["configuration"]));
        Value changed = revised / output / host.Name;
        Value drift = ParseJson(Run(Seq([cli, "audit", changed, .. mods, .. baseline, "--json"]), code: 3));
        Require((drift["Status"] == "Review" &&
                drift["Findings"].Any(d => (d["Code"] == "AM176" && d["Id"] == "ledger.bonus"))),
            "missed private calculation change");
        Require(Run(Seq([cli, "run", changed, .. mods, .. baseline]), code: 3) == "", "host ran despite review");
        Run(Seq([cli, "weave", changed, .. mods, .. baseline, "--out", "blocked"]), code: 3);
        Require(!(work / "blocked").Exists(), "failed export left a directory");
        Log("PASS private implementation drift stops run and weave with AM176");

        Value dest = work / "export";
        Run(Seq([cli, "weave", host, .. mods, .. baseline, "--out", dest]));
        Require(ParseJson((dest / "astra-plan.json").ReadText()) == plan, "different export plan");
        if (opt["verifier"].HasValue)
        {
            Value line = Collect(Reversed(Run(Seq("--list-runtimes")).Lines()).Where(s => s.StartsWith("Microsoft.NETCore.App 11."))).First();
            var (_, version, location) = line.Split(" ", 2);
            Value fx = FilePath(location.Trim("[]")) / version;
            Execute(
                Seq(
                    opt["verifier"].Resolve(), "-s", "System.Private.CoreLib", "-r", fx / "*.dll", "-r", dest / "*.dll",
                    dest / host.Name, dest / bonus.Name, dest / pair.Name, "-c", "--statistics"),
                check: true, timeout: 90);
        }
        Value standalone = work / "without templates";
        standalone.MakeDirectory();
        foreach (var name in Seq(host.Name, (host.Stem + ".runtimeconfig.json"), "Astra.Mixin.dll"))
        {
            Copy(dest / name, standalone / name);
        }
        Require((Run(Seq(dest / host.Name)) == expected && Run(Seq(standalone / host.Name)) == expected), "template DLL still required");
        Require(original.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "input modified");
        Log("PASS Ledger export works with just the woven host, runtimeconfig and contract");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var folder = new Workspace(prefix: "astra-members-"))
        {
            Check(parser.Parse(argv), FilePath(folder));
        }
        return 0;
    }
}
