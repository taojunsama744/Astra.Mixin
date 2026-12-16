namespace Astra.Build;

internal static class CheckOnboarding
{
    internal const string Description = "Check CLI help, error recovery and a first offline plugin using isolated temporary directories.";

    internal static readonly Value DLL = "Astra.Mixin.Cli.dll";

    internal static void Check(Value work, Value options)
    {
        Value env = Merge(Variables(),
            Map(
                ("DOTNET_CLI_HOME", AsText(work / "home")), ("NUGET_PACKAGES", AsText(work / "cache")),
                ("DOTNET_NOLOGO", "1"), ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"),
                ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "1"), ("DOTNET_CLI_USE_MSBUILD_SERVER", "0"),
                ("UseSharedCompilation", "false")));

        Value Run(Value args, Value cwd = default, Value status = default)
        {
            if (cwd.IsNull) cwd = work;
            if (status.IsNull) status = 0;
            Value proc = Execute(Seq(["dotnet", .. args]), cwd: cwd, env: env, timeout: 180);
            Require(proc["returncode"] == status,
                $"{args} -> {proc["returncode"]}\n{proc["stdout"].Slice(-2500, Nil)}\n{proc["stderr"].Slice(-1500, Nil)}");
            return proc;
        }

        Value source = Root / "src/Astra.Mixin.Cli" / BuildInfo.Release;
        Value cli = (options["bundle"].HasValue ? Root / "cli" : source) / DLL;
        Value shop = Root / (options["bundle"].HasValue ? "demo/Shop.dll" : "samples/Shop/bin/Release/net11.0/Shop.dll");
        Require((shop.IsFile() && cli.IsFile()), "Build Release and pack first");
        Require(Run(Seq(cli, "--version"))["stdout"].Trim() == BuildInfo.Version, "CLI version mismatch");
        foreach (var name in Seq("new", "targets", "resolve", "plan", "audit", "run", "weave", "refmap", "locals", "explain", "schema"))
        {
            Value helpText = Run(Seq(cli, name, "--help"))["stdout"];
            Require((helpText.Has($"astra-mixin {name} ") && helpText.Has("Example") &&
                    Run(Seq(cli, "help", name))["stdout"] == helpText),
                $"{name} help mismatch");
        }
        Require(Run(Seq(cli, "plan", "absent.dll", "-h"))["stdout"].Has("--mod "), "help tried to read the host");
        Log("PASS command help for all 11 commands without file access");

        Value mistakes = work / "mistakes";
        mistakes.MakeDirectory();
        foreach (var (args, expectedError) in Seq(
            Seq(Seq("weave", shop, "--out", "--json"), "--out"),
            Seq(Seq("weave", shop, "--out", "--verify-il", "missing"), "--out"),
            Seq(Seq("audit", shop, "--html", "--json"), "--html"),
            Seq(Seq("refmap", shop, "--out", "--environment", "qa"), "--out"),
            Seq(Seq("new", "team.fail", "--out", "--unknown"), "--out"),
            Seq(Seq("new", "../bad", "--out", "new/plugin"), "plugin ID"),
            Seq(Seq("locals", shop, "Shop.Checkout::Quote", "--lib", "--json"), "--lib"),
            Seq(Seq("plan", shop, "--mod", "--mods", "absent"), "--mod"),
            Seq(Seq("plan", shop, "--out", "--json"), "--out"),
            Seq(Seq("plan", shop, "--out", "one", "--out", "two"), "Duplicate"),
            Seq(Seq("plan", shop, "--json", "--json"), "Duplicate"),
            Seq(Seq("weave", shop, "--out", "one", "--out", "two"), "Duplicate"),
            Seq(Seq("plan", shop, "--mods", "absent", "--profile", "missing"), "--profile"),
            Seq(Seq("audit", shop, "--point", "missing::Bad", "--html"), "--html"),
            Seq(Seq("resolve", "nonexistent", "--json", "--json"), "Duplicate"), Seq(Seq("run", shop, "--mdo"), "--mdo"),
            Seq(Seq("run", shop, "--out", "accidental"), "--out"), Seq(Seq("weave", shop, "--out", " "), "--out"),
            Seq(Seq("explain", "AM999", "--weaver"), "AM999")))
        {
            Value result = Run(Seq([cli, .. args]), cwd: mistakes, status: 1);
            Require((!result["stdout"].HasValue && result["stderr"].Has(expectedError) &&
                    result["stderr"].Has($"{args[0]} --help")),
                $"Unhelpful usage error {args}: {result["stderr"]}");
            Require(!Truthy(Collect(mistakes.Entries())), $"Unexpected side effects: {args}");
        }
        Log("PASS 19 invalid command lines, actionable stderr and no generated files");

