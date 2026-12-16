namespace Astra.Build;

internal static class CheckPortable
{
    internal const string Description = "Run one trusted release zip natively, or combine reports for that exact zip from all supported hosts.";

    internal static readonly Value CHECKS = Seq(
        "manifest", "identity", "plan", "audit", "callbacks", "export", "localTool", "onboarding", "conflictRecovery",
        "publicApi", "expressions", "members");
    internal sealed record Release(Value Version, Value Plan, Value Checks, bool IsRc3)
    {
        internal Value Prefix => $"Astra.Mixin-{Version}";
    }

    internal static readonly Release Current = new(BuildInfo.Version, CheckFreeze.PlanSchema, CHECKS, false);
    internal static readonly Release Rc3 = new(CheckFreeze.BASELINE["reference"], CheckFreeze.BASELINE["surface"]["plan"],
        Seq(
                "manifest", "identity", "plan", "audit", "callbacks", "export", "localTool", "onboarding",
                "conflictRecovery", "publicApi"), true);

    internal static Value Digest(Value data)
    {
        return Hash(data);
    }

    internal static Value CheckArchive(Value path, Release release)
    {
        Value actual = Digest(path.ReadBytes());
        Value sidecar = path.WithSuffix(".zip.sha256").ReadText().Split();
        Require((sidecar == Seq(actual, path.Name) && path.Name == (release.Prefix + ".zip")), "Archive version or SHA-256 mismatch");
        return actual;
    }

    internal static Value Extract(Value path, Value work, Release release)
    {
        using (var archive = new Archive(path))
        {
            Value manifest = (release.Prefix + "/SHA256SUMS");
            Value expected = Distinct(Seq(manifest));
            foreach (var row in archive.ReadEntry(manifest).Decode("utf-8").Lines())
            {
                var (checksum, name) = row.Split("  ", 1);
                Value member = ((release.Prefix + "/") + name);
                Require(
                    (!expected.Has(member) && PosixPath(name).Posix() == name && !name.StartsWith("/") &&
                        !name.Split("/").Has("..") &&
                        !name.Has("\\") &&
                        !name.Has(":")),
                    $"Invalid manifest path {name}");
                Require(Digest(archive.ReadEntry(member)) == checksum, $"Checksum mismatch for {name}");
                expected.Add(member);
            }
            Require((Distinct(archive.Names()) == expected && archive.Names().Length == expected.Length),
                "Missing, unlisted or repeated file in zip");
            archive.ExtractTo(work);
        }
        return work / release.Prefix;
    }

    internal static Value NativeRid()
    {
        Value system = Map(("Windows", "win"), ("Darwin", "osx"), ("Linux", "linux")).Get(SystemName);
        Value cpu = Map(("x86_64", "x64"), ("amd64", "x64"), ("aarch64", "arm64"), ("arm64", "arm64")).Get(Architecture.Lower());
        return $"{system}-{cpu}";
    }

    internal static Value Inspect(Value path, Value work, Value rid, Value checksum, Release release)
    {
        Require(NativeRid() == rid, $"Requested {rid} but this computer is {NativeRid()}");
        Value root = Extract(path, work, release);
        Value cli = root / "cli/Astra.Mixin.Cli.dll";
        Value env = Merge(Variables(),
            Map(
                ("DOTNET_CLI_HOME", AsText(work / "home")), ("NUGET_PACKAGES", AsText(work / "cache")),
                ("DOTNET_NOLOGO", "1"), ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"),
                ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "1"), ("DOTNET_CLI_USE_MSBUILD_SERVER", "0")));

        Value Run(Value args, Value timeout = default)
        {
            if (timeout.IsNull) timeout = 120;
            Value result = Execute(args, cwd: work, env: env, timeout: timeout);
            Require(result["returncode"] == 0, $"{args}: {result["stdout"].Slice(-1200, Nil)} {result["stderr"].Slice(-1200, Nil)}");
            return result["stdout"].Trim();
        }

        Value Tool(Value args)
        {
            return Run(Seq(["dotnet", cli, .. args]));
        }

