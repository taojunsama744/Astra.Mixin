namespace Astra.Build;

internal static class CheckCapture
{
    internal const string Description = "Check PrintLab local inspection, batch edits, control flow and upgrade guards.";

    internal static void Check(Value opt, Value work)
    {
        Value output = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll";

        Value Sample(Value name)
        {
            if (opt["bundle"].HasValue)
            {
                return Root / "demo/printlab" / (name == "Offer" ? "mods" : name.Lower());
            }
            return Root / "samples/PrintLab" / name / output;
        }

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 90);

        Value mod = Sample("Offer") / "PrintLab.Offer.dll";
        Value hosts = FromPairs(Seq("App", "Changed", "Partial").Select(name => Seq(name, Sample(name) / "PrintLab.App.dll")));
        Value originals = FromPairs(Seq([mod, .. hosts.Values()]).Select(f => Seq(f, Hash(f.ReadBytes()))));
        Value options = Seq("--mod", mod);
        Value selector = "PrintLab.PrintDesk::Quote";

        Value Audit(Value name, Value code = default, Value guard = default)
        {
            if (code.IsNull) code = 0;
            if (guard.IsNull) guard = Seq();
            Value page = work / $"Audit-v{BuildInfo.Version}-PrintLab{name}.html";
            Value p = Run(Seq([cli, "audit", hosts[name], .. options, .. guard, "--json", "--html", page]), code: code);
            Value data = ParseJson(p["stdout"]);
            Require(data["Status"] == Map((0, "Ready"), (2, "Blocked"), (3, "Review"))[code], "wrong audit status");
            Value html = page.ReadText();
            Require(data["Findings"].All(f => html.Has(f["Code"])), "missing diagnostic");
            if (code != 2)
            {
                Require(Seq("LocalCapture V_0", "ref arg 1", "ModifyArgs").All(key => html.Has(key)), "missing bindings");
                Require((html.Has("System.Int32&amp;") && !html.Has("System.Int32&,")), "unescaped ref signature");
            }
            if (opt["reports"].HasValue)
            {
                opt["reports"].MakeDirectory(parents: true, existOk: true);
                using (var dest = new NewFile(opt["reports"] / page.Name))
                {
                    dest.Write(page.ReadBytes());
                }
            }
            return data;
        }

