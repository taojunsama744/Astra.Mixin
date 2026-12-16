namespace Astra.Build;

internal static class CheckUpgradeLab
{
    internal const string Description = "Exercise a package-only host integration, with optional binary replay from a pinned release.";

    internal static readonly Value LIBS = Seq("Astra.Mixin", "Astra.Mixin.Weaver", "Astra.Mixin.Runtime");

    internal static Value Digest(Value @file)
    {
        return Hash(@file.ReadBytes());
    }

    internal static Value Check(Value work, Value options)
    {
        Value cli = (options["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / BuildInfo.Release) / "Astra.Mixin.Cli.dll";
        Value packages = Root / (options["bundle"].HasValue ? "packages" : "artifacts/packages");
        Value source = Root / "samples/UpgradeLab";
        Value project = work / "外部项目 Lab";
        CopyTree(source, project, ignore: Seq("bin", "obj", "packages"));
        Copy(Root / "global.json", project);
        Value env = Merge(Variables(),
            Map(
                ("DOTNET_CLI_HOME", AsText(work / "home")), ("NUGET_PACKAGES", AsText(work / "cache")),
                ("DOTNET_NOLOGO", "1"), ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"),
                ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "1"), ("UseSharedCompilation", "false"),
                ("MSBUILDDISABLENODEREUSE", "1")));
        Value feed = project / "packages";
        feed.MakeDirectory();
        Value cache = FilePath(Variables().Get("NUGET_PACKAGES", Home / ".nuget/packages"));
        Value cecil = "mono.cecil.0.11.6.nupkg";
        Copy((options["bundle"].HasValue ? packages : cache / "mono.cecil/0.11.6") / cecil, feed);
        foreach (var lib in LIBS)
        {
            Copy(packages / $"{lib}.{BuildInfo.Version}.nupkg", feed);
        }

        Value Run(Value args, Value code = default)
        {
            if (code.IsNull) code = 0;
            Value result = Execute(Seq(["dotnet", .. args]), cwd: project, env: env, timeout: 240);
            Require(result["returncode"] == code,
                $"{args} exited {result["returncode"]}\n{result["stdout"].Slice(-1800, Nil)}\n{result["stderr"].Slice(-900, Nil)}");
            return result["stdout"].Trim();
        }

        void Build(Value target, Value version)
        {
            Run(Seq("build", target, "-c", "Release", "-m:1", "--disable-build-servers", "-v:q", $"-p:AstraVersion={version}"));
        }

        var (version, firstCli) = Seq(BuildInfo.Version, cli);
        if (options["previous"].HasValue)
        {
            version = CheckPrevious.PinnedVersion(options["previous"]);
            Require(version != BuildInfo.Version, "Specify a different pinned release for binary replay");
            using (var archive = new Archive(options["previous"]))
            {
                archive.ExtractTo(work);
            }
            Value old = work / $"Astra.Mixin-{version}";
            firstCli = old / "cli/Astra.Mixin.Cli.dll";
            foreach (var lib in LIBS)
            {
                Copy(old / "packages" / $"{lib}.{version}.nupkg", feed);
            }
        }
        Require((Run(Seq(firstCli, "--version")) == version && Run(Seq(cli, "--version")) == BuildInfo.Version), "CLI version mismatch");
        Build("UpgradeLab.slnx", version);
        Value plugin = project / "Plugin" / BuildInfo.Release / "Delivery.Rebate.dll";
        Value runner = project / "Runner" / BuildInfo.Release / "Delivery.Runner.dll";
        Value hosts = FromPairs(Seq("Stable", "Changed", "Renamed").Select(folder => Seq(folder, project / folder / BuildInfo.Release / "Delivery.Core.dll")));
        Value saved = work / "approved.json";
        Run(Seq(firstCli, "plan", hosts["Stable"], "--mod", plugin, "--out", saved));
        Value inputs = FromPairs(Seq([.. hosts.Values(), plugin, runner, saved]).Select(p => Seq(p, Digest(p))));
        Value schema = (options["previous"].HasValue ? CheckPrevious.PlanSchema(version) : CheckFreeze.PlanSchema);
        Require(ParseJson(saved.ReadText())["SchemaVersion"] == schema, "Unexpected plan format");

        void VerifyResolution(Value target)
        {
            foreach (var lib in LIBS)
            {
                using (var package = new Archive(feed / $"{lib}.{target}.nupkg"))
                {
                    Require((runner.Parent / (lib + ".dll")).ReadBytes() == package.ReadEntry($"lib/net11.0/{lib}.dll"),
                        $"Runner resolved unexpected {lib} for {target}");
                }
            }
        }

        VerifyResolution(version);
        Value original = Run(Seq(runner, saved));
        Require((original.Lines().Length == 5 && original.Has("PASS Rollback")), original);
        if (options["previous"].HasValue)
        {
            // Obtain a fresh dependency layout and deps.json for the new packages.
            // Restore the original launcher bytes. Neither the plugin nor hosts are rebuilt.
            Value oldRunner = runner.ReadBytes();
            Build("Runner/Runner.csproj", BuildInfo.Version);
            VerifyResolution(BuildInfo.Version);
            runner.WriteBytes(oldRunner);
            Require(Run(Seq(runner, saved)) == original, "Precompiled launcher results changed under new runtime");
            Log($"PASS {version} -> {BuildInfo.Version} precompiled launcher, plugin, library hosts and original plan");
        }
        Log(original);

        foreach (var (name, code, status) in Seq(Seq("Stable", 0, "Ready"), Seq("Changed", 3, "Review"), Seq("Renamed", 2, "Blocked")))
        {
            Value args = Seq(hosts[name], "--mod", plugin, "--baseline", saved);
            Value report = ParseJson(Run(Seq([cli, "audit", .. args, "--json"]), code: code));
            Require((report["Status"] == status && report["ComparedToBaseline"] == (name != "Renamed")), report);
            Value output = work / $"export-{name}";
            Value proof = (options["verifier"].HasValue ? Seq("--verify-il", options["verifier"].Resolve()) : Seq());
            Value result = Run(Seq([cli, "weave", .. args, "--out", output, .. proof]), code: code);
            if (code.HasValue)
            {
                Require((!output.Exists() && !Truthy(Collect(work.Glob((output.Name + ".stage-*"))))), "partial output");
            }
            else
            {
                Require((output / "Delivery.Core.dll").IsFile(), "library export missing");
                if (proof.HasValue)
                {
                    Require(Seq("Delivery.Core.dll", "Delivery.Rebate.dll", "Astra.Mixin.dll").All(@file => result.Has(@file)),
                        "incomplete IL verification");
                }
            }
        }
        Require(inputs.Items().All(pair0 => Digest(pair0[0]) == pair0[1]), "Changed an original input, plan or launcher");
        Log("PASS CLI statuses agree, no blocked exports, identical original binaries and plan");
        return Map(
            ("compiledWith", version), ("executedWith", BuildInfo.Version), ("schema", schema),
            ("originalInputs", FromPairs(inputs.Items().Select(pair0 => Seq(AsText(pair0[0].RelativeTo(work).Posix()), pair0[1])))),
            ("application", original.Lines()),
            ("auditExitCodes", Map(("Ready", 0), ("Review", 3), ("Blocked", 2))),
            ("verifiedExport", options["verifier"].HasValue));
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", flag: true);
        parser.Add("--previous", help: "optional pinned earlier ZIP for binary replay");
        parser.Add("--verifier");
        parser.Add("--report", help: "write a new JSON result");
        Value opts = parser.Parse(argv);
        Value result = default;
        using (var directory = new Workspace(prefix: "astra-embed-"))
        {
            result = Check(FilePath(directory).Resolve(), opts);
        }
        if (opts["report"].HasValue)
        {
            using (var stream = new NewFile(opts["report"]))
            {
                stream.Write(Json(result, pretty: true, unicode: true));
                stream.Write("\n");
            }
        }
        return 0;
    }
}
