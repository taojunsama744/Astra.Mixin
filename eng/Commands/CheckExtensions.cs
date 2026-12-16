namespace Astra.Build;

internal static class CheckExtensions
{
    internal const string Description = "End-to-end checks for interface dispatch and exclusive replacements in the current release.";

    internal static void Check(Value opt, Value work)
    {
        Value output = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll";

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 100)["stdout"].Trim();

        Value Sample(Value name)
        {
            Value root = Root / "samples/Ledger" / name / output;
            if (opt["bundle"].HasValue)
            {
                root = Root / "demo" / Map(("App", "ledger"), ("Api", "rewards/lib")).Get(name, "rewards/mods");
            }
            return root / $"Ledger.{name}.dll";
        }

        Value host = Sample("App");
        Value Report(Value label, Value args, Value code = default)
        {
            if (code.IsNull) code = 0;
            Value path = work / $"Audit-v{BuildInfo.Version}-{label}.html";
            Value data = ParseJson(Run(Seq([cli, "audit", host, .. args, "--json", "--html", path]), code: code));
            Value page = path.ReadText();
            Require((page.Has("Ledger.Api.IRewards") && page.Has("&lt;&gt;Astra_") && !page.Has("<script")), "interface HTML");
            if (opt["reports"].HasValue)
            {
                opt["reports"].MakeDirectory(parents: true, existOk: true);
                using (var destination = new NewFile(opt["reports"] / path.Name))
                {
                    destination.Write(path.ReadBytes());
                }
            }
            return Seq(data, page);
        }

        Value api = Sample("Api");
        Value mods = work / "separate mods";
        mods.MakeDirectory();
        Value paths = Map();
        foreach (var name in Seq("Rewards", "Promo", "Rate"))
        {
            paths.Set(name, FilePath(Copy(Sample(name), mods)));
        }
        Value inputs = FromPairs(Seq([host, api, .. paths.Values()]).Select(f => Seq(f, Hash(f.ReadBytes()))));
        Value library = Seq("--lib", api.Parent);
        Value allMods = Seq(["--mods", mods, .. library]);
        Value normal = "A=10,20 B=10 balances=20,10";
        Value @double = "A=12,26 B=12 balances=26,12";
        Value triple = "A=13,29 B=13 balances=29,13";
        foreach (var count in Range(4))
        {
            foreach (var combo in Combinations(paths, count))
            {
                Value options = Collect(combo.SelectMany(name => Seq("--mod", paths[name])));
                Value expected = normal;
                if ((combo.Has("Rewards") && combo.Has("Promo")))
                {
                    expected = (combo.Has("Rate") ? triple : @double);
                }
                Require(Run(Seq([cli, "run", host, .. options, .. library])) == expected, $"bad result for {combo}");
            }
        }
        Log("PASS all eight provider, consumer and overwrite combinations with two independent accounts");

        Require(Run(Seq(cli, "audit", host, "--mods", mods, "--json"), code: 2).Has("AM150"), "missing API accepted");
        Value planText = Run(Seq([cli, "plan", host, .. allMods, "--json"]));
        Value plan = ParseJson(planText);
        Require((plan["SchemaVersion"] == CheckFreeze.PlanSchema && plan["Interfaces"].Length == 1 && plan["Hooks"].Length == 1), "plan counts");
        Value contract = plan["Interfaces"][0];
        Require((contract["ContractAssembly"] == "Ledger.Api" && contract["Slots"].Length == 2), "wrong dispatch map");
        Require(Collect(plan["Members"].Where(m => m["Kind"] == "Overwrite").Select(m => m["Name"])) == Seq("Bonus"), "wrong overwrite");
        Require(Distinct(plan["Dependencies"].Select(d => d["Name"])) == Distinct(Seq("Ledger.Api")), "wrong dependency list");
        Value baseline = work / "plan.json";
        baseline.WriteText(planText);
        Value guard = Seq("--baseline", baseline);
        var (ready, page) = Report("Rewards", Seq([.. allMods, .. guard]));
        Require((ready["Status"] == "Ready" && ready["ComparedToBaseline"].HasValue && ready["Interfaces"] == plan["Interfaces"] && page.Has("Overwrite") && page.Has("get_Visits")), "saved plan mismatch");
        Value disabled = Seq(["--mod", paths["Promo"], "--mod", paths["Rate"], .. library]);
        Value review = ParseJson(Run(Seq([cli, "audit", host, .. disabled, .. guard, "--json"]), code: 3));
        Require(review["Findings"].Any(f => f["Code"] == "AM185"), "lost interface not reported");
        Require(Run(Seq([cli, "run", host, .. disabled, .. guard]), code: 3) == "", "host executed during review");
        Value stale = work / "stale.json";
        stale.WriteText(Json(Merge(plan, Map(("SchemaVersion", 2)))));
        Require(Run(Seq([cli, "audit", host, .. allMods, "--baseline", stale, "--json"]), code: 2).Has("AM160"), "invalid schema");
        Log("PASS missing contract, current schema, saved plan comparison and guarded interface removal");

