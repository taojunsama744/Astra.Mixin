namespace Astra.Build;

internal static partial class CheckPrevious
{
    internal const string Description = "Replay pinned historical releases through 1.1 against the candidate CLI.";

    internal static void ComparePackages(Value work, Value old, Value version, Value bundle)
    {
        // Use the same backward-compatibility task as .NET SDK package validation.
        // Assembly versions can advance. Public signatures are also checked exactly below.
        Value project = work / "Compare.proj";
        project.WriteText(
            """
            <Project>
              <UsingTask TaskName="Microsoft.DotNet.ApiCompat.Task.ValidatePackageTask"
                  AssemblyFile="$(MSBuildSDKsPath)/Microsoft.NET.Sdk/tools/net11.0/Microsoft.DotNet.ApiCompat.Task.dll" />
              <Target Name="Check">
                <Microsoft.DotNet.ApiCompat.Task.ValidatePackageTask
                    PackageTargetPath="$(Package)"
                    BaselinePackageTargetPath="$(Previous)"
                    RunApiCompat="true"
                    EnableRuleCannotChangeParameterName="true"
                    RuntimeGraph="$(MSBuildToolsPath)/PortableRuntimeIdentifierGraph.json"
                    RoslynAssembliesPath="$(MSBuildToolsPath)/Roslyn/bincore" />
              </Target>
            </Project>
            """);
        Value packages = Root / (bundle.HasValue ? "packages" : "artifacts/packages");
        foreach (var name in Seq("Astra.Mixin", "Astra.Mixin.Weaver", "Astra.Mixin.Runtime"))
        {
            Value before = old / "packages" / $"{name}.{version}.nupkg";
            Value after = packages / $"{name}.{BuildInfo.Version}.nupkg";
            Require((before.IsFile() && after.IsFile()), $"Missing package for {name}. Pack the release first.");
            Execute(
                Seq(
                    "dotnet", "msbuild", project, "-nologo", "-t:Check", "-v:minimal", $"-p:Package={after}",
                    $"-p:Previous={before}"),
                cwd: Root,
                env: Merge(Variables(), Map(("DOTNET_CLI_USE_MSBUILD_SERVER", "0"))), check: true, timeout: 90);
            Log($"PASS SDK ApiCompat {name} {version} -> {BuildInfo.Version}");
        }
    }

    internal static Value PinnedVersion(Value archive)
    {
        Value releases = Map(
            ("ac8975924fe90f4df3232e2ee8a2b242cdc8abcd0e1376e6d288f5b3faebb898", "1.2.0-preview.1"),
            ("d5e38d9a76017ba6de5b8582ea2e546007fe6b0b1dac45b459581c89180ef2a1", "1.1.0-preview.1"),
            (CheckFreeze.BASELINE["archiveSha256"], CheckFreeze.BASELINE["reference"]),
            ("9d1e65625c5840be4e0728180d9d3a9fa57ac5411ff24f970bda3d996a9a6a77", "1.0.0-rc.2.local.4"),
            ("c8a028ffd80e998dc62083e2c127283bb7deb3682f624b496aa806900e2d5ba6", "1.0.0-rc.2.local.3"),
            ("7436743c0fef9674f56ba65e709f82a7e1961c4a609afb5e1a62a5b497bd6b57", "1.0.0-rc.2.local.2"),
            ("71cd0014758fdae3170eaa32c85a998c0ac86e5c6ec56a87662256855dc29a7f", "1.0.0-rc.2.local.1"),
            ("f847d215ab162219f2108995ab31510fe89fda2a1355dd19f718945474a40433", "1.0.0-rc.2"),
            ("7aa8b52ac00d0a2c9cb69098f86978e60ced46d53c41d7dcc08219cd74ec6f71", "1.0.0-rc.1.local.4"),
            ("1ec0d5bca7439f8f98baff026b0164a8103ce8bf808d7b9c0d74e177eb0357b6", "1.0.0-rc.1.local.3"),
            ("0883b7d88ccf9e9e4c6eab923d3e2094dfecaad76408280e699e61f3be983dac", "1.0.0-preview.3"),
            ("eafb0035575c61d4561a8acaac276bee99c4bab77265cf00c2391342e0316474", "1.0.0-preview.2"),
            ("f72927f9e88f65ad497df8b4132121c9e9e32836da6612c7f61a7f3d84025eb4", "1.0.0-preview.1"),
            ("ad40422d8c413329d4d592867ce8983afa4dadce29f912b302540f59958c29bb", "0.20.1"),
            (CompareScale.DIGEST, CompareScale.BASELINE),
            ("9349718528ddd0704acd9720452e883e9f86d9920b31aa58073b8d9a836219c7", "0.20.0"));
        Value version = releases.Get(Hash(archive.ReadBytes()));
        Require(!version.IsNull, "Expected a pinned release from 0.19.0 through 1.2.0-preview.1");
        return version;
    }

