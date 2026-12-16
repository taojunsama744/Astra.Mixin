namespace Astra.Build;

internal static class CheckFixes
{
    internal const string Description = "Build a temporary consumer against the packaged compiler tools and verify editor changes.";

    internal static void Check(Value work, Value options, Value runtime = default)
    {
        // MSBuild expands Windows 8.3 paths. Give dotnet format the same path or it can skip every file.
        work = work.Resolve();
        Value feed = Root / (options["bundle"].HasValue ? "packages" : "artifacts/packages");
        Value release = BuildInfo.Release;
        Value sample = Root / "samples/Workshop";
        Value host = (options["bundle"].HasValue ? Root / "demo/workshop" : sample / "App" / release) / "Workshop.App.dll";
        Value cli = (options["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / release) / "Astra.Mixin.Cli.dll";
        using (var package = new Archive(feed / $"Astra.Mixin.{BuildInfo.Version}.nupkg"))
        {
            Value analyzers = Distinct(package.Names().Where(name => (name.StartsWith("analyzers/") && name.EndsWith(".dll"))).Select(name => FilePath(name).Name));
            Require(analyzers == Distinct(Seq("Astra.Mixin.Analyzers.dll", "Astra.Mixin.Generator.dll", "Astra.Mixin.CodeFixes.dll")),
                "Unexpected editor dependencies in contract package");
            Value metadata = ParseXml(package.ReadEntry("Astra.Mixin.nuspec"));
            Require(!metadata.FindAll(".//{*}dependency").Any(item => item.Get("id", "").Lower() == "system.composition.attributedmodel"),
                "Editor dependency leaked into consumer restores");
            Require(!package.Names().Any(name => FilePath(name).Name.Lower() == "system.composition.attributedmodel.dll"),
                "The editor must provide the MEF assembly");
        }

        Value env = Merge(Variables(),
            Map(
                ("NUGET_PACKAGES", AsText(work / "cache")), ("DOTNET_CLI_HOME", AsText(work / "home")),
                ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"), ("DOTNET_NOLOGO", "1"),
                ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "1")));

        Value Run(Value args, Value fails = default)
        {
            if (fails.IsNull) fails = false;
            Value result = Execute(Seq(["dotnet", .. args]), env: env, cwd: work, timeout: 150);
            Value log = (result["stdout"] + result["stderr"]);
            Require(((result["returncode"] != 0) == fails && !log.Has("AD0001") && !log.Has("CS8032")), log);
            return log;
        }

        Value project = work / "Rules.csproj";
        project.WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Astra.Mixin\" Version=\"{BuildInfo.Version}\" />\n    <Reference Include=\"Workshop.App\" HintPath=\"{XmlEscape(AsText(host))}\" Private=\"false\" />\n  </ItemGroup>\n</Project>\n");
        Value valid = (sample / "Rules/Rules.cs").ReadText();
        Value path = work / "Rules.cs";
        Value build = Seq("build", project, "-c", "Release", "--no-restore", "--disable-build-servers", "-m:1");
        Run(Seq("restore", project, "--source", feed, "--disable-build-servers", "-m:1"));
        foreach (var (before, after, code) in Seq(
            Seq("nameof(Counter.Quote)", "\"Unknown\"", "ASA034"), Seq("\"Discount\"", "\"Changed\"", "ASG007"),
            Seq("CallbackRef<int> result", "CallbackRef<long> result", "ASA002"),
            Seq(", ParameterTypes = new[] { typeof(int) }", "", "ASA003")))
        {
            path.WriteText(valid.Replace(before, after));
            Value errors = Run(build, fails: true);
            Require(errors.Has(code), $"Expected {code} in {errors}");
        }
        Log("PASS Workshop package contains three compiler components, stale target and bridge diagnostics");

        if (options["format"].HasValue)
        {
            Value damaged = valid.Replace(", ParameterTypes = new[] { typeof(int) }", "").Replace("CallbackRef<int> result", "CallbackRef<long> result").Replace("CallbackInfo<int> callback", "");

            // An optional target lets the consumer check both fixes independently of the host's local layout.
            damaged = damaged.Replace("public static class Offers\n{",
                """
                public static class Offers
                {
                    [Inject("OptionalFee", At.Return, Require = 0)]
                    public static void Extra([LocalCapture(0, Writable = true)] int fee,
                        [Share("seen")] int seen, CallbackRef<int> result) {}

                """);
            path.WriteText(damaged);

            // Re-analyze the signature after each correction. Share is checked before LocalCapture.
            foreach (var diagnostic in Seq("ASA003", "ASA002", "ASA043", "ASA018"))
            {
                Run(Seq("format", "analyzers", project, "--diagnostics", diagnostic, "--severity", "error", "--no-restore"));
            }
            Value updated = path.ReadText();
            Require((updated.Has("typeof(int)") && updated.Has("CallbackRef<int>") && updated.Has("CallbackInfo<int> callback")),
                ("Incomplete fixes: " + updated));
            Require((updated.Has("ref int fee") && updated.Has("ref int seen")), "Missing writable or shared input fix");
            Log("PASS Workshop dotnet format overload, callback, writable capture and shared input edits");
        }
        else
        {
            path.WriteText(valid);
        }
        Run(build);
        Value fx = (runtime.HasValue ? Seq("--fx-version", runtime) : Seq());
        Value actual = Run(Seq([.. fx, cli, "run", host, "--mod", work / release / "Rules.dll"])).Trim();
        Require(actual == "total=13 label=A fee=3", actual);
        Log("PASS Workshop packaged plugin builds and runs with only the integer overload changed");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", flag: true);
        parser.Add("--format", help: "Run the SDK formatter in a temporary project", flag: true);
        using (var directory = new Workspace(prefix: "astra-editor-"))
        {
            Check(FilePath(directory), parser.Parse(argv));
        }
        return 0;
    }
}
