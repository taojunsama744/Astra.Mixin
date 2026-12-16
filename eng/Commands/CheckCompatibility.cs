namespace Astra.Build;

internal static class CheckCompatibility
{
    internal const string Description = "Verify one installed SDK/runtime pair in isolation without editing the project's global.json.";

    internal static readonly Value TESTS = FilePath("tests/Astra.Mixin.Tests");

    internal static Value Check(Value work, Value options)
    {
        Value env = Merge(Variables(),
            Map(
                ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"), ("DOTNET_NOLOGO", "1"), ("DOTNET_CLI_HOME", AsText(work / "home")),
                ("NUGET_PACKAGES", AsText(work / "packages")), ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "1")));

        Value Run(Value args)
        {
            Value process = Execute(Seq(["dotnet", .. args]), cwd: work, timeout: 420, env: env);
            Value log = (process["stdout"] + process["stderr"]);
            Require(process["returncode"] == 0, log.Slice(-4000, Nil));
            return process["stdout"].Trim();
        }

        // SDK selection and runtime selection are independent when several patches coexist.
        (work / "global.json").WriteText(Json(Map(("sdk", Map(("version", options["sdk"]), ("rollForward", "disable"), ("allowPrerelease", false))))));
        Require(Run(Seq("--version")) == options["sdk"], "SDK selection failed");
        Require(Run(Seq("--list-runtimes")).Lines().Any(line => line.StartsWith($"Microsoft.NETCore.App {options["runtime"]} ")),
            "Requested runtime is missing");
        Value fx = Seq("--fx-version", options["runtime"]);
        Log($"Checking SDK {options["sdk"]} and Microsoft.NETCore.App {options["runtime"]}");
        Value cli = (options["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / BuildInfo.Release) / "Astra.Mixin.Cli.dll";
        Require(Distinct(ParseJson(Run(Seq([.. fx, cli, "explain", "AM120", "--json"]))).Select(row => row["Code"])) == Distinct(Seq("ASA003", "ASA034")),
            "Offline diagnostic lookup changed");
        Value consumer = work / "consumer";
        consumer.MakeDirectory();
        CheckFixes.Check(consumer, options, runtime: options["runtime"]);

        // Build the test executable and its product dependencies with this SDK, using only
        // local sources. Its normal suite also compiles plugins, runs code fixes and checks the API.
        foreach (var part in Seq(FilePath("src"), TESTS))
        {
            CopyTree(Root / part, work / part, ignore: Seq("bin", "obj"));
        }
        (work / "docs").MakeDirectory();
        foreach (var part in Seq("Directory.Build.props", "docs/PublicAPI.md"))
        {
            Copy(Root / part, work / part);
        }
        Value cache = FilePath(Variables().Get("NUGET_PACKAGES", Home / ".nuget/packages"));
        Value feed = (options["bundle"].HasValue ? Root / "packages" : cache / "mono.cecil/0.11.6");
        Value extra = (options["bundle"].HasValue ? Seq() : Seq("--source", BuildDependencies.CompositionPackage().Parent));
        Run(Seq(["build", TESTS, "-c", "Release", "--source", feed, .. extra, "--disable-build-servers", "-m:1", "--nologo"]));
        Value runner = TESTS / BuildInfo.Release / "Astra.Mixin.Tests.dll";
        Value output = Run(Seq([.. fx, runner]));
        Value summary = Search("^(\\d+) passed, 0 failed\\.$", output, RegexOptions.Multiline);
        Require((!summary.IsNull && Number(summary[1]) > 0), output.Slice(-1500, Nil));
        Log($"PASS {summary[0]}");
        Value scale = Run(Seq([.. fx, runner, "--scale"]));
        Require((scale.Has("256 plugins, 1024 hooks") && scale.Has("byte-identical reversed plan")), scale);
        Log(scale);
        return Map(
            ("version", BuildInfo.Version), ("sdk", options["sdk"]), ("runtime", options["runtime"]),
            ("system", SystemName), ("machine", Architecture), ("tests", Number(summary[1])), ("scale", "passed"),
            ("packagedPlugin", "passed"), ("offlineHelp", "passed"),
            ("sdkFormatter", (options["format"].HasValue ? "passed" : "not-run")));
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--sdk", required: true, help: "exact installed SDK, e.g. 11.0.101");
        parser.Add("--runtime", required: true, help: "exact installed runtime, e.g. 11.0.1");
        parser.Add("--bundle", help: "run from a release zip after extraction", flag: true);
        parser.Add("--format", help: "also exercise dotnet format in the temporary project", flag: true);
        parser.Add("--report", help: "write the result to a new JSON file");
        Value args = parser.Parse(argv);
        if ((args["report"].HasValue && args["report"].Exists()))
        {
            throw new ArgumentException("--report must be a new file");
        }
        Value result = default;
        using (var directory = new Workspace(prefix: "astra-sdk-"))
        {
            result = Check(FilePath(directory), args);
        }
        if (args["report"].HasValue)
        {
            using (var stream = new NewFile(args["report"]))
            {
                stream.Write((Json(result, pretty: true) + "\n"));
            }
        }
        return 0;
    }
}
