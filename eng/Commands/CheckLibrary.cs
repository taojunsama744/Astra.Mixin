namespace Astra.Build;

internal static class CheckLibrary
{
    internal const string Description = "Exercise member aliases, cross-assembly inheritance, Unique ownership and prefixed contracts.";

    internal static void Check(Value opt, Value work)
    {
        Value cfg = opt["configuration"];
        Value @out = FilePath("bin") / cfg / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / @out) / "Astra.Mixin.Cli.dll";
        Value project = Root / "samples/Library";
        Value sample = (opt["bundle"].HasValue ? Root / "demo/library" : project / "App" / @out);
        Value host = sample / "Library.App.dll";
        Value @base = sample / "Library.Core.dll";
        var (fees, loans) = Collect(Seq("Fees", "Loans").Select(name => (opt["bundle"].HasValue ? sample / "mods" : project / name / @out) / $"Library.{name}.dll"));
        Value inputs = FromPairs(Seq(host, @base, fees, loans).Select(p => Seq(p, Hash(p.ReadBytes()))));
        Value mods = Seq("--mod", fees, "--mod", loans);

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 120)["stdout"].Trim();

        Value Audit(Value title, Value app, Value args, Value code = default)
        {
            if (code.IsNull) code = 0;
            Value path = work / $"Audit-v{BuildInfo.Version}-{title}.html";
            Value report = ParseJson(Run(Seq([cli, "audit", app, .. args, "--json", "--html", path]), code: code));
            if (opt["reports"].HasValue)
            {
                opt["reports"].MakeDirectory(parents: true, existOk: true);
                using (var output = new NewFile(opt["reports"] / path.Name))
                {
                    output.Write(path.ReadBytes());
                }
            }
            return Seq(report, path.ReadText());
        }

        Value Build(Value name, Value source, Value refs = default)
        {
            if (refs.IsNull) refs = Seq();
            Value folder = work / name;
            folder.MakeDirectory();
            Value items = JoinText(Collect(refs.Select(p => $"<Reference Include=\"{p.Stem}\" HintPath=\"{XmlEscape(AsText(p))}\" Private=\"false\" />")));
            Value csproj = folder / (name + ".csproj");
            csproj.WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n          <PropertyGroup><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>\n            <AssemblyVersion>{BuildInfo.Properties.FindText("PropertyGroup/AssemblyVersion")}</AssemblyVersion>\n          </PropertyGroup>\n          <ItemGroup>{items}</ItemGroup>\n        </Project>");
            (folder / "Source.cs").WriteText(source);
            Run(Seq("build", csproj, "-c", cfg, "--source", folder, "--disable-build-servers", "-m:1"));
            return folder / @out / (name + ".dll");
        }

        Require(Run(Seq(host)) == "remaining=1 fees=0 loans=0 doubled=0", "original");
        foreach (var (path, count, read) in Seq(Seq(fees, 6, 0), Seq(loans, 0, 2)))
        {
            Require(Run(Seq(cli, "run", host, "--mod", path)) == $"remaining=1 fees={count} loans={read} doubled={(2 * read)}",
                "single plugin");
            Value alone = ParseJson(Run(Seq(cli, "plan", host, "--mod", path, "--json")));
            Require(Distinct(alone["Members"].Where(m => m["Unique"].HasValue).Select(m => m["Name"])) == Distinct(Seq("visits", "Count")),
                "unnecessary rename");
        }

        Value expected = "remaining=1 fees=6 loans=2 doubled=4";
        Value text = Run(Seq([cli, "plan", host, .. mods, "--json"]));
        Require(text == Run(Seq(cli, "plan", host, "--mod", loans, "--mod", fees, "--json")), "unstable plan");
        Value plan = ParseJson(text);
        Require((plan["SchemaVersion"] == CheckFreeze.PlanSchema && plan["Hooks"].Length == 2), "schema or hook count");
        Require(Distinct(plan["Interfaces"].Select(c => c["Prefix"])) == Distinct(Seq("Fees_", "Loans_")), "prefix mapping");
        Value original = Collect(plan["Members"].Where(m => m["Shadow"].HasValue));
        Require(
            (Distinct(original.Select(m => m["Name"])) == Distinct(Seq("Copies", "Charge")) &&
                original.All(m => (m["Shadow"]["Depth"] == 1 && m["Shadow"]["DeclaringAssembly"] == "Library.Core" &&
                    m["Shadow"]["Visibility"] == "Protected"))),
            "inherited aliases");
        Value added = Collect(plan["Members"].Where(m => m["Unique"].HasValue));
        Require((AllEqual(added.Length, Distinct(added.Select(m => m["Name"])).Length, 4) &&
                added.All(m => m["Unique"]["MixinConflict"].HasValue)),
            "private collision");
        Value saved = work / "library.json";
        saved.WriteText(text);
        Value compare = Seq("--baseline", saved);
        var (ready, page) = Audit("Library", host, Seq([.. mods, .. compare]));
        Require(
            (ready["Status"] == "Ready" &&
                Seq("Unique.Rename", "prefix=Loans_", "alias=Charge", "Library.Inventory", "Protected").All(label => page.Has(label))),
            "ready audit");
        Require(Run(Seq([cli, "run", host, .. mods, .. compare])) == expected, "runtime result");
        Log("PASS Library single and combined plugins, private helper and counter names, inherited aliases and indexer");

        Value export = work / "standalone";
        Value verify = (opt["verifier"].HasValue ? Seq("--verify-il", opt["verifier"].Resolve()) : Seq());
        Run(Seq([cli, "weave", host, .. mods, .. compare, "--out", export, .. verify]));
        Require(Run(Seq(export / host.Name)) == expected, "standalone");
        Require(ParseJson((export / "astra-plan.json").ReadText()) == plan, "exported plan");
        Require((export / @base.Name).ReadBytes() == @base.ReadBytes(), "base library rewritten");

        // The application calls TryTake, so the base library can rename its protected implementation details.
        Value code = (project / "Core/Inventory.cs").ReadText();
        Value updated = Build("Library.Core", code.Replace("Copies", "Available").Replace("Charge", "Fee"));
        Value entry = updated.Parent / host.Name;
        Copy(host, entry);
        if ((!opt["bundle"].HasValue && (fees.Parent / @base.Name).Exists()))
        {
            Value conflict = ParseJson(Run(Seq([cli, "audit", entry, .. mods, "--json"]), code: 2));
            Require(conflict["Findings"].Any(f => f["Code"] == "AM152"), "stale dependency must block");
        }

        // Deploy only the two plugin DLLs. The original build directories may also contain an old CopyLocal base.
        Value clean = work / "plugins";
        clean.MakeDirectory();
        foreach (var source in Seq(fees, loans))
        {
            Copy(source, clean / source.Name);
        }
        Value cleanMods = Seq("--mod", clean / fees.Name, "--mod", clean / loans.Name);
        Require(Run(Seq([cli, "run", entry, .. cleanMods])) == expected, "same plugin binaries after upgrade");
        (Value changed, page) = Audit("LibraryAlias", entry, Seq([.. cleanMods, .. compare]), code: 3);
        Require(
            (changed["Status"] == "Review" && Total(Collect(changed["Findings"].Select(f => f["Code"] == "AM176"))) == 2 &&
                page.Has("Available") &&
                page.Has("Charge")),
            "missed binding change");
        Require(!Truthy(Run(Seq([cli, "run", entry, .. cleanMods, .. compare]), code: 3)), "executed with stale bindings");
        Log("PASS Library guarded IL export, unchanged base assembly and two AM176 findings after alias migration");

        Value strict = Build(
            "Library.Strict",
            (project / "Loans/LoanTracker.cs").ReadText().Replace("UniqueConflict.Rename", "UniqueConflict.Error"),
            Seq(host, @base, cli.Parent / "Astra.Mixin.dll"));
        Value conflicting = Seq("--mod", fees, "--mod", strict);
        (Value report, page) = Audit("LibraryConflict", host, conflicting, code: 2);
        Value blocked = Collect(report["Findings"].Where(x => x["Code"] == "AM273"));
        Require(
            (report["Status"] == "Blocked" && blocked.Length == 2 && page.Has("AM273") &&
                blocked.All(x => Distinct(x["Participants"].Select(p => p["Id"])) == Distinct(Seq("library.loans", "library.fees")))),
            "missing conflict participants");
        Value dest = work / "blocked";
        Run(Seq([cli, "weave", host, .. conflicting, "--out", dest]), code: 2);
        Require((!dest.Exists() && !Truthy(Collect(work.Glob("*.stage-*")))), "partial output");
        Require(inputs.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "input modified");
        Log("PASS Unique.Error rejects both conflicts before writing output, with both participants in the audit");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var tmp = new Workspace(prefix: "astra-library-"))
        {
            Check(parser.Parse(argv), FilePath(tmp));
        }
        return 0;
    }
}
