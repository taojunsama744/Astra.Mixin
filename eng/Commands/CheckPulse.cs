namespace Astra.Build;

internal static class CheckPulse
{
    internal const string Description = "Verify 16 Pulse configurations, exclusive ownership and pre-publication IL verification.";

    internal static readonly Value MODS = Seq("Guard", "Scale", "Tariff", "Stats");

    internal static Value Expected(Value selection)
    {
        Value units = Seq(0, 0);
        Value quotes = Seq();
        Value accepted = 0;
        foreach (var (channel, reading) in Seq(Seq(0, 3), Seq(1, 12), Seq(0, -2), Seq(1, 5)))
        {
            var ticks = reading;
            if (selection.Has("Guard"))
            {
                if (ticks < 0)
                {
                    quotes.Add(-1);
                    continue;
                }
                ticks = Min(10, ticks);
            }
            units.Set(channel, units[channel] + (ticks * (selection.Has("Scale") ? 2 : 1)));
            accepted += 1;
            Value price = (selection.Has("Tariff") ? Seq(2, 3)[channel] : 1);
            quotes.Add((units[channel] * price));
        }
        Value line = $"readings={Val(",").Join(Collect(quotes.Select(AsText)))} units={units[0]},{units[1]} accepted={accepted}";
        if (selection.Has("Stats"))
        {
            line += $" attempts=4 skipped={(4 - accepted)}";
        }
        return line;
    }

    internal static void Check(Value opt, Value work)
    {
        Value output = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll";

        Value Sample(Value project)
        {
            Value folder = default;
            if (opt["bundle"].HasValue)
            {
                Value part = Map(("App", ""), ("Fixed", "conflict")).Get(project, "mods");
                folder = Root / "demo/pulse" / part;
            }
            else
            {
                folder = Root / "samples/Pulse" / project / output;
            }
            return folder / $"Pulse.{project}.dll";
        }

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 120);

        Value Selection(Value names)
        {
            return Collect(names.SelectMany(name => Seq("--mod", Sample(name))));
        }

        void Unchanged(Value destination)
        {
            Require((!destination.Exists() && !Truthy(Collect(work.Glob((destination.Name + ".stage-*"))))), "partial output");
        }

        Value app = Sample("App");
        Value Audit(Value name, Value plugins, Value code, Value extra)
        {
            Value report = work / $"Audit-v{BuildInfo.Version}-{name}.html";
            Value result = ParseJson(Run(Seq([cli, "audit", app, .. plugins, .. extra, "--json", "--html", report]), code: code)["stdout"]);
            Value page = report.ReadText();
            if (opt["reports"].HasValue)
            {
                opt["reports"].MakeDirectory(parents: true, existOk: true);
                using (var stream = new NewFile(opt["reports"] / report.Name))
                {
                    stream.Write(report.ReadBytes());
                }
            }
            return Seq(result, page);
        }

        Value originals = FromPairs(Collect(Seq(["App", .. MODS, "Fixed"]).Select(Sample)).Select(@file => Seq(@file, Hash(@file.ReadBytes()))));
        Require(Run(Seq(app))["stdout"].Trim() == Expected(Seq()), "unmodified input");
        foreach (var count in Range((MODS.Length + 1)))
        {
            foreach (var names in Combinations(MODS, count))
            {
                Value actual = Run(Seq([cli, "run", app, .. Selection(names)]))["stdout"].Trim();
                Require(actual == Expected(names), $"Unexpected reading for {names}: {actual}");
            }
        }
        Log("PASS Pulse all 16 independent combinations including invalid readings and two channels");