    internal static Value PlanSchema(Value version)
    {
        if (version == "1.2.0-preview.1") return 19;
        return (Seq(CheckFreeze.BASELINE["reference"], "1.1.0-preview.1").Has(version) ? 18 : 17);
    }

    internal static void CheckRc3Api(Value previous, Value current)
    {
        // Preserve every declaration and enum value in order, apart from the plan writer's format.
        previous = previous.Replace("public const int CurrentSchema = 17", "public const int CurrentSchema = 18");
        Value lines = current.Lines();
        Value changes = InsertionDiff(previous.Lines(), lines);
        Value additions = Seq();
        foreach (var (action, i, j, k, end) in changes)
        {
            Require(Seq("equal", "insert").Has(action), $"Old signature changed at API lines {(i + 1)}..{j}");
            if (action == "insert")
            {
                additions.Add(Seq(i, lines.Slice(k, end)));
            }
        }
        Value digest = Hash(Json(additions).Encode());
        Require(digest == "9695a063f56336d02df41dcc62b05de76e144c91b0767fdc59c38b942b2288d2",
            $"Review RC3 additive API delta {digest}: {additions}");
    }

    internal static void CheckSchema(Value name, Value previous, Value current)
    {
        if (Seq("plan", "audit").Has(name))
        {
            Value old = previous["properties"];
            Value @new = current["properties"];
            @new["Selections"]["items"]["properties"].Pop("PrimaryHandler");
            Value fields = default, assignment = default;
            if (name == "plan")
            {
                Require((old["SchemaVersion"]["const"] == 17 && @new["SchemaVersion"]["const"] == 18), "Plan version");
                @new["SchemaVersion"].Set("const", 17);
                fields = @new["Hooks"]["items"]["properties"];
                assignment = fields["Assignments"]["items"];
            }
            else
            {
                fields = @new["Sites"]["items"]["properties"]["Chain"]["items"]["properties"];
                assignment = fields["Assignment"];
            }
            Value @enum = fields["Point"]["enum"];
            Require(@enum.Slice(-2, Nil) == Seq("WrapWithCondition", "ModifyReceiver"), "Unexpected hook kinds");
            @enum.RemoveLast(2);
            foreach (var key in Seq("LocalSymbol", "Shares"))
            {
                fields.Pop(key);
            }
            foreach (var key in Seq("Symbol", "Writable"))
            {
                fields["CapturedLocals"]["items"]["properties"].Pop(key);
            }
            assignment["properties"].Pop("Through");
        }

        // Old required fields, nesting, constraints and all other schemas stay byte-for-value equivalent.
        Require(previous == current, $"Review JSON contract change in {name}");
    }

