namespace Astra.Build;

internal static class CheckItemIds
{
    internal const string Description = "Use one compiled reward mod with reordered, removed, duplicated and dynamic game IDs.";

    internal static void Check(Value work, Value options)
    {
        Value release = BuildInfo.Release;
        Value tools = Root / (options["bundle"].HasValue ? "cli" : Val("src/Astra.Mixin.Cli") / release / "publish");
        Value packages = Root / (options["bundle"].HasValue ? "packages" : "artifacts/packages");
        Value project = Root / "samples/Orchard";
        Value source = (options["bundle"].HasValue ? Root / "demo/orchard" : project / release);
        Value kit = work / "果园 RC2";
        Value cli = FilePath("cli/Astra.Mixin.Cli.dll");
        Value host = FilePath("original/Orchard.dll");
        Value selector = "Orchard.Rewards::OpenCrate()";
        CopyTree(tools, kit / "cli");
        (kit / "packages").MakeDirectory();
        Copy(packages / $"Astra.Mixin.{BuildInfo.Version}.nupkg", kit / "packages");
        (kit / host.Parent).MakeDirectory();
        foreach (var ext in Seq(".dll", ".runtimeconfig.json", ".deps.json"))
        {
            Copy(source / ("Orchard" + ext), kit / host.Parent);
        }

        Value env = Merge(Variables(),
            Map(
                ("NUGET_PACKAGES", AsText(work / "fresh")), ("DOTNET_CLI_HOME", AsText(work / "home")),
                ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"), ("DOTNET_NOLOGO", "1"),
                ("DOTNET_GENERATE_ASPNET_CERTIFICATE", "false"), ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "1"),
                ("MSBUILDDISABLENODEREUSE", "1"), ("UseSharedCompilation", "false")));

        Value Run(Value args, Value code = default, Value cwd = default, Value answers = default)
        {
            if (code.IsNull) code = 0;
            if (cwd.IsNull) cwd = kit;
            if (answers.IsNull) answers = "";
            Value proc = Execute(Seq(["dotnet", .. args]), cwd: cwd, env: env, timeout: 180, input: answers);
            Require(proc["returncode"] == code,
                $"{args} -> {proc["returncode"]}\n{proc["stdout"].Slice(-1500, Nil)}\n{proc["stderr"].Slice(-1000, Nil)}");
            return (code == 0 ? proc["stdout"].Trim() : (proc["stdout"] + proc["stderr"]));
        }

        Value Digest(Value p)
        {
            return Hash((kit / p).ReadBytes());
        }

        Value Show(Value game)
        {
            return ParseJson(Run(Seq(cli, "targets", game, "--calls", selector, "--show-strings", "--json")));
        }

        Require(!Run(Seq(cli, "targets", host, "--calls", selector, "--json")).Has("apple"), "unexpected literal disclosure");
        Value rows = Show(host);
        Require((Collect(rows.Select(r => r["Literal"])) == Seq("apple", "pear", "honey") &&
                rows.All(r => r["UniqueLiteral"].HasValue)),
            rows);
        Run(Seq(cli, "new", "--interactive", "--game", host), answers: "OpenCrate\n1\n6\n1\n1\nfarm.apples\n");
        Value mod = kit / "farm.apples";
        Value code = mod / "Mixin.cs";
        Value body = code.ReadText();
        Require((body.Has("ModifyArg(") && body.Has("StringArg = \"apple\"") && !body.Has("Ordinal =")), body);
        Value original = Run(Seq(host, "rewards"));
        Value unmodified = Run(Seq("run", "-c", "Release", "--", "rewards"), cwd: mod);
        Require(original.Has("苹果 +3") && unmodified == original, $"Expected {original}, got {unmodified}");
        code.WriteText(body.Replace("        return value;", "        return value * 2;"));
        Value expected = original.Replace("苹果 +3", "苹果 +6");
        Require(Run(Seq("run", "-c", "Release", "--", "rewards"), cwd: mod) == expected, "wrong reward");
        Value plugin = mod / release / "AstraPlugin.farm.apples.dll";
        Value args = Seq("--mod", plugin);
        Value approved = kit / "approved.json";
        Run(Seq([cli, "plan", host, .. args, "--out", approved]));
        Value doc = approved.ReadText();
        Require((doc.Has("StringArg[*]=") && !doc.Has("\"apple\"") && ParseJson(doc)["Hooks"][0]["ArgumentIndex"] == 1),
            "wrong binding or literal in saved plan");
        Value originals = FromPairs(Seq(host, plugin, approved).Select(p => Seq(p, Digest(p))));
        Log("PASS normal generated mod, ID-specific quantity edit and redacted plan");