        Value catalog = ParseJson(Run(Seq(cli, "explain", "--weaver", "--json"))["stdout"]);
        Value codes = Distinct();
        foreach (var path in (Root / "src").Recursive("*.cs"))
        {
            if ((Distinct(Seq("WeaverHelp.cs", "DiagnosticHelp.cs", "CommandLine.cs", "AuditOutput.cs")).Has(path.Name) ||
                Truthy(Distinct(Seq("bin", "obj")).Intersection(path.Parts))))
            {
                continue;
            }
            codes.Update(Matches("\\bAM\\d{3}\\b", path.ReadText()));
        }
        Value documented = Distinct();
        foreach (var (first, last) in Matches("^\\| AM(\\d{3})(?:–AM(\\d{3}))? \\|", (Root / "docs/Engineering.md").ReadText(), RegexOptions.Multiline))
        {
            documented.Update(Collect(Range(Number(first), (Number(Fallback(last, first)) + 1)).Select(i => $"AM{i}")));
        }
        Require((Collect(catalog.Select(row => row["Code"])) == Ordered(codes) && documented == codes &&
                catalog.All(row => Truthy(row["Advice"].Trim()))),
            "AM guidance drift between code, CLI and manual");
        Require((Run(Seq(cli, "explain", "am134"))["stdout"].Has("WrapOperation") &&
                Run(Seq(cli, "explain", "AM160"))["stdout"].Has("plan --json")),
            "missing recovery advice");
        Require(Collect(ParseJson(Run(Seq(cli, "explain", "AM120", "--json"))["stdout"]).Select(row => row["Code"])) == Seq("ASA003", "ASA034"),
            "reverse lookup changed");
        Require(ParseJson(Run(Seq(cli, "explain", "AM120", "--weaver", "--json"))["stdout"])[0]["Code"] == "AM120",
            "direct AM lookup failed");
        Log($"PASS {codes.Length} AM entries, reverse compiler lookup and direct guidance");

        Value mods = Collect(Seq("Discount", "Shipping").Select(name => (options["bundle"].HasValue ? Root / "demo/mods" / $"{name}.dll" : Root / "samples" / name / BuildInfo.Release / $"{name}.dll")));
        Value inputs = Seq(shop, "--mod", mods[1], "--mod", mods[0]);
        Value baseline = work / "商店 原始计划.json";
        Value plan = Run(Seq([cli, "plan", .. inputs, "--json"]))["stdout"];
        foreach (var (path, flags) in Seq(Seq(baseline, Seq()), Seq(work / "explicit.json", Seq("--json"))))
        {
            Value saved = Run(Seq([cli, "plan", .. inputs, .. flags, "--out", path]));
            Value originalContent = path.ReadBytes();
            Require((!saved["stdout"].HasValue && originalContent.Decode("utf-8").Replace("\r\n", "\n") == plan),
                "plan --out must preserve the originalContent UTF-8 document and keep stdout clear");
            Run(Seq(cli, "plan", shop, "--out", path), status: 1);
            Require(path.ReadBytes() == originalContent, "replaced an existing plan");
        }
        Run(Seq(cli, "plan", shop, "--out", mistakes), status: 1);
        Value rejected = work / "invalid-plan.json";
        Run(Seq(cli, "plan", shop, "--mod", mods[0], "--mod", mods[0], "--out", rejected), status: 2);
        Require((!rejected.Exists() && !Truthy(Collect(work.Glob(".astra-*.tmp")))), "failed plan leaked output");