        // A second provider and a second replacement should both be visible in a single audit.
        Value rival = work / "rival";
        rival.MakeDirectory();
        Value references = JoinText(Collect(Seq(api, host, cli.WithName("Astra.Mixin.dll")).Select(f => $"<Reference Include=\"{f.Stem}\" HintPath={QuoteXml(AsText(f))} Private=\"false\" />")));
        (rival / "Rival.csproj").WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n        <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>\n        <ItemGroup>{references}</ItemGroup></Project>");
        (rival / "Rival.cs").WriteText("using Astra.Mixin;\n        using Ledger.Api;\n        [Mixin(typeof(Ledger.Account), Id=\"other<rule>\", Priority=999), MixinInterface]\n        public sealed class Rival : IRewards\n        {\n            public int Visits => 0;\n            public int Claim() => 7;\n            [Overwrite(\"Bonus\")] private int Rate(int visit) => 10;\n        }\n        ");
        Run(Seq("build", rival, "-c", opt["configuration"], "--disable-build-servers", "-m:1", "--source", work));
        Value competing = Seq([.. allMods, "--mod", rival / output / "Rival.dll"]);
        (Value blocked, page) = Report("Ownership", competing, code: 2);
        Require((Distinct(blocked["Findings"].Select(f => f["Code"])) == Distinct(Seq("AM182", "AM184")) && page.Has("other&lt;rule&gt;") && !page.Has("other<rule>")), "conflict report or escaping");
        Value conflicts = FromPairs(blocked["Findings"].Select(f => Seq(f["Code"], f)));
        foreach (var (code, role) in Seq(Seq("AM182", "MixinInterface"), Seq("AM184", "Overwrite")))
        {
            Value claims = conflicts[code]["Participants"];
            Require((claims.Length == 2 && claims.All(c => c["Role"] == role) && Distinct(claims.Select(c => c["Assembly"])).Length == 2 && Truthy(conflicts[code]["Resolution"])), "wrong owners");
        }
        Require((page.Occurrences("冲突参与方") == 2 && page.Occurrences("处理建议") == 2), "missing ownership guidance");
        Require(Run(Seq([cli, "run", host, .. competing]), code: 2) == "", "host executed on conflict");
        Run(Seq([cli, "weave", host, .. competing, "--out", "blocked"]), code: 2);
        Require(!(work / "blocked").Exists(), "failed export left a directory");
        Log("PASS simultaneous interface and overwrite conflicts, escaped HTML, no execution or partial export");

        Value dest = work / "standalone";
        Run(Seq([cli, "weave", host, .. allMods, .. guard, "--out", dest]));
        Require(ParseJson((dest / "astra-plan.json").ReadText()) == plan, "different export plan");
        Require(Run(Seq(dest / host.Name)) == triple, "exported interface dispatch failed");
        Require(inputs.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "modified input");
        if (opt["verifier"].HasValue)
        {
            Value line = Collect(Reversed(Run(Seq("--list-runtimes")).Lines()).Where(s => s.StartsWith("Microsoft.NETCore.App 11."))).First();
            var (_, version, location) = line.Split(" ", 2);
            Value fx = FilePath(location.Trim("[]")) / version;
            Execute(Seq([opt["verifier"].Resolve(), "-s", "System.Private.CoreLib", "-r", fx / "*.dll", "-r", dest / "*.dll", .. Ordered(dest.Glob("Ledger.*.dll")), "-c", "--statistics"]), check: true, timeout: 100);
        }
        Log("PASS guarded export and independent execution of all three mods");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var folder = new Workspace(prefix: "astra-interfaces-"))
        {
            Check(parser.Parse(argv), FilePath(folder));
        }
        return 0;
    }
}
