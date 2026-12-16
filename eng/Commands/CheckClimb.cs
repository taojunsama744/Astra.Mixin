namespace Astra.Build;

internal static class CheckClimb
{
    internal const string Description = "Exercise method, constructor and array composition using two independent plugin DLLs.";

    internal static void Check(Value opt, Value work)
    {
        Value output = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll";

        Value Sample(Value name)
        {
            Value folder = default;
            if (opt["bundle"].HasValue)
            {
                folder = Root / "demo/climb";
                if (name != "App")
                {
                    folder /= "mods";
                }
            }
            else
            {
                folder = Root / "samples/Climb" / name / output;
            }
            return folder / $"Climb.{name}.dll";
        }

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 90);

        var (app, bonus, @event) = Collect(Seq("App", "Bonus", "Event").Select(Sample));
        Value files = FromPairs(Seq(app, bonus, @event).Select(p => Seq(p, Hash(p.ReadBytes()))));
        Value both = Seq("--mod", bonus, "--mod", @event);
        Value reverse = Seq("--mod", @event, "--mod", bonus);
        Value baseline = work / "baseline.json";
        Value guard = Seq("--baseline", baseline);
        Value raw = Run(Seq([cli, "plan", app, .. both, "--json"]))["stdout"];
        baseline.WriteText(raw);
        Value plan = ParseJson(raw);
        Require(plan == ParseJson(Run(Seq([cli, "plan", app, .. reverse, "--json"]))["stdout"]), "nondeterministic order");

        // Straight-line sample. Compare sites by original offset, retaining plan order at each site.
        Value hooks = Collect(plan["Hooks"].OrderBy(h => h["Offsets"][0]));
        Require(
            (plan["SchemaVersion"] == CheckFreeze.PlanSchema &&
                Collect(hooks.Select(h => h["Point"])) == Seq("WrapMethod", "WrapMethod", "ModifyArgs", "ModifyArray", "ModifyArray")),
            "wrong hook order");
        Require(Collect(hooks.Slice(Nil, 2).Select(h => h["Id"])) == Seq("climb.event", "climb.bonus"), "wrong nesting");
        Require(Collect(hooks.Slice(2, Nil).Select(h => h["Operation"])) == Seq("NewObject", "ArrayWrite", "ArrayRead"),
            "wrong operation");
        Require((Truthy(hooks[3]["ArrayContext"]) && !Truthy(hooks[4]["ArrayContext"]) &&
                hooks[3]["ArrayType"].EndsWith("System.Int32[]")),
            "array type or context");
        Value view = ParseJson(Run(Seq(cli, "locals", app, "Climb.ScoreCard::Record", "--json"))["stdout"]).Single();
        Require(Collect(view["Sites"].Where(s => Truthy(Val(Fallback(s["ArrayType"], "")).EndsWith("System.Int32[]")))).Length == 2,
            "local inspection lacks array types");
        Value instructions = FromPairs(view["Sites"].Select(site => Seq(site["Offset"], site["Instruction"])));
        foreach (var (h, op) in Pairs(hooks.Slice(2, Nil), Seq("newobj", "stelem.i4", "ldelem.i4")))
        {
            Require(instructions[h["Offsets"][0]].StartsWith(op), $"wrong opcode for {op}");
        }
        Value text = Run(Seq([cli, "plan", app, .. both]))["stdout"];
        Require(Seq("NewObject", "ArrayWrite", "ArrayRead", "WrapMethod").All(s => text.Has(s)), "plain text plan");

        Value Audit(Value label, Value mods, Value code)
        {
            Value report = work / $"Audit-v{BuildInfo.Version}-Climb{label}.html";
            Value p = Run(Seq([cli, "audit", app, .. mods, .. guard, "--json", "--html", report]), code: code);
            Value result = ParseJson(p["stdout"]);
            Require(result["Status"] == (code == 0 ? "Ready" : "Review"), "status");
            Value html = report.ReadText();
            Require((html.Has("WrapMethod") && result["Findings"].All(f => html.Has(f["Code"]))), "audit details");
            if (code == 0)
            {
                Require(Seq("NewObject", "ArrayRead", "ArrayWrite", "array, index, value").All(s => html.Has(s)),
                    "missing operations in HTML");
                Require(html.Has("System.Int32&amp;"), "unescaped signature");
            }
            if (opt["reports"].HasValue)
            {
                opt["reports"].MakeDirectory(parents: true, existOk: true);
                using (var dest = new NewFile(opt["reports"] / report.Name))
                {
                    dest.Write(report.ReadBytes());
                }
            }
            return result;
        }

