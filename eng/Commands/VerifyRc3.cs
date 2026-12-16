namespace Astra.Build;

internal static class VerifyRc3
{
    internal const string Description = "Exercise the exact RC3 distribution on one native host, using only local package feeds.";

    internal static readonly Value IL_PACKAGE = "dotnet-ilverify.11.0.1.nupkg";
    internal static readonly Value IL_SHA256 = "7808d593420e4b2d3175567b3178a1137a68dac03d81259670c37b064321e531";

    internal static void Validate(Value @record, Value rid)
    {
        Require(
            (@record["rid"] == rid && @record["version"] == CheckFreeze.BASELINE["reference"] &&
                @record["schema"] == CheckPortable.Rc3.Plan &&
                @record["checks"] == CheckPortable.Rc3.Checks &&
                @record["archiveSha256"] == CheckFreeze.BASELINE["archiveSha256"] &&
                @record["bindingsSha256"] == CheckFreeze.BASELINE["bindingsSha256"]),
            $"Unexpected RC3 result on {rid}");
    }

    internal static Value Exercise(Value work, Value args)
    {
        Value rid = args["rid"];
        Require(CheckPortable.NativeRid() == rid, $"Expected {rid}, found {CheckPortable.NativeRid()}. Use the matching native SDK.");
        Value kit = work / (CheckPortable.Rc3.Prefix + ".zip");
        Copy(args["archive"], kit);
        Copy(args["archive"].WithSuffix(".zip.sha256"), kit.WithSuffix(".zip.sha256"));
        Value checksum = CheckPortable.CheckArchive(kit, CheckPortable.Rc3);
        Require(checksum == CheckFreeze.BASELINE["archiveSha256"], "Not the frozen RC3 ZIP, even if its sidecar matches");
        Value root = CheckPortable.Extract(kit, work, CheckPortable.Rc3);
        Value report = work / "verified";
        report.MakeDirectory();
        Value env = Merge(Variables(),
            Map(
                ("DOTNET_CLI_HOME", AsText(work / "home")), ("NUGET_PACKAGES", AsText(work / "cache")),
                ("DOTNET_NOLOGO", "1"), ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"),
                ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "1"), ("DOTNET_GENERATE_ASPNET_CERTIFICATE", "false"),
                ("NuGetAudit", "false"), ("UseSharedCompilation", "false"), ("MSBUILDDISABLENODEREUSE", "1"),
                ("DOTNET_CLI_USE_MSBUILD_SERVER", "0")));

        Value Run(Value label, Value command)
        {
            Log($"Checking {label}");
            Value proc = Execute(command, cwd: root, env: env, timeout: 1800, merge: true);
            Require(proc["returncode"] == 0, $"{label} failed ({proc["returncode"]})\n{proc["stdout"].Slice(-2500, Nil)}");
            (report / (label + ".log")).WriteText(proc["stdout"]);
            return proc["stdout"].Trim();
        }