        // Race two complete plans with different bindings for one output name.
        Value race = work / "first writer.json";
        var attempts = Seq(inputs, Seq(shop)).Select(args =>
            RunAsync(Seq(["dotnet", cli, "plan", .. args, "--out", race]), work, env, 90));
        Value writers = Collect(Task.WhenAll(attempts).GetAwaiter().GetResult());
        foreach (var writer in writers)
            Require(!writer["stdout"].HasValue, "plan --out leaked a document to stdout");
        Value statuses = Collect(writers.Select(writer => writer["returncode"]));
        Require(Ordered(statuses) == Seq(0, 1), $"Expected a single baseline writer, got {statuses}");
        Value expected = (statuses[0] == 0 ? plan : Run(Seq(cli, "plan", shop, "--json"))["stdout"]);
        Require((race.ReadText() == expected && !Truthy(Collect(work.Glob(".astra-*.tmp")))),
            "Concurrent writes corrupted the baseline or leaked temporary files");
        Log("PASS plan file, Unicode path, JSON equality, concurrent writers and no failed output");
        Value gate = Seq([.. inputs, "--baseline", baseline]);
        Require(Run(Seq([cli, "run", .. gate]))["stdout"].Has("total=18.00"), "valid plan rejected");
        foreach (var field in Seq("Mods", "Hooks"))
        {
            Value altered = ParseJson(plan);
            altered[field].ReverseItems();
            baseline.WriteText(Json(altered));
            Value report = ParseJson(Run(Seq([cli, "audit", .. gate, "--json"]), status: 2)["stdout"]);
            Require((report["Status"] == "Blocked" && report["Findings"][0]["Code"] == "AM160"), $"accepted inconsistent {field} order");
            Value stopped = Run(Seq([cli, "run", .. gate]), status: 2);
            Require((!stopped["stdout"].HasValue && stopped["stderr"].Has("AM160")), "ran with invalid baseline");
            Value target = work / "export";
            Run(Seq([cli, "weave", .. gate, "--out", target]), status: 2);
            Require((!target.Exists() && !Truthy(Collect(work.Glob("export.stage-*")))), "exported with invalid baseline");
        }
        Log("PASS valid baseline and rejected reordered Mods and Hooks for audit, run and weave");

        Value kit = work / "Astra Kit";
        Value feed = kit / "packages";
        feed.MakeDirectory(parents: true);
        Value published = default, packages = default;
        if (options["bundle"].HasValue)
        {
            (published, packages) = Seq(Root / "cli", Root / "packages");
        }
        else
        {
            (published, packages) = Seq(source / "publish", Root / "artifacts/packages");
        }
        CopyTree(published, kit / "cli");
        Value package = $"Astra.Mixin.{BuildInfo.Version}.nupkg";
        Copy(packages / package, feed / package);

        Value Starter(Value version, Value name)
        {
            Value project = work / name;
            Value tool = kit / "cli" / DLL;
            Require(Run(Seq(tool, "--version"))["stdout"].Trim() == version, "lost prerelease or leaked build metadata");
            Run(Seq(tool, "new", "team.first", "--out", project));
            Value plugin = project / "Plugin/Plugin.csproj";
            Require(ReadXml(plugin).Find(".//PackageReference").Get("Version") == version, "wrong template dependency version");
            Value doc = (project / "README.md").ReadText();
            Require((!doc.Has("<feed>") && !doc.Has(".stage-") && !doc.Has(AsText(work))), "non-portable template");
            Value steps = Collect(doc.Lines().Where(line => line.StartsWith("dotnet ")).Select(line => SplitCommand(line).Slice(1, Nil)));
            Require(
                (steps.Length == 3 && steps[0][0] == "build" && steps[0][-2] == "--source" &&
                    (project / steps[0][-1]).Resolve() == feed &&
                    steps.Slice(1, Nil).All(step => (project / step[0]).Resolve() == tool)),
                $"wrong generated paths: {steps}");
            Run(steps[0], cwd: project);
            Require(Run(steps[1], cwd: project)["stdout"].Has("team.first"), "profile resolution failed");
            Require(Run(steps[2], cwd: project)["stdout"].Trim() == "readings=4,13,2,18 units=1,17 accepted=4", "plugin failed");
            Log($"PASS {version} generated README commands and real plugin output");
            return Seq(project, steps);
        }

