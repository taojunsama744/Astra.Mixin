namespace Astra.Build;

internal static class CheckOligopoly
{
    internal const string Description = "Run two trades through an external, unmodified Oligopoly game with independent C# mods.";

    internal static Value Exercise(Value game, Value bundle = default, Value verifier = default, Value feed = default)
    {
        if (bundle.IsNull) bundle = false;
        Value sample = Root / "samples/Oligopoly";
        Value release = BuildInfo.Release;
        Value cli = Root / (bundle.HasValue ? "cli" : Val("src/Astra.Mixin.Cli") / release) / "Astra.Mixin.Cli.dll";
        Value packages = Fallback(feed, Root / (bundle.HasValue ? "packages" : "artifacts/packages"));
        Require((game.IsFile() && game.Name == "Oligopoly.dll"), "Specify your original Oligopoly.dll");
        Value environment = Merge(Variables(), Map(("OligopolyDll", AsText(game)), ("DOTNET_NOLOGO", "1")));

        Value Dotnet(Value args)
        {
            Value result = Execute(Seq(["dotnet", .. args]), cwd: sample, env: environment, timeout: 150);
            Require(result["returncode"] == 0,
                $"{args} failed\n{result["stdout"].Slice(-1800, Nil)}\n{result["stderr"].Slice(-1200, Nil)}");
            return result["stdout"];
        }

        Value Receipts(Value log)
        {
            Require(log.Has("ASTRA_TRADE_OK"), "Game did not exit normally");
            return Collect(log.Lines().Where(row => row.StartsWith("ASTRA_TRADE ")).Select(row => ParseJson(row.RemovePrefix("ASTRA_TRADE "))));
        }

        Value Flags(Value mods)
        {
            return Collect(Seq(["Scenario", .. mods]).SelectMany(name => Seq("--mod", sample / name / release / (name + ".dll"))));
        }

        Value original = Hash(game.ReadBytes());
        Value identity = ParseJson(Dotnet(Seq(cli, "--version", "--json")));
        Dotnet(Seq("build", "Oligopoly-Lab.slnx", "-c", "Release", "--source", packages, "--disable-build-servers", "-m:2"));
        Value cases = Map();
        foreach (var (label, mods) in Seq(
            Seq("original", Seq()), Seq("starter", Seq("Starter")), Seq("sale", Seq("Sale")),
            Seq("both", Seq("Starter", "Sale")), Seq("reversed", Seq("Sale", "Starter")), Seq("restored", Seq())))
        {
            Value initial = (mods.Has("Starter") ? 12000 : 10000);
            Value unit = (mods.Has("Sale") ? 750 : 1500);
            Value buy = ((initial - (2 * unit)) - 2000);
            Value expected = Seq(
                Map(
                    ("buying", true), ("before", initial), ("after", buy), ("worth", initial), ("first", 2),
                    ("second", 1), ("firstPrice", unit), ("secondPrice", 2000)),
                Map(
                    ("buying", false), ("before", buy), ("after", (buy + unit)), ("worth", initial), ("first", 1),
                    ("second", 1), ("firstPrice", unit), ("secondPrice", 2000)));
            cases.Set(label, Receipts(Dotnet(Seq([cli, "run", game, .. Flags(mods)]))));
            Require(cases[label] == expected, $"{label} unexpected transactions: {cases[label]}");
            Log($"PASS {label} cash {initial} -> {buy} -> {(buy + unit)}");
        }

        using (var tmp = new Workspace(prefix: "astra trade "))
        {
            Value output = FilePath(tmp).Resolve() / "staged";
            Value verify = (verifier.HasValue ? Seq("--verify-il", verifier.Resolve()) : Seq());
            Value inputs = Seq([game, .. Flags(Seq("Starter", "Sale"))]);
            Value log = Dotnet(Seq([cli, "weave", .. inputs, "--out", output, .. verify]));
            Value config = game.WithSuffix(".runtimeconfig.json");
            if (config.IsFile())
            {
                Require((output / config.Name).ReadBytes() == config.ReadBytes(), "Runtime configuration changed");
                Value framework = ParseJson(config.ReadText())["runtimeOptions"].Get("framework", Map());
                if (Truthy(framework.Get("version", "").StartsWith("8.")))
                {
                    Require(log.Has($"dotnet --fx-version {identity["Runtime"]} Oligopoly.dll"), "Missing runtime guidance");
                }
            }
            Value report = ParseJson(Dotnet(Seq([cli, "audit", .. inputs, "--json", "--baseline", output / "astra-plan.json"])));
            Require((report["ComparedToBaseline"].HasValue && report["Status"] == "Ready"), report);

            // The game was built for .NET 8. Its standalone runtimeconfig still selects 8.
            Value result = Dotnet(Seq("--fx-version", identity["Runtime"], output / game.Name));
            Require(Receipts(result) == cases["both"], "Export produced a different receipt");
        }
        Require(Hash(game.ReadBytes()) == original, "Changed original game");
        Log("PASS original hash, Ready baseline and independent execution");
        return Map(
            ("game", "Oligopoly"), ("originalSha256", original), ("runtime", identity["Runtime"]),
            ("version", identity["Version"]), ("audit", "Ready"), ("originalUnchanged", true), ("standalone", true),
            ("verifiedIL", !verifier.IsNull), ("cases", cases));
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--game", required: true, help: "path to a trusted Oligopoly.dll");
        parser.Add("--bundle", flag: true);
        parser.Add("--verifier");
        parser.Add("--report");
        Value args = parser.Parse(argv);
        if ((args["report"].HasValue && args["report"].Exists()))
        {
            throw new ArgumentException("Choose a new report path.");
        }
        Value results = Exercise(args["game"].Resolve(), args["bundle"], args["verifier"]);
        if (args["report"].HasValue)
        {
            using (var stream = new NewFile(args["report"]))
            {
                stream.Write((Json(results, pretty: true) + "\n"));
            }
        }
        return 0;
    }
}
