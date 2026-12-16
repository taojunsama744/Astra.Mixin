namespace Astra.Build;

internal static partial class CheckPlatforms
{
    internal const string Description = "Publish a framework-dependent CLI for each requested RID and check its native launcher.";

    internal static readonly Value RIDS = Seq("linux-x64", "win-x64", "osx-arm64");

    internal static Value Check(Value rid, Value sources, Value folder, Value requireNative)
    {
        Value output = folder / "published";
        Value cmd = Seq(
            "dotnet", "publish", "src/Astra.Mixin.Cli", "-c", "Release", "-r", rid, "--self-contained", "false",
            "-p:UseAppHost=true", "-p:PackAsTool=false", "--artifacts-path", folder / "artifacts", "-o", output,
            "--disable-build-servers", "-m:1", "--nologo", "--verbosity", "quiet");
        foreach (var source in sources)
        {
            cmd.Extend(Seq("--source", source));
        }
        Execute(cmd, check: true, cwd: Root, timeout: 300);
        Value launcher = output / (rid == "win-x64" ? "Astra.Mixin.Cli.exe" : "Astra.Mixin.Cli");
        CheckHeader(rid, launcher);
        Value deps = ParseJson((output / "Astra.Mixin.Cli.deps.json").ReadText());
        if (!Truthy(deps["runtimeTarget"]["name"].EndsWith(("/" + rid))))
        {
            throw Failure($"Wrong runtime target for {rid}");
        }
        Log($"PASS {rid} publish, launcher and runtime target");
        Value system = Map(("Windows", "win"), ("Darwin", "osx"), ("Linux", "linux")).Get(SystemName);
        Value cpu = Map(("x86_64", "x64"), ("amd64", "x64"), ("arm64", "arm64"), ("aarch64", "arm64")).Get(Architecture.Lower());
        if (rid == $"{system}-{cpu}")
        {
            Value result = Execute(Seq(launcher, "--help"), check: true, timeout: 30);
            if (!result["stdout"].Has("astra-mixin plan"))
            {
                throw Failure("CLI help missing");
            }
            Value lookup = Execute(Seq(launcher, "explain", "AM120", "--json"), check: true, timeout: 30);
            if (Distinct(ParseJson(lookup["stdout"]).Select(item => item["Code"])) != Distinct(Seq("ASA003", "ASA034")))
            {
                throw Failure("Native CLI diagnostics changed");
            }
            Value version = ReadXml(Root / "Directory.Build.props").FindText("PropertyGroup/Version");
            Value Native(Value args)
            {
                Value result = Execute(Seq([launcher, .. args]), check: true, timeout: 60);
                return ParseJson(result["stdout"]);
            }

            Value identity = Native(Seq("--version", "--json"));
            if (Seq(identity["Version"], identity["RuntimeIdentifier"], identity["Architecture"]) != Seq(version, rid, cpu))
            {
                throw Failure($"Launcher identity mismatch: {identity}");
            }
            if (Native(Seq("schema", "plan"))["properties"]["SchemaVersion"]["const"] != identity["PlanSchema"])
            {
                throw Failure("Reported schema version differs from plan format");
            }
            if (Native(Seq("run", output / "Astra.Mixin.Cli.dll", "--", "--version", "--json")) != identity)
            {
                throw Failure("A native launch and an isolated managed entry point disagreed");
            }
            Log($"PASS {rid} native launch, diagnostics, schema and isolated CLI entry point");
            return Map(("rid", rid), ("publish", "passed"), ("native", "passed"));
        }
        else
        {
            if (requireNative.HasValue)
            {
                throw Failure($"Cannot run {rid} on {system}-{cpu}");
            }
            else
            {
                Log($"SKIP {rid} native launch on {system}-{cpu}");
                return Map(("rid", rid), ("publish", "passed"), ("native", "not-run"));
            }
        }
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--source", help: "optional NuGet source, repeatable", fallback: Seq(), repeat: true);
        parser.Add("--rid", choices: RIDS, help: "repeatable, defaults to all three", repeat: true);
        parser.Add("--require-native", help: "fail if the native launch is skipped", flag: true);
        parser.Add("--report", help: "write publish and native results to a new JSON file");
        Value args = parser.Parse(argv);
        if ((args["report"].HasValue && args["report"].Exists()))
        {
            throw new ArgumentException("--report must be a new file");
        }
        Value results = default;
        using (var tmp = new Workspace(prefix: "astra-rids-"))
        {
            results = Collect(Val(Fallback(args["rid"], RIDS)).Select(runtime => Check(runtime, args["source"], FilePath(tmp) / runtime, args["require_native"])));
        }
        if (args["report"].HasValue)
        {
            using (var output = new NewFile(args["report"]))
            {
                output.Write((Json(results, pretty: true) + "\n"));
            }
        }
        return 0;
    }
}