        Value cli = root / "cli/Astra.Mixin.Cli.dll";
        Value sdk = Run("sdk", Seq("dotnet", "--version"));
        Value identity = ParseJson(Run("identity", Seq("dotnet", cli, "--version", "--json")));
        Require((identity["RuntimeIdentifier"] == rid && identity["Architecture"] == rid.Split("-")[1]),
            $"Unexpected .NET process: {identity}");
        Value stamp = CheckFreeze.Verify(root, cli, env);
        Value raw = report / (rid + ".json");
        Value @record = CheckPortable.Inspect(kit, work / "portable", rid, checksum, CheckPortable.Rc3);
        raw.WriteText(Json(@record, pretty: true) + "\n");
        Validate(@record, rid);
        Require(@record["runtime"] == identity["Runtime"], "Mixed .NET runtimes");
        Value launcher = work / "launcher.json";
        Run("launcher",
            Seq(
                "dotnet", ToolAssembly, "--root", root, "check-platforms", "--source", "./packages", "--rid", rid,
                "--require-native", "--report", launcher));
        Require(CheckPortable.ReadReport(launcher) == Seq(Map(("rid", rid), ("publish", "passed"), ("native", "passed"))),
            "Native launch missing");
        Value verifier = args["verifier"];
        if (verifier.IsNull)
        {
            Value tools = Root / "tools";
            Require(CheckPortable.Digest((tools / IL_PACKAGE).ReadBytes()) == IL_SHA256, "Wrong ILVerify package");
            Value config = work / "NuGet.Config";
            config.WriteText((("<configuration><packageSources><clear/><add key=\"local\" value=\"" + XmlEscape(AsText(tools))) + "\"/></packageSources></configuration>"));
            Run("install",
                Seq(
                    "dotnet", "tool", "install", "dotnet-ilverify", "--version", "11.0.1", "--configfile", config,
                    "--tool-path", work / "tools"));
            verifier = work / "tools" / (OsName == "nt" ? "ilverify.exe" : "ilverify");
        }
        Value toolVersion = Run("ilversion", Seq(verifier.Resolve(), "--version"));
        Require(toolVersion.Split("+")[0] == "11.0.1", "Use ILVerify 11.0.1 for RC3");
        Value tests = root / "tests/Astra.Mixin.Tests";
        Value runner = tests / "bin/Release/net11.0/Astra.Mixin.Tests.dll";
        Run("build",
            Seq(
                "dotnet", "build", tests, "-c", "Release", "--source", "./packages", "--disable-build-servers", "-m:2",
                "-v:q"));
        Value summary = Run("tests", Seq("dotnet", runner)).Lines()[-1];
        Require(summary == "1594 passed, 0 failed.", summary);
        Run("il", Seq("dotnet", runner, "--verify-il", verifier.Resolve()));
        Run("scale", Seq("dotnet", runner, "--scale"));
        Run("author", Seq("dotnet", ToolAssembly, "--root", root, "check-game-mods", "--bundle"));
        Value checks = Map(
            ("identity", identity), ("sdk", sdk), ("contractSha256", stamp), ("portable", @record),
            ("nativeLaunch", true), ("regression", summary), ("ilVerify", toolVersion), ("scale", true),
            ("author", true));
        (report / "verification.json").WriteText((Json(checks, pretty: true) + "\n"));
        if (args["peers"].HasValue)
        {
            Value others = Collect(Ordered(args["peers"].Glob("*.json")).Select(p => CheckPortable.ReadReport(p)));
            Value merged = CheckPortable.Combine(Seq([@record, .. others]), checksum, CheckPortable.Rc3);
            (report / "platforms.json").WriteText((Json(merged, pretty: true) + "\n"));
        }
        return report;
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--rid", choices: CheckPlatforms.RIDS, required: true);
        parser.Add("--archive", fallback: Root / "artifacts" / (CheckPortable.Rc3.Prefix + ".zip"));
        parser.Add("--peers", help: "directory containing only the other two native JSON reports");
        parser.Add("--verifier", help: "trusted ILVerify 11.0.1 executable, otherwise use the kit");
        parser.Add("--out", required: true, help: "new directory for reports and logs");
        Value options = parser.Parse(argv);
        if (options["out"].Exists())
        {
            throw new ArgumentException("Choose a new output directory. Existing results are preserved.");
        }
        options["out"].Parent.MakeDirectory(parents: true, existOk: true);
        try
        {
            using (var stage = new Workspace(dir: options["out"].Parent.Resolve(), prefix: ".rc3-"))
            {
                Value results = Exercise(FilePath(stage), options);
                if (options["out"].Exists())
                {
                    throw new ArgumentException("Results already exist. Choose a new output directory.");
                }
                results.Rename(options["out"]);
            }
        }
        catch (Exception error)
        {
            throw new InvalidOperationException($"RC3 verification stopped. {error}\n", error);
        }
        Log($"PASS {options["rid"]} RC3 verification: {options["out"]}");
        return 0;
    }
}