        var (mods, reverse) = Seq(Selection(MODS), Selection(Reversed(MODS)));
        Value text = Run(Seq([cli, "plan", app, .. mods, "--json"]))["stdout"];
        Require(text == Run(Seq([cli, "plan", app, .. reverse, "--json"]))["stdout"], "input order changed plan");
        Value plan = ParseJson(text);
        Require((plan["SchemaVersion"] == CheckFreeze.PlanSchema && plan["Hooks"].Length == 5), "unexpected plan");
        Require(Total(Collect(plan["Hooks"].Select(h => h["Handler"].Has("Astra.Mixin.CallbackRef")))) == 2, "callback type erased");
        Value baseline = work / "pulse.json";
        baseline.WriteText(text);
        Value guard = Seq("--baseline", baseline);
        var (ready, page) = Audit("Pulse", reverse, 0, guard);
        Require((ready["Status"] == "Ready" && ready["ComparedToBaseline"].HasValue && !ready["Findings"].HasValue && Seq("CallbackRef", "CallbackInfo", "WrapMethod", "WrapOperation").All(s => page.Has(s))), "ready audit");
        Value blocked = Selection(Seq([.. MODS, "Fixed"]));
        (Value conflict, page) = Audit("PulseConflict", blocked, 2, guard);
        Value finding = conflict["Findings"].Single();
        Require((finding["Code"] == "AM184" && finding["Resolution"].Has("WrapMethod") && Distinct(finding["Participants"].Select(p => p["Role"])) == Distinct(Seq("Overwrite", "WrapMethod", "Head", "WrapOperation", "Return")) && finding["Participants"].Length == 5 && page.Has("冲突参与方") && page.Has("处理建议")), "missing method owners or compatible hooks incorrectly listed");
        Value again = Run(Seq([cli, "audit", app, .. Selection(Reversed(Seq([.. MODS, "Fixed"]))), .. guard, "--json"]), code: 2);
        Require(conflict == ParseJson(again["stdout"]), "input order changed conflict report");
        Value plain = Run(Seq([cli, "audit", app, .. blocked]), code: 2);
        Require((plain["stdout"].Has("Fix: ") && plain["stdout"].Has("[Overwrite] Pulse.Fixed")), "repair hint missing");
        Require(!Truthy(Run(Seq([cli, "run", app, .. blocked]), code: 2)["stdout"]), "host ran despite conflict");
        Value bad = work / "blocked";
        Run(Seq([cli, "weave", app, .. blocked, "--out", bad, "--verify-il", "missing-tool"]), code: 2);
        Unchanged(bad);
        Run(Seq([cli, "weave", app, .. Selection(Seq("Guard", "Scale")), .. guard, "--out", bad, "--verify-il", "missing-tool"]), code: 3);
        Unchanged(bad);
        Log("PASS Pulse stable five-party conflict and baseline review before verification or execution");

        Require(Run(Seq([cli, "weave", app, .. mods, "--out", bad, "--verify-il", "missing-tool"]), code: 1)["stderr"].Has("ILVerify"), "missing tool not diagnosed");
        Unchanged(bad);
        Run(Seq(cli, "plan", app, "--verify-il", "missing-tool"), code: 1);
        Value verifier = (opt["verifier"].HasValue ? Seq("--verify-il", opt["verifier"].Resolve()) : Seq());
        Value export = work / "仪表 独立副本";
        Value success = Run(Seq([cli, "weave", app, .. reverse, .. guard, "--out", export, .. verifier]));
        if (verifier.HasValue)
        {
            Require((Seq([app, .. Collect(MODS.Select(Sample))]).All(name => success["stdout"].Has(AsText(name.Name))) && success["stdout"].Has("Astra.Mixin.dll")), "not every staged DLL was verified");
            Log("PASS ILVerify checked every staged DLL in the Unicode output directory");

            // A legitimate C# stack allocation uses localloc, rejected by .NET 11 ILVerify.
            // This tests the actual verifier failure path without loading the example assembly.
            Value fixture = work / "scratch";
            fixture.MakeDirectory();
            Value project = fixture / "Scratch.csproj";
            project.WriteText("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
            (fixture / "Scratch.cs").WriteText("\n            public class Scratch {\n                public static int Length(int n) {\n                    System.Span<int> buffer = stackalloc int[n & 15];\n                    return buffer.Length;\n                }\n            }\n        ");
            Run(Seq("build", project, "-c", "Release", "--source", fixture, "--disable-build-servers", "-m:1"));
            Value scratch = fixture / "bin/Release/net11.0/Scratch.dll";
            Value rejected = Run(Seq([cli, "weave", scratch, .. verifier, "--out", bad]), code: 2);
            Require((rejected["stderr"].Has("AM230") && ((rejected["stdout"] + rejected["stderr"])).Has("Scratch::Length")), "expected a verifier error and a nonzero exit code");
            Unchanged(bad);
            Log("PASS actual ILVerify rejection reports AM230, retaining no staging or destination folder");
        }

        Require(ParseJson((export / "astra-plan.json").ReadText()) == plan, "unexpected export plan");
        Require(Run(Seq(export / app.Name))["stdout"].Trim() == Expected(MODS), "standalone behavior");
        Value saved = FromPairs(export.Entries().Select(p => Seq(p, Hash(p.ReadBytes()))));
        Run(Seq([cli, "weave", app, .. mods, "--out", export, "--verify-il", "missing-tool"]), code: 1);
        Require(((saved | originals)).Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "modified published output or original");
        Log("PASS missing verifier, independent launch, manifest and no overwrite");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var temp = new Workspace(prefix: "astra-pulse-"))
        {
            Check(parser.Parse(argv), FilePath(temp));
        }
        return 0;
    }
}