        foreach (var (name, host) in hosts.Items())
        {
            Require(Run(Seq(host))["stdout"].Trim() == "copies=8 rate=6 total=48 calls=1", "clean price");
            Value view = ParseJson(Run(Seq(cli, "locals", host, selector, "--json"))["stdout"]).Single();
            Value credit = view["Locals"][0];
            Require((credit["Index"] == 0 && credit["Type"].EndsWith("System.Int32") && credit["Stores"].HasValue &&
                    credit["Supported"].HasValue),
                "credit slot");
            Value call = Collect(view["Sites"].Where(s => s["Instruction"].Has("::Charge("))).Single();
            Require((call["Assigned"].Has(0)) == (name != "Partial"), "definite assignment at Charge");
            Require(Run(Seq(cli, "locals", host, selector))["stdout"].Has($"IL_{call["Offset"]:X4}"), "text slot view");
            if (name == "Partial")
            {
                continue;
            }
            Value text = Run(Seq([cli, "plan", host, .. options]))["stdout"];
            Require((text.Has("LocalCapture V_0") && text.Has("ref arg 1")), "text bindings");
            Value plan = ParseJson(Run(Seq([cli, "plan", host, .. options, "--json"]))["stdout"]);
            Require(plan["SchemaVersion"] == CheckFreeze.PlanSchema, "wrong schema");
            var (batch, end) = plan["Hooks"];
            Require(
                (batch["Point"] == "ModifyArgs" && batch["Offsets"] == Seq(call["Offset"]) &&
                    batch["ModifiedArguments"] == Seq(credit["Type"], credit["Type"])),
                "batch signature");
            Require((end["Point"] == "Return" &&
                    AllEqual(batch["CapturedLocals"], end["CapturedLocals"], Seq(Map(("Index", 0), ("Type", credit["Type"]))))),
                "captures");
            Value path = work / $"{name}.json";
            path.WriteText(Json(plan));
            Value guard = Seq("--baseline", path);
            if (name == "App")
            {
                Value ready = Audit(name, guard: guard);
                Require(ready["Sites"][0]["Chain"][0]["ModifiedArguments"] == batch["ModifiedArguments"], "audit vs plan");
            }
            Value credits = (name == "App" ? 2 : 4);
            Value total = ((8 - credits) * 5);
            Value expected = Seq($"requested=8 credits={credits} due={total}", $"copies={(8 - credits)} rate=5 total={total} calls=1");
            Require(Run(Seq([cli, "run", host, .. options, .. guard]))["stdout"].Lines() == expected, "guarded result");
            Value dest = work / ("export " + name);
            Run(Seq([cli, "weave", host, .. options, .. guard, "--out", dest]));
            Require(ParseJson((dest / "astra-plan.json").ReadText()) == plan, "exported plan");
            Require(Run(Seq(dest / host.Name))["stdout"].Lines() == expected, "standalone result");
            Require(Run(Seq(cli, "locals", dest / host.Name, selector), code: 2)["stderr"].Has("AM105"), "woven input");
            if (opt["verifier"].HasValue)
            {
                Value line = Collect(Reversed(Run(Seq("--list-runtimes"))["stdout"].Lines()).Where(s => s.StartsWith("Microsoft.NETCore.App 11."))).First();
                var (_, version, location) = line.Split(" ", 2);
                Value fx = FilePath(location.Trim("[]")) / version;
                Execute(
                    Seq(
                        opt["verifier"].Resolve(), "-s", "System.Private.CoreLib", "-r", fx / "*.dll", "-r",
                        dest / "*.dll", dest / host.Name, dest / mod.Name, "-c", "--statistics"),
                    check: true, timeout: 90);
            }
            Log($"PASS {name} captured V_0={credits}, batch edited both inputs, charged once for {total}");
        }

        Value baseline = Seq("--baseline", work / "App.json");
        foreach (var (name, code, guard, error) in Seq(Seq("Changed", 3, baseline, "AM165"), Seq("Partial", 2, Seq(), "AM213")))
        {
            Value report = Audit(name, code, guard);
            Require(report["Findings"].Any(f => f["Code"] == error), ("missing " + error));
            if (name == "Changed")
            {
                Require(report["Findings"].Any(f => (f["Code"] == "AM165" && f["Before"].Has("ldc.i4.4") && f["After"].Has("ldc.i4.2"))),
                    "missing actual credit expressions");
            }
            Value stopped = Run(Seq([cli, "run", hosts[name], .. options, .. guard]), code: code);
            Require((!stopped["stdout"].HasValue && stopped["stderr"].Has(error)), "host executed despite block");
            Value dest = work / ("blocked " + name);
            Run(Seq([cli, "weave", hosts[name], .. options, .. guard, "--out", dest]), code: code);
            Require(!dest.Exists(), "blocked export created output");
        }
        Value invalid = ParseJson((work / "App.json").ReadText());
        invalid["Hooks"][0]["CapturedLocals"][0].Set("Index", 999);
        Value forged = work / "invalid.json";
        forged.WriteText(Json(invalid));
        Value checkPlan = Run(Seq([cli, "audit", hosts["App"], .. options, "--baseline", forged, "--json"]), code: 2);
        Require(ParseJson(checkPlan["stdout"])["Findings"][0]["Code"] == "AM160", "invalid capture was accepted");
        Require(originals.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "changed input");
        Log("PASS producer review, unassigned path, invalid capture plan, original inputs and atomic failure");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var folder = new Workspace(prefix: "astra-printlab-"))
        {
            Check(parser.Parse(argv), FilePath(folder));
        }
        return 0;
    }
}
