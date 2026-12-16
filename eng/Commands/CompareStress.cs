namespace Astra.Build;

internal static class CompareStress
{
    internal const string Description = "Compare the previous release, this release and this release with nested wrappers.";

    internal static readonly Value BASELINES = Map(
        ("d623245edb86c73df24a731f1e266341d9c7c76a3282510d4b715590955aa496", "0.3.1"),
        ("c7b7718b5231d4de318c476cf1b85aaf21509d0508ac4e4d5840404b7878cf88", "0.3.0"),
        ("128eb605f5170db4e69869f87a4c6b2a1985767fe7bce38f910ec125b1ce5361", "0.2.0"),
        ("80d8497f495f92f9e724f72220c510c0b1c40d6a3e973b4f6f841e54a2d81c4c", "0.2.1"));
    internal static readonly Value PROJECT = FilePath("tests/Astra.Mixin.Tests");
    internal static readonly Value TEST_DLL = PROJECT / "bin/Release/net11.0/Astra.Mixin.Tests.dll";
    internal static readonly Value STAGES = Seq("weave", "bind", "first", "mixed", "direct");

    internal static Value Run(Value root, Value args)
    {
        Value env = Merge(Variables(),
            Map(("DOTNET_NOLOGO", "1"), ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"), ("DOTNET_PROCESSOR_COUNT", "2")));
        Value result = Execute(Seq(["dotnet", .. args]), cwd: root, env: env, timeout: 300);
        if (result["returncode"].HasValue)
        {
            throw Failure((result["stdout"] + result["stderr"]));
        }
        return result["stdout"].Trim();
    }

    internal static Value Compare(Value archive, Value folder)
    {
        Value digest = Hash(archive.ReadBytes());
        if (!BASELINES.Has(digest))
        {
            throw Failure("Expected an original Astra.Mixin 0.2.0, 0.2.1, 0.3.0 or 0.3.1 release archive");
        }
        Value baseline = BASELINES[digest];
        using (var bundle = new Archive(archive))
        {
            bundle.ExtractTo(folder);
        }
        Value old = folder / $"Astra.Mixin-{baseline}";
        Value version = ReadXml(Root / "Directory.Build.props").FindText("PropertyGroup/Version");
        Value @new = folder / $"Astra.Mixin-{version}";
        @new.MakeDirectory();
        foreach (var name in Seq("Directory.Build.props", "global.json"))
        {
            Copy(Root / name, @new / name);
        }
        foreach (var part in Seq("src", PROJECT))
        {
            CopyTree(Root / part, @new / part, ignore: Seq("bin", "obj"));
        }
        (@new / "docs").MakeDirectory();
        Copy(Root / "docs/PublicAPI.md", @new / "docs/PublicAPI.md");

        // Replace only the test driver on the old side. Both product trees stay independent.
        foreach (var name in Seq("StressBench.cs", "StressWorld.cs", "Fixture.cs"))
        {
            Copy(@new / PROJECT / name, old / PROJECT / name);
        }
        (old / PROJECT / "Program.cs").WriteText("using Astra.Mixin.Tests; using var f = new Fixture(); return StressBench.Run(f);\n");
        Value sdk = Run(old, Seq("--version"));
        if (sdk != Run(@new, Seq("--version")))
        {
            throw Failure("Both builds must use the same SDK");
        }
        foreach (var path in Seq(old, @new))
        {
            Value extra = (path == @new ? Seq("--source", BuildDependencies.CompositionPackage().Parent) : Seq());
            Run(path,
                Seq(["build", PROJECT, "-c", "Release", "--source", old / "packages", .. extra, "--disable-build-servers", "-m:1"]));
        }

        // Rotate the three configurations so each runs first, middle and last once.
        Value modes = Seq(
            Seq(baseline, old, baseline, false), Seq(version, @new, version, false),
            Seq((version + "+wrap"), @new, version, true));
        Value records = FromPairs(modes.Select(mode => Seq(mode[0], Seq())));
        Value fingerprints = Map();
        Value settings = Nil;
        Value order = Seq();
        foreach (var i in Range(3))
        {
            foreach (var (label, path, product, wrap) in (modes.Slice(i, Nil) + modes.Slice(Nil, i)))
            {
                Value result = ParseJson(Run(path, Seq([TEST_DLL, "--stress-bench", .. (wrap.HasValue ? Seq("--wrap") : Seq())])));
                if ((result.Pop("version").Split("+")[0] != product || result.Pop("wrap") != wrap))
                {
                    throw Failure("Unexpected product version or workload");
                }
                Value rows = result.Pop("scenarios");
                Value hashes = Collect(rows.Select(row => FromPairs(Seq("mods", "sha256", "reportSha256").Select(k => Seq(k, row[k])))));
                if (settings.IsNull)
                {
                    settings = result;
                }
                if ((settings != result || hashes != fingerprints.GetOrAdd(label, hashes)))
                {
                    throw Failure("Runtime settings, woven bytes or hook reports changed within a configuration");
                }
                records[label].Add(Collect(rows.Select(row => FromPairs(STAGES.Select(stage => Seq(stage, row[stage]))))));
                order.Add(label);
            }
        }

        // The new contract assembly version changes the emitted AssemblyRef. Compare the actual
        // hook reports across versions and retain deterministic binary fingerprints per build.
        if (fingerprints.Values().Any(rows => Collect(rows.Select(r => r["mods"])) != Seq(0, 1, 10, 50, 100)))
        {
            throw Failure("Unexpected scenario sizes");
        }
        if (Collect(fingerprints[baseline].Select(r => r["reportSha256"])) != Collect(fingerprints[version].Select(r => r["reportSha256"])))
        {
            throw Failure("The common workload changed its hook report across versions");
        }

        Value scenarios = Seq();
        foreach (var (i, fingerprint) in Enumerate(fingerprints[baseline]))
        {
            Value byVersion = Map();
            foreach (var (release, runs) in records.Items())
            {
                Value samples = Collect(runs.Select(runRows => runRows[i]));
                Value summary = FromPairs(STAGES.Select(stage => Seq(stage,
                            FromPairs(Seq("ns", "bytes").Select(k => Seq(k, Median(Collect(samples.Select(row => row[stage][k])))))))));
                byVersion.Set(release, Merge(fingerprints[release][i], Map(("median", summary), ("runs", samples))));
            }
            scenarios.Add(Map(("mods", fingerprint["mods"]), ("versions", byVersion)));
        }
        return Merge(settings, Map(("sdk", sdk), ("baselineSha256", digest), ("order", order), ("scenarios", scenarios)));
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("archive", help: "Original 0.3.1, 0.3.0, 0.2.1 or 0.2.0 release ZIP");
        Value args = parser.Parse(argv);
        using (var temp = new Workspace(prefix: "astra-stress-"))
        {
            Log(Json(Compare(args["archive"].Resolve(), FilePath(temp)), pretty: true));
        }
        return 0;
    }
}