        Value identity = ParseJson(Tool(Seq("--version", "--json")));
        Require(
            (identity["RuntimeIdentifier"] == rid && identity["Architecture"] == rid.Split("-")[1] &&
                identity["Version"] == release.Version &&
                identity["PlanSchema"] == release.Plan),
            $"Wrong process: {identity}");
        Log($"PASS {rid} verified release archive and actual runtime {identity["Runtime"]}");
        var (shop, mods) = Seq(root / "demo/Shop.dll", root / "demo/mods");
        Value inputs = Seq(shop, "--mods", mods);
        Value raw = Tool(Seq(["plan", .. inputs, "--json"]));
        Value plan = ParseJson(raw);
        Require((plan["SchemaVersion"] == release.Plan && plan["Hooks"].Length == 3 && plan["Mods"].Length == 2), "Unexpected plan");
        Value saved = work / "原始 plan.json";
        Require((!Truthy(Tool(Seq(["plan", .. inputs, "--out", saved]))) && saved.ReadText().Trim() == raw),
            "Saved plan differs from stdout or produced extra output");
        Value audited = ParseJson(Tool(Seq(["audit", .. inputs, "--baseline", saved, "--json"])));
        Require((audited["Status"] == "Ready" && audited["ComparedToBaseline"].HasValue), "Missing baseline comparison");
        foreach (var (arg, expected) in Seq(Seq("4", "18.00 calls=1"), Seq("0", "0.00 calls=0"), Seq("13", "42.00 calls=1")))
        {
            Require(Tool(Seq(["run", .. inputs, "--baseline", saved, "--", arg])) == $"quantity={arg} total={expected}",
                $"Unexpected callback result for {arg}");
        }
        Value output = work / "导出 host";
        Tool(Seq(["weave", .. inputs, "--baseline", saved, "--out", output]));
        Require(ParseJson((output / "astra-plan.json").ReadText()) == plan, "Export changed the plan");
        Require(Run(Seq("dotnet", output / "Shop.dll")) == "quantity=4 total=18.00 calls=1", "Standalone export failed");

        Value config = work / "NuGet.Config";
        config.WriteText((("<configuration><packageSources><clear/><add key=\"local\" value=\"" + XmlEscape(AsText(root / "packages"))) + "\"/></packageSources></configuration>"));
        Run(Seq(
                "dotnet", "tool", "install", "Astra.Mixin.Cli", "--version", release.Version, "--tool-path", "tools",
                "--configfile", config));
        Value installed = work / "tools" / (OsName == "nt" ? "astra-mixin.exe" : "astra-mixin");
        Require(ParseJson(Run(Seq(installed, "--version", "--json"))) == identity, "Package and DLL identity differ");
        Require(ParseJson(Run(Seq([installed, "plan", .. inputs, "--json"]))) == plan, "Installed tool produced a different plan");
        // RC3 predates Astra.Build. Only its pinned archive may use the historical checks.
        Value runner;
        if (release.IsRc3)
        {
            Require(checksum == CheckFreeze.BASELINE["archiveSha256"], "Expected the frozen RC3 archive");
            runner = Seq("dotnet", ToolAssembly, "--root", root);
        }
        else
        {
            Run(Seq("dotnet", "build", root / "eng/Astra.Build.csproj", "-c", "Release",
                "--source", root / "packages", "--disable-build-servers", "-v:q"), timeout: 180);
            runner = Seq("dotnet", root / "eng" / BuildInfo.Release / "Astra.Build.dll");
        }
        foreach (string command in new[] { "check-onboarding", "check-conflicts", "check-public-api" })
            Log(Run(Seq([.. runner, command, "--bundle"]), timeout: 420));
        if (!release.IsRc3)
            Log(Run(Seq([.. runner, "check-expressions", "--bundle"]), timeout: 420));
        if (rid == "win-x64")
        {
            // Exercise the same entry point as a double-click, with a disposable temp directory.
            Value smoke = Execute(
                Seq(Variables()["COMSPEC"], "/d", "/c", "Check-Windows.cmd", "--no-pause"), cwd: root,
                env: Merge(env, Map(("TEMP", AsText(work)), ("TMP", AsText(work)))), timeout: 300);
            Require((smoke["returncode"] == 0 && smoke["stdout"].Has(Binary("PASSED - .NET 11 SDK"))),
                $"Windows starter failed: {smoke["stdout"].Slice(-1000, Nil)} {smoke["stderr"].Slice(-1000, Nil)}");
        }