    internal static void Replay(Value work, Value options)
    {
        Value version = PinnedVersion(options["previous"]);
        Log($"Checking {version} binaries with the candidate CLI");
        using (var bundle = new Archive(options["previous"]))
        {
            bundle.ExtractTo(work);
        }
        Value old = work / $"Astra.Mixin-{version}";
        if (options["packages"].HasValue)
        {
            ComparePackages(work, old, version, options["bundle"]);
        }
        Value previous = old / "cli/Astra.Mixin.Cli.dll";
        Value current = (options["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli/bin/Release/net11.0") / previous.Name;

        Value Command(Value cli, Value args, Value status = default)
        {
            if (status.IsNull) status = 0;
            Value result = Execute(Seq(["dotnet", cli, .. args]), cwd: work, timeout: 120);
            Require(result["returncode"] == status, $"{args} -> {result["returncode"]} {result["stdout"]} {result["stderr"]}");
            return result["stdout"].Trim();
        }

        if (Seq(CheckFreeze.BASELINE["reference"], "1.1.0-preview.1", "1.2.0-preview.1").Has(version))
        {
            CheckFreeze.Verify(old, previous);
            CheckFreeze.Verify(Root, current);
        }
        else
        {
            LegacyContracts(old, version, previous, current, Command);
        }
        ReplayPlugins(work, old, version, previous, current, Command);
        if (version == "1.1.0-preview.1" || version == "1.2.0-preview.1")
        {
            ReplayExpression(work, old, previous, current, Command, options["bundle"]);
        }
    }

    internal static void ReplayExpression(Value work, Value old, Value previous, Value current, ReplayRunner command, Value bundle)
    {
        Value game = old / "demo/farmstand/FarmStand.dll";
        Value project = work / "Discount";
        command(previous,
            Seq(
                "new", "farm.half", "--game", game, "--target", "Stand::Quote", "--expression", "price * units", "--out",
                project));
        Value path = project / "Mixin.cs";
        Value source = path.ReadText().Replace("return current;", "return item == \"apple\" ? current / 2 : current;");
        path.WriteText(source);
        command("build",
            Seq(
                project, "-c", "Release", "--disable-build-servers", "-m:1", "--source", old / "packages", "--packages",
                work / "cache"));
        Value release = BuildInfo.Release;
        Value mod = project / release / "AstraPlugin.farm.half.dll";
        Value saved = work / "discount.json";
        command(previous, Seq("plan", game, "--mod", mod, "--out", saved));
        Value originals = FromPairs(Seq(game, mod, saved).Select(p => Seq(p, Hash(p.ReadBytes()))));
        foreach (var cli in Seq(previous, current, previous))
        {
            Require(command(cli, Seq("run", game, "--mod", mod, "--baseline", saved)) == "apple=210 pear=360 affordable=True",
                "expression or rollback drift");
        }
        Require(originals.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "Changed an original input");
        Value folder = (bundle.HasValue ? Root / "demo/farmstand" : Root / "samples/FarmStand" / release);
        Value mods = (bundle.HasValue ? folder / "mods" : Root / "samples/FarmStandMods/Ledger" / release);
        Value blocked = ParseJson(command(
                previous,
                Seq("audit", folder / "FarmStand.dll", "--mod", mods / "FarmStand.Ledger.dll", "--json"), status: 2));
        Require((blocked["Status"] == "Blocked" &&
                blocked["Findings"].Any(f => (f["Code"] == "AM151" && f["Message"].Has("Astra.Mixin")))),
            "old loader accepted a newer member contract");
        Log("PASS expression plugin and plan across upgrade and rollback, older loader rejects the new contract with AM151");
    }

    internal static void LegacyContracts(Value old, Value version, Value previous, Value current, ReplayRunner command)
    {
        Value Api(Value root)
        {
            Value text = (root / "docs/PublicAPI.md").ReadText();
            return text.Slice(text.IndexOf("## Astra.Mixin"), Nil);
        }

        // All old signatures must still match. Permit only the reviewed Local.4 additions.
        Value expected = Api(old);
        Value rc2 = version.StartsWith("1.0.0-rc.2");
        if ((!rc2.HasValue && version != "1.0.0-rc.1.local.4"))
        {
            foreach (var attr in Seq("AlsoAt", "Inject"))
            {
                Value start = expected.IndexOf($"public sealed class Astra.Mixin.{attr}Attribute :");
                Value offset = expected.IndexOf("    public object? Constant", start);
                expected = ((expected.Slice(Nil, offset) + "    public int AtOrdinal { get; init; }\n") + expected.Slice(offset, Nil));
            }
            Value pos = expected.IndexOf(
                """
                [AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
                public sealed class Astra.Mixin.OverwriteAttribute
                """);
            expected = ((expected.Slice(Nil, pos) +
                """
                [AttributeUsage(Class, AllowMultiple=False, Inherited=False)]
                public sealed class Astra.Mixin.OptionalMixinAttribute : System.Attribute
                    public Astra.Mixin.MixinSide Side { get; init; }
                    public OptionalMixinAttribute(string assembly, string typeName)
                    public int Priority { get; init; }
                    public string Assembly { get; }
                    public string TypeName { get; }
                    public string? Id { get; init; }


                """) + expected.Slice(pos, Nil));
        }

        // RC2 adds two filter properties on each of these selectors and nothing else.
        if (!rc2.HasValue)
        {
            foreach (var attr in Seq("AlsoAt", "Inject", "CallSite"))
            {
                Value start = expected.IndexOf($"class Astra.Mixin.{attr}Attribute :");
                Value end = expected.IndexOf("\n\n", start);
                Value pos = expected.IndexOf((attr == "CallSite" ? "    public string Callee" : "    public object? Constant"), start);
                expected = ((((expected.Slice(Nil, pos) + "    public int StringArgIndex { get; init; }\n") + expected.Slice(pos, end)) + "\n    public string? StringArg { get; init; }") + expected.Slice(end, Nil));
            }
        }
        CheckRc3Api(expected, CheckFreeze.Rc3Api(Api(Root), BuildInfo.Version));
        Value Catalogue(Value cli)
        {
            Value rows = ParseJson(command(cli, Seq("explain", "--json")));
            foreach (var row in rows)
            {
                if (Seq("ASA004", "ASA005", "ASA006", "ASA018", "ASA030", "ASG007").Has(row["Code"]))
                {
                    Require(Truthy(row.Pop("Advice").Trim()), "Missing compiler advice");
                }
            }
            return FromPairs(rows.Select(r => Seq(r["Code"], r)));
        }
        var (before, after) = Seq(Catalogue(previous), Catalogue(current));
        Require(
            (after.Keys() - before.Keys()) == (Distinct(Seq("ASA041", "ASA042", "ASA043", "ASA044", "ASG008", "ASB001")) | CheckFreeze.COMPILER_ADDITIONS.Keys()),
            "Unexpected compiler diagnostics");
        before["ASA005"]["WeaverCodes"].Add("AM261");
        Require(before["ASA018"]["WeaverCodes"] == Seq("AM210", "AM212"), "Old capture associations");
        before["ASA018"].Set("WeaverCodes", Seq("AM210", "AM211", "AM212", "AM213", "AM283"));
        Require(after["ASA018"]["EditorFix"].HasValue, "Missing capture fix");
        before["ASA018"].Set("EditorFix", after["ASA018"]["EditorFix"]);
        Require(before.Items().All(pair0 => after.Get(pair0[0]) == pair0[1]), "Diagnostic catalogue changed");
        Log("PASS retained published signatures and all compiler diagnostic IDs and associations");
        if ((rc2.HasValue || Seq("1.0.0-preview.3", "1.0.0-rc.1.local.3", "1.0.0-rc.1.local.4").Has(version)))
        {
            // Preserve machine-readable contracts without freezing localized advice.
            foreach (var name in Seq("profile", "manifest", "mapping", "refmap", "plan", "audit", "resolve"))
            {
                CheckSchema(
                    name, ParseJson(command(previous, Seq("schema", name))),
                    CheckFreeze.Rc3Schema(name, ParseJson(command(current, Seq("schema", name))), BuildInfo.Version));
            }
            Value WeaverCodes(Value cli)
            {
                return Ordered(Collect(ParseJson(command(cli, Seq("explain", "--weaver", "--json"))).Select(row => row["Code"])));
            }
            Value added = Seq(["AM215", "AM216", "AM217", "AM218", "AM219", "AM283", .. CheckFreeze.WEAVER_ADDITIONS]);
            if (!Seq("1.0.0-rc.2.local.3", "1.0.0-rc.2.local.4").Has(version))
            {
                added.Add("AM187");
            }
            Require(Ordered((WeaverCodes(previous) + added)) == WeaverCodes(current), "Weaver diagnostic codes changed");
            Log($"PASS seven JSON contracts and weaver diagnostic IDs against {version}");
        }
    }

    internal static void ReplayPlugins(Value work, Value old, Value version, Value previous, Value current, ReplayRunner command)
    {
        foreach (var (name, folder, expected, failure) in Seq(
            Seq("Workshop", "", "total=13 label=A fee=3", Nil),
            Seq("Generic", "app", "boxes=8,red tags=A!,7,A cost=8,10 units=6", "AM332"),
            Seq("Twin", "app", "north=10 south=19", "AM196")))
        {
            Value demo = old / "demo" / name.Lower();
            Value host = demo / folder / (name + ".App.dll");
            Value plugin = demo / "mods" / (name + ".Rules.dll");
            Value inputs = Seq(host, "--mod", plugin);
            Value hashes = Collect(Seq(host, plugin).Select(path => Hash(path.ReadBytes())));
            Value path = work / (name + ".json");
            Value before = command(previous, Seq(["plan", .. inputs, "--json"]));
            path.WriteText(before);
            Value prior = ParseJson(before);
            Value after = ParseJson(command(current, Seq(["plan", .. inputs, "--json"])));

            // The emitted host may reference a newer contract. Everything else, including
            // hook order, candidates, original offsets and digests, must still agree.
            foreach (var (plan, schema) in Seq(Seq(prior, PlanSchema(version)), Seq(after, CheckFreeze.PlanSchema)))
            {
                Require((plan.Pop("SchemaVersion") == schema && plan.Pop("OutputSha256").Length == 64), "Missing plan fields");
            }
            Require(prior == after, $"{name} plan drift");
            Value ready = ParseJson(command(current, Seq(["audit", .. inputs, "--baseline", path, "--json"])));
            Require((ready["Status"] == "Ready" && !ready["Findings"].HasValue), $"{name} review drift");
            Require(AllEqual(
                    command(previous, Seq(["run", .. inputs])),
                    command(current, Seq(["run", .. inputs, "--baseline", path])), expected),
                $"{name} result drift");
            if (failure.HasValue)
            {
                Value args = Seq("audit", demo / "broken" / host.Name, "--mod", plugin, "--json");
                Value findings = Collect(Seq(previous, current).Select(cli => ParseJson(command(cli, args, status: 2))["Findings"]));
                Require((findings[0] == findings[1] && findings[1].Any(f => f["Code"] == failure)), $"{name} lost diagnostic details");
            }
            Require(hashes == Collect(Seq(host, plugin).Select(p => Hash(p.ReadBytes()))), "Old input modified");
            Log(($"PASS original {name} binary, saved plan, audit, result" + (failure.HasValue ? $" and {failure}" : "")));
        }
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("previous", help: "pinned release from 0.19.0 through 1.2.0-preview.1");
        parser.Add("--bundle", flag: true);
        parser.Add("--packages", help: "also run SDK ApiCompat on the actual three library packages", flag: true);
        using (var temp = new Workspace(prefix: "astra-replay-"))
        {
            Replay(FilePath(temp), parser.Parse(argv));
        }
        return 0;
    }
}
