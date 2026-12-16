namespace Astra.Build;

internal static class CheckLifecycle
{
    internal const string Description = "Run the Notebook constructor demo and check upgrades, exports and the saved plan.";

    internal static void Check(Value opt, Value work)
    {
        Value output = FilePath("bin") / opt["configuration"] / "net11.0";
        Value sample = Root / "samples/Notebook";
        Value demo = Root / "demo/notebook";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll";
        Value host = (opt["bundle"].HasValue ? demo : sample / "App" / output) / "Notebook.App.dll";
        Value journal = (opt["bundle"].HasValue ? demo / "mods" : sample / "Journal" / output) / "Notebook.Journal.dll";
        Value originals = FromPairs(Seq(host, journal).Select(path => Seq(path, Hash(path.ReadBytes()))));

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 90)["stdout"].Trim();

        Value mod = Seq("--mod", journal);
        Value expected = "Journal ready at 100\nA=draft(moon)#101[draft>auto>sky>moon] B=travel(river)#102[travel>river]";
        Require(Run(Seq(host)) == "A=draft(moon) B=travel(river)", "clean notebook");
        Value text = Run(Seq([cli, "plan", host, .. mod]));
        Require((text.Has("[Delegating]") && text.Has("clears BeforeFieldInit") && text.Occurrences("[Initializer]") == 3),
            "incomplete text plan");
        Value source = Run(Seq([cli, "plan", host, .. mod, "--json"]));
        Value plan = ParseJson(source);
        Require((plan["SchemaVersion"] == CheckFreeze.PlanSchema && plan["Hooks"].Length == 5), "schema or hooks");
        Value ctors = FromPairs(plan["Constructors"].Select(c => Seq(c["Kind"], c)));
        Require((plan["Constructors"].Length == 3 && ctors["Static"]["Synthesized"].HasValue &&
                ctors["Static"]["BeforeFieldInit"].HasValue),
            "missing static constructor");
        Require((ctors["Delegating"]["Calls"] == ctors["Root"]["Method"] && !ctors["Delegating"]["Initializers"].HasValue),
            "wrong chain");
        Require(Collect(ctors["Root"]["Initializers"].Select(item => item["Field"].Split("::")[-1])) == Seq("number", "history"),
            "instance field order");
        Require(Total(Collect(plan["Members"].Select(m => (m["IsReadOnly"].HasValue && m["HasInitializer"].HasValue)))) == 2,
            "readonly field flags");
        Value saved = work / "saved.json";
        saved.WriteText(source);
        Value baseline = Seq("--baseline", saved);
        Require(Run(Seq([cli, "run", host, .. mod, .. baseline])) == expected, "constructor execution");
        Log("PASS Notebook type initialization, delegated and direct creation, isolated history and sequential IDs");

        Value Audit(Value target, Value suffix, Value code)
        {
            Value report = work / $"Audit-v{BuildInfo.Version}-{suffix}.html";
            Value reply = ParseJson(Run(Seq([cli, "audit", target, .. mod, .. baseline, "--json", "--html", report]), code: code));
            Value page = report.ReadText();
            Require(
                (page.Has("构造链与字段初始化") && page.Has("新建静态构造器") && page.Has("BeforeFieldInit") &&
                    page.Replace((Character(96) + "1"), "").Has("List&lt;System.String&gt;")),
                "HTML constructor plan");
            if (opt["reports"].HasValue)
            {
                opt["reports"].MakeDirectory(parents: true, existOk: true);
                using (var dest = new NewFile(opt["reports"] / report.Name))
                {
                    dest.Write(report.ReadBytes());
                }
            }
            return reply;
        }

        Value clean = Audit(host, "Notebook", 0);
        Require((clean["Status"] == "Ready" && clean["Constructors"] == plan["Constructors"]), "plan vs audit");
        Value stale = work / "stale.json";
        stale.WriteText(Json(Merge(plan, Map(("SchemaVersion", 3)))));
        Value blocked = ParseJson(Run(Seq([cli, "audit", host, .. mod, "--baseline", stale, "--json"]), code: 2));
        Require(blocked["Findings"][0]["Code"] == "AM160", "stale schema accepted");

        // Keep the same public constructors. Remove only the delegation to Note(string).
        Value revised = work / "changed";
        revised.MakeDirectory();
        Value original = (sample / "App/Program.cs").ReadText();
        (revised / "Program.cs").WriteText(original.Replace("Note() : this(\"draft\") { }", "Note() => Title = \"draft\";"));
        (revised / "Notebook.App.csproj").WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n      <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework>\n        <Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings>\n        <AssemblyVersion>{BuildInfo.Properties.FindText("PropertyGroup/AssemblyVersion")}</AssemblyVersion>\n      </PropertyGroup></Project>");
        Run(Seq("build", revised, "--disable-build-servers", "-m:1", "--source", work, "-c", opt["configuration"]));
        Value changed = revised / output / host.Name;
        Value review = Audit(changed, "ConstructorChange", 3);
        Require(
            (review["Status"] == "Review" &&
                review["Findings"].Any(f => (f["Code"] == "AM193" && f["Before"].Has("Delegating") && f["After"].Has("Root")))),
            "missing chain drift");
        Require(Run(Seq([cli, "run", changed, .. mod, .. baseline]), code: 3) == "", "executed despite review");
        Run(Seq([cli, "weave", changed, .. mod, .. baseline, "--out", "blocked"]), code: 3);
        Require(!(work / "blocked").Exists(), "export despite review");
        Require(Run(Seq([cli, "run", changed, .. mod])) == expected.Replace("[draft>auto", "[auto"), "updated chain semantics");
        Log("PASS schema guard, HTML report and AM193 review when Note() stops delegating to Note(string)");

        Value dest = work / "woven";
        Run(Seq([cli, "weave", host, .. mod, .. baseline, "--out", dest]));
        Require(ParseJson((dest / "astra-plan.json").ReadText()) == plan, "export vs plan");
        Require(Run(Seq(dest / host.Name)) == expected, "exported application");
        if (opt["verifier"].HasValue)
        {
            Value line = Collect(Reversed(Run(Seq("--list-runtimes")).Lines()).Where(s => s.StartsWith("Microsoft.NETCore.App 11."))).First();
            var (_, version, location) = line.Split(" ", 2);
            Value fx = FilePath(location.Trim("[]")) / version;
            Execute(
                Seq(
                    opt["verifier"].Resolve(), "-s", "System.Private.CoreLib", "-r", fx / "*.dll", "-r", dest / "*.dll",
                    dest / host.Name, dest / journal.Name, "-c", "--statistics"),
                check: true, timeout: 90);
        }
        Value standalone = work / "no journal dll";
        standalone.MakeDirectory();
        foreach (var name in Seq(host.Name, (host.Stem + ".runtimeconfig.json"), "Astra.Mixin.dll"))
        {
            Copy(dest / name, standalone / name);
        }
        Require(Run(Seq(standalone / host.Name)) == expected, "retained reference to the template");
        Require(originals.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "changed input");
        Log("PASS standalone Notebook runs without template DLL, original inputs unchanged");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var folder = new Workspace(prefix: "astra-notebook-"))
        {
            Check(parser.Parse(argv), FilePath(folder));
        }
        return 0;
    }
}
