namespace Astra.Build;

internal static class CheckMarket
{
    internal const string Description = "Exercise the split Market app with a Release build, or with --bundle after extraction.";

    internal static Value Digest(Value path)
    {
        return Hash(path.ReadBytes()).Upper();
    }

    internal static void Check(Value folder, Value bundle, Value verifier)
    {
        Value inputs = folder / "输入 文件";
        Value app = inputs / "商店 A";
        Value mods = inputs / "插件 B";
        Value libs = inputs / "折扣 规则";
        Value @out = folder / "已导出 C";
        foreach (var path in Seq(app, mods, libs))
        {
            path.MakeDirectory(parents: true);
        }
        Value cli = default, source = default, promo = default, rules = default;
        if (bundle.HasValue)
        {
            cli = Root / "cli/Astra.Mixin.Cli.dll";
            source = Root / "demo/market";
            promo = source / "mods";
            rules = source / "lib";
        }
        else
        {
            cli = Root / "src/Astra.Mixin.Cli" / BuildInfo.Release / "Astra.Mixin.Cli.dll";
            source = Root / "samples/Market/App" / BuildInfo.Release;
            promo = Root / "samples/Market/Promo" / BuildInfo.Release;
            rules = Root / "samples/Market/Rules" / BuildInfo.Release;
        }
        foreach (var name in Seq(
            "Market.App.dll", "Market.App.runtimeconfig.json", "Market.App.deps.json", "Market.Catalog.dll",
            "Market.Pricing.dll"))
        {
            Copy(source / name, app / name);
        }
        Copy(promo / "Market.Promo.dll", mods / "Market.Promo.DLL");
        Copy(rules / "Market.Rules.dll", libs / "Market.Rules.dll");
        (libs / "Unrelated.dll").WriteBytes(Binary("unused"));
        Value originals = FromPairs(inputs.Recursive("*").Where(p => p.IsFile()).Select(p => Seq(p, Digest(p))));

        Value Run(Value args, Value code = default)
        {
            if (code.IsNull) code = 0;
            Value cmd = Seq(["dotnet", .. args]);
            Value result = Execute(cmd, cwd: folder, timeout: 45, merge: true);
            Require(result["returncode"] == code, $"{cmd} returned {result["returncode"]}\n{result["stdout"]}");
            return result["stdout"].Trim();
        }

        Value host = app / "Market.App.dll";
        Value args = Seq(host, "--mods", mods, "--lib", libs);
        Require(Run(Seq(host)) == "units=4 total=20", "wrong clean baseline");
        Require(Run(Seq(cli, "run", host)) == "units=4 total=20", "wrong no-mod baseline");
        Value plan = ParseJson(Run(Seq([cli, "plan", .. args, "--json"])));
        Value changes = Collect(plan["Dependencies"].Select(d => Seq(d["Name"], d["IsHostLibrary"], d["Woven"])));
        Require(changes == Seq(Seq("Market.Catalog", true, false), Seq("Market.Pricing", true, true), Seq("Market.Rules", false, false)),
            AsText(changes));
        Require(Collect(plan["Hooks"].Select(h => h["TargetAssembly"])) == Seq("Market.App", "Market.Pricing"), "wrong targets");
        Require(Run(Seq([cli, "run", .. args])) == "units=4 total=18", "wrong modded total");
        Require(Run(Seq([cli, "run", .. args, "--", "7"])) == "units=7 total=30", "wrong arguments");
        Log("PASS paths with spaces and Unicode, uppercase DLL, two targets, separate helper, arguments");

        Value bad = folder / "rejected";
        Value failure = Run(Seq(cli, "weave", host, "--mods", mods, "--out", bad), code: 2);
        Require((failure.Has("AM150") && failure.Has("Market.Rules") && !bad.Exists()), failure);
        Require(!Truthy(Collect(folder.Glob("rejected.stage-*"))), "staging directory leaked");
        Log("PASS missing dependency diagnosed before export, no partial output");

        Value proof = (verifier.HasValue ? Seq("--verify-il", verifier.Resolve()) : Seq());
        Value report = Run(Seq([cli, "weave", .. args, "--out", @out, .. proof]));
        if (verifier.HasValue)
        {
            Require(
                Seq(
                    "Market.App.dll", "Market.Pricing.dll", "Market.Rules.dll", "Market.Promo.dll", "Market.Catalog.dll",
                    "Astra.Mixin.dll").All(name => report.Has(name)),
                "incomplete export verification");
            Log(report);
        }
        Require(ParseJson((@out / "astra-plan.json").ReadText()) == plan, "plan changed");
        Require(Digest(@out / host.Name) == plan["OutputSha256"], "exported entry hash differs");
        foreach (var d in plan["Dependencies"])
        {
            Value name = (d["Name"] + ".dll");
            Value original = (d["IsHostLibrary"].HasValue ? app : libs) / name;
            Require((Digest(original) == d["OriginalSha256"] && Digest(@out / name) == d["OutputSha256"]), name);
            Require((Digest(original) != Digest(@out / name)) == d["Woven"], name);
        }
        Require(!(@out / "Unrelated.dll").Exists(), "copied unrelated files");
        Require(originals.Items().All(pair0 => Digest(pair0[0]) == pair0[1]), "modified inputs");
        inputs.Rename(folder / "offline");
        Require(Run(Seq(@out / host.Name)) == "units=4 total=18", "standalone app lost a dependency");
        Log("PASS deterministic manifest, input hashes and standalone export with originals moved");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", help: "use the prebuilt CLI and demos in the release ZIP", flag: true);
        parser.Add("--verifier");
        Value options = parser.Parse(argv);
        using (var tmp = new Workspace(prefix: "astra-market-"))
        {
            Check(FilePath(tmp), options["bundle"], options["verifier"]);
        }
        return 0;
    }
}