        // Compare user-visible binding decisions, independent of output-file layout and console newlines.
        Value bindings = FromPairs(Seq("Host", "OriginalSha256", "Mods", "Hooks", "Targets", "Selections").Select(key => Seq(key, plan[key])));
        if (!release.IsRc3)
        {
            Value stand = root / "demo/farmstand";
            Value merged = ParseJson(Tool(Seq("plan", stand / "FarmStand.dll", "--mods", stand / "mods", "--json")));
            bindings.Set("FarmStand", FromPairs(Seq("Members", "Interfaces", "Constructors").Select(key => Seq(key, merged[key]))));
            bindings.Set("Expressions",
                ParseJson(Tool(Seq("targets", stand / "FarmStand.dll", "--expressions", "Stand::Quote", "--json"))));
        }
        return Map(
            ("version", release.Version), ("archiveSha256", checksum), ("rid", rid), ("runtime", identity["Runtime"]),
            ("schema", release.Plan), ("checks", release.Checks),
            ("bindingsSha256", Digest(Json(bindings, sorted: true).Encode())));
    }

    internal static Value Combine(Value records, Value checksum, Release? release = null)
    {
        release ??= Current;
        Value byRid = Map();
        foreach (var result in records)
        {
            Require(
                (result.IsMap &&
                    Seq("rid", "runtime", "version", "archiveSha256", "bindingsSha256").All(k => result.Get(k).IsText) &&
                    result.Get("schema").IsInteger &&
                    result.Get("checks").IsList),
                "Malformed native report");
            Value rid = result["rid"];
            Require((CheckPlatforms.RIDS.Has(rid) && !byRid.Has(rid)), $"Duplicate or unsupported platform {rid}");
            Require((result["version"] == release.Version && result["archiveSha256"] == checksum &&
                    result["schema"] == release.Plan),
                $"Mismatched release for {rid}");
            Require(
                (result["checks"] == release.Checks && Truthy(FullMatch("11\\.0\\.\\d+", result["runtime"])) &&
                    Truthy(FullMatch("[0-9a-f]{64}", result["bindingsSha256"]))),
                $"Incomplete checks for {rid}");
            byRid.Set(rid, result);
        }
        Require(Distinct(byRid) == Distinct(CheckPlatforms.RIDS),
            $"Missing native platforms: {Ordered((Distinct(CheckPlatforms.RIDS) - Distinct(byRid)))}");
        Require(Distinct(records.Select(r => r["bindingsSha256"])).Length == 1, "Cross-platform binding drift");
        if (checksum == CheckFreeze.BASELINE["archiveSha256"])
        {
            Require(records[0]["bindingsSha256"] == CheckFreeze.BASELINE["bindingsSha256"], "Binding drift from frozen RC3");
        }
        return Map(
            ("version", release.Version), ("archiveSha256", checksum),
            ("platforms", Collect(CheckPlatforms.RIDS.Select(rid => byRid[rid]))));
    }

    internal static Value ReadReport(Value path)
    {
        return ReadUniqueJson(path.ReadBytes());
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add(
            "archive",
            help: "zip with adjacent .zip.sha256 file, defaults to the current release",
            fallback: Root / "artifacts" / (Current.Prefix + ".zip"));
        parser.Add("--rid", choices: CheckPlatforms.RIDS, help: "run on this native platform");
        parser.Add("--merge", help: "directory containing only native JSON reports");
        parser.Add("--report", required: true, help: "new output JSON file");
        Value opts = parser.Parse(argv, exclusive: true);
        if (opts["report"].Exists())
        {
            throw new ArgumentException("--report must name a new file");
        }
        Value checksum = CheckArchive(opts["archive"], Current);
        Value result = default;
        if (opts["merge"].HasValue)
        {
            Value reports = Collect(Ordered(opts["merge"].Glob("*.json")).Select(p => ReadReport(p)));
            result = Combine(reports, checksum);
        }
        else
        {
            using (var folder = new Workspace(prefix: "astra kit "))
            {
                result = Inspect(opts["archive"], FilePath(folder).Resolve(), opts["rid"], checksum, Current);
            }
        }
        using (var stream = new NewFile(opts["report"]))
        {
            stream.Write((Json(result, pretty: true) + "\n"));
        }
        Log($"PASS {Fallback(opts["rid"], "all native platforms")} {checksum}");
        return 0;
    }
}