        // Each variant has the same assembly and target name. Never rebuild the original mod.
        Value Variant(Value name, Func<Value, Value>? change = default)
        {
            Value folder = work / name;
            CopyTree(project, folder, ignore: Seq("bin", "obj"));
            Value @file = folder / "Rewards.cs";
            if (change is not null)
            {
                Value src = @file.ReadText();
                Value updated = change!(src);
                Require(updated != src, name);
                @file.WriteText(updated);
            }
            Value flags = (change is not null ? Seq() : Seq("-p:DefineConstants=REORDERED"));
            Run(Seq(["build", folder, "-c", "Release", "--source", kit / "packages", "--disable-build-servers", "-m:1", "-o", kit / name, .. flags]));
            return FilePath(name) / "Orchard.dll";
        }

        Value moved = Variant("moved");
        Require(Collect(Show(moved).Select(r => r["Literal"])) == Seq("pear", "honey", "apple"), "game order unchanged");
        Require(Run(Seq([cli, "run", moved, .. args, "--", "rewards"])) == expected, "mod followed old position");
        Value audit = ParseJson(Run(Seq([cli, "audit", moved, .. args, "--baseline", approved, "--json"]), code: 3));
        Require((audit["Status"] == "Review" && audit["ComparedToBaseline"].HasValue), audit);
        Run(Seq([cli, "weave", moved, .. args, "--baseline", approved, "--out", "pending"]), code: 3);
        Require(!(kit / "pending").Exists(), "review gate left output");
        Value proof = (options["verifier"].HasValue ? Seq("--verify-il", options["verifier"].Resolve()) : Seq());
        Run(Seq([cli, "weave", moved, .. args, "--out", "standalone", .. proof]));
        Require(Run(Seq("standalone/Orchard.dll", "rewards")) == expected, "bad standalone output");
        Log("PASS same plugin after reordering, review gate and standalone export");

        Value duplicate = Variant("duplicate", s => s.Replace("Give(\"pear\", 2)", "Give(\"apple\", 2)"));
        Value @dynamic = Variant("dynamic",
            s => s.Replace("Give(\"apple\", 3)", "Give(Id(), 3)").Replace("public void OpenCrate()", "private static string Id() => \"apple\"; public void OpenCrate()"));
        Value missing = Variant("missing", s => s.Replace("Give(\"apple\", 3)", "Give(\"orange\", 3)"));
        foreach (var game in Seq(duplicate, @dynamic, missing))
        {
            Value failed = Run(Seq([cli, "weave", game, .. args, "--out", "invalid"]), code: 2);
            Require((failed.Has("AM131") && !Truthy(Collect(kit.Glob("invalid*")))), failed);
        }
        foreach (var game in Seq(duplicate, @dynamic))
        {
            Value msg = Run(Seq(
                    cli, "new", "farm.bad", "--game", game, "--target", selector, "--call", "1", "--modify-arg", "1",
                    "--by-id", "--out", "bad"),
                code: 1);
            Require((msg.Has("--by-id") && !Truthy(Collect(kit.Glob("bad*")))), msg);
        }
        Run(Seq(
                cli, "new", "farm.position", "--game", host, "--target", selector, "--call", "2", "--modify-arg", "1",
                "--out", "position"));
        Value byPosition = (kit / "position/Mixin.cs").ReadText();
        Require((byPosition.Has("Require = 3, Ordinal = 1") && !byPosition.Has("StringArg")), byPosition);
        Run(Seq(
                cli, "new", "farm.observe", "--game", host, "--target", selector, "--call", "1", "--call", "3", "--at",
                "after", "--by-id", "--out", "observer"));
        Value byId = (kit / "observer/Mixin.cs").ReadText();
        Require((byId.Has("StringArg = \"apple\"") && byId.Has("StringArg = \"honey\"") && !byId.Has("AtOrdinal")), byId);
        Require(Run(Seq("run", "-c", "Release", "--", "rewards"), cwd: kit / "observer") == original, byId);
        foreach (var bad in Seq(
            Seq("--call", "1", "--modify-arg", "2"), Seq("--modify-arg", "1"),
            Seq("--call", "1", "--call", "2", "--modify-arg", "0"), Seq("--by-id")))
        {
            Run(Seq([cli, "new", "farm.bad", "--game", host, "--target", selector, "--out", "bad", .. bad]), code: 1);
            Require(!Truthy(Collect(kit.Glob("bad*"))), "partial project");
        }
        Require(originals.Items().All(pair0 => Digest(pair0[0]) == pair0[1]), "game, plugin or approved plan was modified");
        Log("PASS missing, dynamic and duplicate IDs, malformed options, atomic refusal and original inputs");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", flag: true);
        parser.Add("--verifier");
        using (var tmp = new Workspace(prefix: "astra-ids-"))
        {
            Check(FilePath(tmp).Resolve(), parser.Parse(argv));
        }
        return 0;
    }
}