        var (project, steps) = Starter(BuildInfo.Version, "First Plugin");
        Value bonus = project / "Plugin/Bonus.cs";
        Value original = bonus.ReadText();
        bonus.WriteText(original.Replace("int channel", "long channel"));
        Value failed = Run(steps[0], cwd: project, status: 1);
        Require((((failed["stdout"] + failed["stderr"])).Has("ASA004") &&
                Run(Seq(cli, "explain", "ASA004"))["stdout"].Has("receiver")),
            "no usable diagnostic for wrong input type");
        bonus.WriteText(original);
        Run(steps[0], cwd: project);
        Require(Run(steps[2], cwd: project)["stdout"].Has("4,13,2,18"), "repair did not recover");
        Log("PASS compile failure, offline ASA004 lookup, repair and successful rerun");

        Value entry = project / "Host/Program.cs";
        entry.WriteText("System.Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(args));");
        Run(Seq("build", "Host/Pulse.App.csproj", "-c", "Release", "--no-restore"), cwd: project);
        Value forwarded = Seq("--help", "--json", "--", "two words", "");
        Value stdout = Run(Seq([cli, "run", project / "Host" / BuildInfo.Release / "Pulse.App.dll", "--", .. forwarded]))["stdout"];
        Require(ParseJson(stdout) == forwarded, "CLI consumed or rewrote host arguments");
        Log("PASS run -- forwards the complete host argument list");

        if (options["prerelease"].HasValue)
        {
            // Exercise a real package suffix independently of the numeric assembly version.
            Value scratch = work / "build";
            CopyTree(Root / "src", scratch / "src", ignore: Seq("bin", "obj"));
            CopyTree(Root / "docs/schemas", scratch / "docs/schemas");
            foreach (var item in Seq(
                "global.json", "Directory.Build.props", "README.md", "README.zh-CN.md", "LICENSE",
                "THIRD-PARTY-NOTICES.md", "samples/Pulse/App/Program.cs"))
            {
                (scratch / item).Parent.MakeDirectory(parents: true, existOk: true);
                Copy(Root / item, scratch / item);
            }
            Value cache = FilePath(Variables().Get("NUGET_PACKAGES", Home / ".nuget/packages"));
            Value cecil = (options["bundle"].HasValue ? packages : cache / "mono.cecil/0.11.6");
            Value preview = (BuildInfo.Version.Split("-")[0] + "-rc.1");
            Value flags = Seq(
                "-c", "Release", "--disable-build-servers", "-m:1", $"-p:Version={preview}",
                $"-p:InformationalVersion={preview}+local.42");
            Value extra = (options["bundle"].HasValue ? Seq() : Seq("--source", BuildDependencies.CompositionPackage().Parent));
            Run(Seq(["build", "src/Astra.Mixin.Cli", "--source", cecil, .. extra, .. flags]), cwd: scratch);
            foreach (var target in Seq("Astra.Mixin", "Astra.Mixin.Cli"))
            {
                Run(Seq(["pack", $"src/{target}", "--no-build", "--no-restore", "-o", feed, .. flags]), cwd: scratch);
            }
            CopyTree(scratch / "src/Astra.Mixin.Cli" / BuildInfo.Release / "publish", kit / "cli", dirsExistOk: true);
            Starter(preview, "Preview Plugin");
        }
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", help: "use a release zip after extraction", flag: true);
        parser.Add("--prerelease", help: "build a throwaway local prerelease in isolation", flag: true);
        using (var folder = new Workspace(prefix: "astra-first-"))
        {
            Check(FilePath(folder).Resolve(), parser.Parse(argv));
        }
        return 0;
    }
}