        Value ready = Audit("", reverse, 0);
        Require((ready["Sites"].Length == 4 && !ready["Findings"].HasValue), "audit site count");
        Require(Collect(ready["Sites"][0]["Chain"].Select(h => h["Id"])) == Seq("climb.event", "climb.bonus"), "wrapper order");
        foreach (var (options, saved, shown) in Seq(
            Seq(Seq(), 15, 15), Seq(Seq("--mod", bonus), 24, 29), Seq(Seq("--mod", @event), 16, 32),
            Seq(Seq([.. both, .. guard]), 25, 55)))
        {
            Value expected = $"gems=5 saved={saved} shown={shown} rounds=1";
            Require(Run(Seq([cli, "run", app, .. options]))["stdout"].Trim() == expected, expected);
        }
        Value skip = "gems=0 saved=0 shown=0 rounds=0";
        Require(Run(Seq([cli, "run", app, .. both, .. guard, "--", "0"]))["stdout"].Trim() == skip, "outer guard");
        Require(Run(Seq(app))["stdout"].Trim() == "gems=5 saved=15 shown=15 rounds=1", "clean run");
        Log("PASS Climb clean/bonus/event/both, score 15/29/32/55 and short circuit");
        Value review = Audit("Change", Seq("--mod", bonus), 3);
        Require(review["Findings"].Any(f => f["Code"] == "AM163"), "missing method removal");
        Require(!Truthy(Run(Seq([cli, "run", app, "--mod", bonus, .. guard]), code: 3)["stdout"]), "unguarded run");
        Value blocked = work / "blocked";
        Run(Seq([cli, "weave", app, "--mod", bonus, .. guard, "--out", blocked]), code: 3);
        Require(!blocked.Exists(), "partial output");
        Value invalid = work / "invalid.json";
        Value bad = ParseJson(raw);
        Collect(bad["Hooks"].Where(h => h["Operation"] == "ArrayWrite")).First().Set("Operation", "ArrayRead");
        invalid.WriteText(Json(bad));
        Require(Run(Seq([cli, "run", app, .. both, "--baseline", invalid]), code: 2)["stderr"].Has("AM160"), "forged read");
        Value dest = work / "exported climb";
        Run(Seq([cli, "weave", app, .. reverse, .. guard, "--out", dest]));
        Require(ParseJson((dest / "astra-plan.json").ReadText()) == plan, "exported plan");
        Require(Run(Seq(dest / app.Name))["stdout"].Trim() == "gems=5 saved=25 shown=55 rounds=1", "standalone");
        Require(Run(Seq(dest / app.Name, "0"))["stdout"].Trim() == skip, "standalone guard");
        Require(files.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "modified inputs");
        if (opt["verifier"].HasValue)
        {
            Value line = Collect(Reversed(Run(Seq("--list-runtimes"))["stdout"].Lines()).Where(s => s.StartsWith("Microsoft.NETCore.App 11."))).First();
            var (_, version, location) = line.Split(" ", 2);
            Value fx = FilePath(location.Trim("[]")) / version;
            Execute(
                Seq(
                    opt["verifier"].Resolve(), "-s", "System.Private.CoreLib", "-r", fx / "*.dll", "-r", dest / "*.dll",
                    dest / app.Name, dest / bonus.Name, dest / @event.Name, "-c", "--statistics"),
                check: true, timeout: 90);
        }
        Log("PASS Climb reproducible plan, original offsets, removal review and independent export");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var folder = new Workspace(prefix: "astra-climb-"))
        {
            Check(parser.Parse(argv), FilePath(folder));
        }
        return 0;
    }
}
