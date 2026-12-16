namespace Astra.Build;

internal static class CheckExpressions
{
    internal const string Description = "Build FarmStand mods offline, compose them, then replay the discount DLL against a changed game.";

    internal static void CheckMembers(Value work, ExpressionRunner run, Value cli, Value game, Value discount, Value release, Value bundle, Value verify)
    {
        Value sample = Root / "samples/FarmStandMods";
        Value demo = Root / "demo/farmstand";
        Value mods = work / "mods";
        mods.MakeDirectory();
        foreach (var name in Seq("Contracts", "Ledger", "Receipt"))
        {
            Value folder = (name == "Contracts" ? demo : demo / "mods");
            Value source = (bundle.HasValue ? folder : sample / name / release);
            Copy(source / $"FarmStand.{name}.dll", (name == "Contracts" ? work : mods));
        }
        var (ledger, receipt) = Collect(Seq("Ledger", "Receipt").Select(name => mods / $"FarmStand.{name}.dll"));
        Value solo = "apple=360 pear=360 affordable=False";
        foreach (var plugin in Seq(ledger, receipt))
        {
            Require(run(Seq(cli, "run", game, "--mod", plugin)) == solo, $"{plugin.Name} requires the other mod");
        }
        Value both = Seq("--mods", mods);
        Value plain = $"apple=360\nunits=3 highest=360\npear=360\nunits=6 highest=360\n{solo}";
        Require(run(Seq([cli, "run", game, .. both])) == plain, "incorrect state or duplicate event subscription");
        Value combined = Seq([.. both, "--mod", discount]);
        Value reverse = Seq("--mod", discount, "--mod", receipt, "--mod", ledger);
        Value saved = work / "members.json";
        run(Seq([cli, "plan", game, .. combined, "--out", saved]));
        Value plan = ParseJson(saved.ReadBytes());
        Value kinds = Collect(plan["Members"].Select(m => m["Kind"]));
        Require(
            (plan["SchemaVersion"] == CheckFreeze.PlanSchema && kinds.Occurrences("UniqueProperty") == 2 &&
                kinds.Occurrences("UniqueEvent") == 1 &&
                plan["Interfaces"][0]["Slots"].Length == 4 &&
                Total(Collect(plan["Members"].Select(m => m["HasInitializer"]))) == 1),
            "missing member metadata");
        Require(plan == ParseJson(run(Seq([cli, "plan", game, .. reverse, "--json"]))), "mod order changed the plan");
        Value expected = "apple=210\nunits=3 highest=210\npear=360\nunits=6 highest=360\napple=210 pear=360 affordable=True";
        Require(run(Seq([cli, "run", game, .. reverse, "--baseline", saved])) == expected, "incorrect combined result");
        run(Seq([cli, "weave", game, .. combined, "--baseline", saved, .. verify, "--out", "combined"]));
        Require(run(Seq("combined/FarmStand.dll")) == expected, "standalone game lost a dependency or binding");
        Log("PASS separate mods, two load orders, private setter, event lifetime and generic helper");

        // Compile the actual author code against the packaged analyzer in a clean consumer.
        Value project = work / "Author";
        project.MakeDirectory();
        (project / "Author.csproj").WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n    <Nullable>enable</Nullable>\n    <ImplicitUsings>enable</ImplicitUsings>\n    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Astra.Mixin\" Version=\"[{BuildInfo.Version}]\" />\n    <Reference Include=\"FarmStand\" HintPath=\"../FarmStand.dll\" Private=\"false\" />\n    <Reference Include=\"FarmStand.Contracts\" HintPath=\"../FarmStand.Contracts.dll\" Private=\"false\" />\n  </ItemGroup>\n</Project>");
        foreach (var name in Seq("Ledger", "Receipt"))
        {
            Copy(sample / name / $"{name}.cs", project);
        }
        Value build = Seq("build", project, "-c", "Release", "--disable-build-servers", "-m:1", "-v:q");
        run(Seq([.. build, "--source", work / "packages"]));
        Require(run(Seq(cli, "run", game, "--mod", project / release / "Author.dll", "--mod", discount)) == expected,
            "NuGet consumer differs from the two sample assemblies");
        (project / "Invalid.cs").WriteText(
            """
            using Astra.Mixin;
            [Mixin(typeof(FarmStand.Stand), Id="farm.bad")]
            sealed class Invalid {
                [Unique] int Count { get; init; }
                [Unique] static T Borrow<T>(ref T value) => value;
            }

            """);
        Value errors = run(Seq([.. build, "--no-restore"]), code: 1);
        Require((errors.Has("ASA046") && errors.Has("ASA047")), errors);
        Log("PASS offline NuGet author build and compiler diagnostics ASA046 / ASA047");
    }

    internal static void Check(Value work, Value options)
    {
        Value release = BuildInfo.Release;
        Value tools = Root / (options["bundle"].HasValue ? "cli" : Val("src/Astra.Mixin.Cli") / release / "publish");
        Value feed = Root / (options["bundle"].HasValue ? "packages" : "artifacts/packages");
        Value src = Root / "samples/FarmStand";
        Value built = (options["bundle"].HasValue ? Root / "demo/farmstand" : src / release);
        Value cli = work / "cli/Astra.Mixin.Cli.dll";
        CopyTree(tools, cli.Parent);
        Value packages = work / "packages";
        packages.MakeDirectory();
        Copy(feed / $"Astra.Mixin.{BuildInfo.Version}.nupkg", packages);
        Value game = work / "FarmStand.dll";
        foreach (var suffix in Seq(".dll", ".runtimeconfig.json", ".deps.json"))
        {
            Copy(built / ("FarmStand" + suffix), work);
        }
        Value env = Merge(Variables(),
            Map(
                ("NUGET_PACKAGES", AsText(work / "cache")), ("DOTNET_CLI_HOME", AsText(work / "home")),
                ("DOTNET_NOLOGO", "1"), ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"),
                ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "1"), ("DOTNET_GENERATE_ASPNET_CERTIFICATE", "false"),
                ("UseSharedCompilation", "false"), ("MSBUILDDISABLENODEREUSE", "1")));

        Value Run(Value args, Value code = default, Value answers = default)
        {
            if (code.IsNull) code = 0;
            if (answers.IsNull) answers = "";
            Value p = Execute(Seq(["dotnet", .. args]), cwd: work, env: env, input: answers, timeout: 180);
            Require(p["returncode"] == code,
                $"{args} -> {p["returncode"]}\n{p["stdout"].Slice(-1300, Nil)}\n{p["stderr"].Slice(-900, Nil)}");
            return ((p["stdout"] + (code.HasValue ? p["stderr"] : ""))).Trim();
        }

        Value Expressions(Value method)
        {
            return ParseJson(Run(Seq(cli, "targets", game, "--expressions", ("Stand::" + method), "--json")));
        }

        Value original = Hash(game.ReadBytes());
        Require(Run(Seq(game)) == "apple=360 pear=360 affordable=False", "unexpected original game");
        var (product, total) = Expressions("Quote");
        Require((product["Pattern"] == "price * units" && product["Result"] == "int" &&
                total["Pattern"] == "(price * units) + fee"),
            Seq(product, total));
        Value condition = Expressions("CanBuy").Single();
        Require((condition["Result"] == "bool" && condition["Pattern"] == "coins >= total"), condition);
        Value project = work / "MyMod";
        Value @new = Seq(cli, "new", "farm.half", "--game", game, "--target", "Stand::Quote", "--out", project);
        foreach (var (invalidArgs, word) in Seq(
            Seq(Seq("price *"), "AM340"), Seq(Seq("units * price"), "AM131"),
            Seq(Seq("price * units", "--at", "value"), "--expression")))
        {
            Value message = Run(Seq([.. @new, "--expression", .. invalidArgs]), code: 1);
            Require((message.Has(word) && !project.Exists()), message);
        }
        Run(Seq([.. @new, "--expression", product["Pattern"]]));
        Value @file = project / "Mixin.cs";
        Value source = @file.ReadText();
        Require((source.Has("Expression(\"price * units\")") && source.Has("int current, string item")), source);
        @file.WriteText(source.Replace("return current;", "return item == \"apple\" ? current / 2 : current;"));
        Value expected = "apple=210 pear=360 affordable=True";
        Require(Run(Seq("run", "--project", project, "-c", "Release")).Has(expected), "discount affected the fee or pears");
        Value mod = project / release / "AstraPlugin.farm.half.dll";
        Value args = Seq("--mod", mod);
        Value saved = work / "plan.json";
        Run(Seq([cli, "plan", game, .. args, "--out", saved]));
        Value plan = ParseJson(saved.ReadBytes());
        Require((plan["Selections"][0]["PointSpec"] == "Expression price * units" &&
                plan["Hooks"][0]["Offsets"] == Seq(product["Offset"])),
            "preview and plan disagree");
        Value hashes = FromPairs(Seq(mod, saved).Select(p => Seq(p, Hash(p.ReadBytes()))));
        Value verify = (options["verifier"].HasValue ? Seq("--verify-il", options["verifier"].Resolve()) : Seq());
        Run(Seq([cli, "weave", game, .. args, "--baseline", saved, .. verify, "--out", "standalone"]));
        Require(Run(Seq("standalone/FarmStand.dll")) == expected, "export");
        Log("PASS expression preview, type inference, generated mod and standalone subtotal");
        CheckMembers(work, Run, cli, game, mod, release, options["bundle"], verify);

        Run(Seq(cli, "new", "--interactive", "--game", game, "--out", "Check"), answers: "CanBuy\n1\n9\n1\nfarm.check\n");
        Value generated = work / "Check/Mixin.cs";
        Value text = generated.ReadText();
        Require((text.Has("Expression(\"coins >= total\")") && text.Has("bool current")), text);
        generated.WriteText(text.Replace("return current;", "return !current;"));
        (work / "Check/Charge.cs").WriteText("""
            using Astra.Mixin;
            [Mixin(typeof(FarmStand.Stand), Id = "farm.charge", Priority = -1)]
            public static class Charge {
                [ModifyExpressionValue("Quote"), Expression("@(price * units) + fee")]
                public static int Raise(int current) => current < 300 ? current + 60 : current;
            }
            """);
        Require(Run(Seq("run", "--project", "Check", "-c", "Release")).Has("apple=360 pear=360 affordable=True"), "bool");
        Log("PASS guided comparison, no original DLL replacement");
        Value stack = Seq([game, .. args, "--mod", work / "Check" / release / "AstraPlugin.farm.check.dll"]);
        var shared = ParseJson(Run(Seq([cli, "audit", .. stack, "--strict-returns", "--json"])));
        Require(shared["Status"] == "Ready" && shared["Findings"].Single()["Code"] == "AM188", shared);
        var denied = ParseJson(Run(Seq([cli, "audit", .. stack, "--strict-expressions", "--json"]), code: 2));
        Require(denied["Status"] == "Blocked" && denied["Findings"].Single()["Participants"].Length == 2, denied);
        Require(Run(Seq([cli, "weave", .. stack, "--strict-expressions", "--out", "blocked"]), code: 2).Has("AM188")
            && !(work / "blocked").Exists(), "shared expression was exported");
        Log("PASS expression sharing, separate return policy and atomic strict refusal");

        Value Variant(Value name, Value rule)
        {
            Value folder = work / name;
            folder.MakeDirectory();
            Copy(src / "FarmStand.csproj", folder);
            Value code = (src / "Program.cs").ReadText();
            Value changed = code.Replace("price * units + fee", rule);
            Require(changed != code, "game fixture changed");
            (folder / "Program.cs").WriteText(changed);

            // Preserve the game's assembly identity from Directory.Build.props when
            // compiling outside the repository. Only the method body should vary.
            Run(Seq(
                    "build", folder, "-c", "Release", "--source", packages, "--disable-build-servers", "-m:1",
                    ("-p:Version=" + BuildInfo.Version), "-p:AssemblyVersion=1.0.0.0"));
            return folder / release / game.Name;
        }

        Value moved = Variant("Moved", "fee + price * units");
        Require(Run(Seq([cli, "run", moved, .. args])) == expected, "moved subtotal");
        Value review = ParseJson(Run(Seq([cli, "audit", moved, .. args, "--baseline", saved, "--json"]), code: 3));
        Require((review["Status"] == "Review" && review["ComparedToBaseline"].HasValue &&
                Distinct(review["Findings"].Select(f => f["Code"])).Has("AM164")),
            review);
        Value duplicate = Variant("Repeated", "price * units + fee + price * units");
        Value refused = Run(Seq(
                cli, "new", "farm.bad", "--game", duplicate, "--target", "Stand::Quote", "--expression",
                product["Pattern"], "--out", "invalid"),
            code: 1);
        Require((refused.Has("AM131") && refused.Occurrences("IL_") >= 2), refused);
        Require(refused.Has("@(price * units) + fee"), refused);
        Value choices = ParseJson(Run(Seq(cli, "targets", duplicate, "--expressions", "Stand::Quote", "--json")));
        var (first, second) = Collect(Enumerate(choices, 1).Where(pair0 => pair0[1]["Pattern"] == product["Pattern"]).Select(pair0 => pair0[0]));
        Value wizard = Seq(cli, "new", "--interactive", "--game", duplicate, "--out", "Second");
        Run(Seq(cli, "new", "--interactive", "--game", duplicate, "--out", "Focused"),
            answers: $"Quote\n1\n9\n{first}\nc\nfarm.context\n");
        Value focused = (work / "Focused/Mixin.cs").ReadText();
        Require(focused.Has("Expression(\"@(price * units) + fee\")") && !focused.Has("Ordinal ="), focused);
        Value prompt = $"Quote\n1\n9\n{second}\n";
        Value declined = Run(wizard, answers: (prompt + "\n:q\n"));
        Require((declined.Has("AM131") && !(work / "Second").Exists()), "ambiguous selection was not confirmed");
        Value choice = Run(wizard, answers: (prompt + "y\nfarm.second\n"));
        Value selected = work / "Second/Mixin.cs";
        Value code = selected.ReadText();
        Value offset = choices[(second - 1)]["Offset"];
        Require((first < second && choice.Has($"IL_{offset:X4}") && code.Has("Require = 2, Ordinal = 1")), choice);
        selected.WriteText(code.Replace("return current;", "return item == \"apple\" ? current / 2 : current;"));
        Require(Run(Seq("run", "--project", "Second", "-c", "Release")).Has("apple=510 pear=660 affordable=False"),
            "selected occurrence changed more than one subtotal");
        Value precise = work / "Second" / release / "AstraPlugin.farm.second.dll";
        Value chosen = ParseJson(Run(Seq(cli, "plan", duplicate, "--mod", precise, "--json")));
        Require((chosen["Hooks"][0]["Offsets"] == Seq(offset) && chosen["Selections"][0]["Candidates"] == 2), chosen);
        Value changedCount = Run(Seq(cli, "plan", game, "--mod", precise), code: 2);
        Require(changedCount.Has("AM131"), changedCount);
        Log("PASS guided disambiguation, cancellation, exact offset and rejection after a count change");
        foreach (var update in Seq(duplicate, Variant("Removed", "price + fee")))
        {
            Value message = Run(Seq([cli, "weave", update, .. args, "--out", "invalid"]), code: 2);
            Require((message.Has("AM131") && !Truthy(Collect(work.Glob("invalid*")))), message);
        }
        Require((original == Hash(game.ReadBytes()) && hashes.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1])),
            "modified inputs");
        Log("PASS same mod after reordering, baseline review and atomic refusal of ambiguous or removed operations");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", flag: true);
        parser.Add("--verifier");
        using (var tmp = new Workspace(prefix: "astra-expressions-"))
        {
            Check(FilePath(tmp).Resolve(), parser.Parse(argv));
        }
        return 0;
    }
}
