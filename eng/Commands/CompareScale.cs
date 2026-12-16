namespace Astra.Build;

internal static class CompareScale
{
    internal const string Description = "Compare a pinned 0.19.0 archive with the current source. No timings are pass/fail criteria.";

    internal static readonly Value BASELINE = "0.19.0";
    internal static readonly Value DIGEST = "147ebe89ea22ce36fd8b003f1ed1da7d517c6958b5db4abe04e20aae95716621";
    internal static readonly Value PROJECT = FilePath("tests/Astra.Mixin.Tests");
    internal static readonly Value DLL = PROJECT / "bin/Release/net11.0/Astra.Mixin.Tests.dll";
    internal static readonly Value PROFILES = Map(("small", Seq(16, 1)), ("sparse", Seq(8192, 1)), ("batch", Seq(8192, 256)));
    internal static readonly Value STAGES = Seq("cold", "weave", "bind", "first", "hot");

    internal static Value Compare(Value work, Value args)
    {
        // Only the known release can supply build files and executable code.
        Require(Hash(args["baseline"].ReadBytes()) == DIGEST, "Expected the original 0.19.0 release zip");
        using (var bundle = new Archive(args["baseline"]))
        {
            bundle.ExtractTo(work);
        }
        Value previous = work / $"Astra.Mixin-{BASELINE}";
        Value current = work / "candidate";
        current.MakeDirectory();
        foreach (var @file in Seq("global.json", "Directory.Build.props"))
        {
            Copy(Root / @file, current / @file);
        }
        foreach (var part in Seq(FilePath("src"), PROJECT))
        {
            CopyTree(Root / part, current / part, ignore: Seq("bin", "obj"));
        }
        (current / "docs").MakeDirectory();
        Copy(Root / "docs/PublicAPI.md", current / "docs/PublicAPI.md");
        foreach (var @file in Seq("ScaleWorld.cs", "ScaleBench.cs", "Fixture.cs"))
        {
            Copy(current / PROJECT / @file, previous / PROJECT / @file);
        }

        Value env = Merge(Variables(),
            Map(
                ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"), ("DOTNET_NOLOGO", "1"), ("DOTNET_PROCESSOR_COUNT", "3"),
                ("DOTNET_TieredCompilation", (args["tiered"].HasValue ? "1" : "0")),
                ("DOTNET_CLI_HOME", AsText(work / "home")), ("NUGET_PACKAGES", AsText(work / "packages"))));

        Value Run(Value root, Value cmd)
        {
            Value process = Execute(Seq(["dotnet", .. cmd]), cwd: root, env: env, timeout: 360);
            Require(process["returncode"] == 0, (process["stdout"] + process["stderr"]));
            return process["stdout"].Trim();
        }

        Value sdk = Run(previous, Seq("--version"));
        Value builds = Map((BASELINE, previous), (BuildInfo.Version, current));
        Require(builds.Length == 2, "Use a distinct candidate version");
        foreach (var root in builds.Values())
        {
            Require(sdk == Run(root, Seq("--version")), "SDK mismatch");
            (root / PROJECT / "Program.cs").WriteText(
                """
                using Astra.Mixin.Tests; using var f = new Fixture(); return ScaleBench.Run(f, args.Single());

                """);
            Value extra = (root == current ? Seq("--source", BuildDependencies.CompositionPackage().Parent) : Seq());
            Run(root,
                Seq(["build", PROJECT, "-c", "Release", "--source", previous / "packages", .. extra, "--disable-build-servers", "-m:1", "--nologo"]));
        }
        Value report = Map(
            ("sdk", sdk), ("baseline", BASELINE), ("archiveSha256", DIGEST), ("candidate", BuildInfo.Version),
            ("tiered", args["tiered"]), ("rounds", args["rounds"]), ("scenarios", Seq()));
        Value system = Map();
        Value profiles = (args["steady"].HasValue ? Map(("steady", PROFILES["batch"])) : PROFILES);
        Value stages = (args["steady"].HasValue ? Seq([.. STAGES, "sustained"]) : STAGES);
        foreach (var item67 in profiles.Items())
        {
            Value profile = item67;
            Value name = profile[0];
            var (methods, mods) = profile[1];
            var (order, seen, scenario) = Seq(Seq(), Map(), Map());
            Value results = FromPairs(builds.Select(version => Seq(version, Seq())));

            // Alternate the first participant, never running the two benchmarks concurrently.
            foreach (var i in Range(args["rounds"]))
            {
                foreach (var version in Collect(builds).Slice(Nil, Nil, ((i % 2) == 0 ? 1 : -1)))
                {
                    Value data = ParseJson(Run(builds[version], Seq(DLL, name)));
                    Require(data.Pop("version").Partition("+")[0] == version, "Stale binaries");
                    Value machine = FromPairs(Seq("runtime", "rid", "processors", "samples", "calls").Select(key => Seq(key, data.Pop(key))));
                    if (!system.HasValue)
                    {
                        system = machine;
                    }
                    Require(machine == system, "Mixed runtime or settings");
                    Value result = FromPairs(STAGES.Select(stage => Seq(stage, data.Pop(stage))));
                    if (args["steady"].HasValue)
                    {
                        Value extra = data.Pop("sustained");
                        data.Set("warmupCalls", extra["warmupCalls"]);
                        result.Set("sustained", extra["hot"]);
                    }
                    Value hashes = FromPairs(Seq("plan", "output").Select(key => Seq(key, data.Pop(key))));
                    Require(hashes == seen.GetOrAdd(version, hashes), $"Unstable plan or emitted IL for {version}");
                    Require(Seq(data["profile"], data["generatedMethods"], data["mods"], data["hooks"]) == Seq(name, methods, mods, (4 * mods)),
                        "Wrong workload");
                    if (!scenario.HasValue)
                    {
                        scenario = data;
                    }
                    Require(data == scenario, "Original host, selections, fingerprints, hooks or checksums differ");
                    order.Add(version);
                    results[version].Add(result);
                }
                Log($"PASS {name} pair {(i + 1)}/{args["rounds"]}");
            }
            Value versions = Map();
            foreach (var (version, runs) in results.Items())
            {
                Value summary = FromPairs(stages.Select(stage => Seq(stage, FromPairs(Seq("ns", "bytes").Select(k => Seq(k, Median(Collect(runs.Select(r => r[stage][k])))))))));
                versions.Set(version, Merge(seen[version], Map(("median", summary), ("runs", runs))));
                Log($"{name,-8} {version} weave {(summary["weave"]["ns"] / 1000000.0):F3} ms, {(summary["weave"]["bytes"] / 1000000.0):F3} MB allocated, hot {summary["hot"]["ns"]:F2} ns");
                if (args["steady"].HasValue)
                {
                    Log($"{version} sustained {summary["sustained"]["ns"]:F2} ns per call");
                }
            }
            report["scenarios"].Add(Merge(scenario, Map(("order", order), ("versions", versions))));
        }
        return Merge(report, system, Map());
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("baseline", help: "original Astra.Mixin-0.19.0.zip");
        parser.Add("--rounds", help: "even number of pairs per scenario", fallback: 4, integer: true);
        parser.Add("--steady", help: "batch only, also measure one long-lived runtime", flag: true);
        parser.Add("--tiered", help: "enable tiered JIT for both runs", flag: true);
        parser.Add("--report", help: "write all process results to a new JSON file");
        Value options = parser.Parse(argv);
        if ((options["rounds"] < 2 || Truthy((options["rounds"] % 2))))
        {
            throw new ArgumentException("--rounds must be even and at least 2");
        }
        if ((options["report"].HasValue && options["report"].Exists()))
        {
            throw new ArgumentException("--report must be a new file");
        }
        Value data = default;
        using (var workdir = new Workspace(prefix: "astra-scale-"))
        {
            data = Compare(FilePath(workdir), options);
        }
        if (options["report"].HasValue)
        {
            using (var stream = new NewFile(options["report"]))
            {
                stream.Write((Json(data, pretty: true) + "\n"));
            }
        }
        return 0;
    }
}
