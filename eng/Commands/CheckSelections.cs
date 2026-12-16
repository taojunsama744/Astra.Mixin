namespace Astra.Build;

internal static class CheckSelections
{
    internal const string Description = "Run one Transit.Pass binary against all four Transit.App variants.";

    internal static void Check(Value opt, Value work)
    {
        Value output = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll";

        Value Sample(Value name)
        {
            if (opt["bundle"].HasValue)
            {
                return Root / "demo/transit" / (name == "Pass" ? "mods" : name.Lower());
            }
            return Root / "samples/Transit" / name / output;
        }

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 90);

        Value mod = Sample("Pass") / "Transit.Pass.dll";
        Value hosts = FromPairs(Seq("App", "Renamed", "Both", "Missing").Select(name => Seq(name, Sample(name) / "Transit.App.dll")));
        Value originals = FromPairs(Seq([mod, .. hosts.Values()]).Select(f => Seq(f, Hash(f.ReadBytes()))));
        Value options = Seq("--mod", mod);

        Value Audit(Value name, Value label, Value code = default, Value baseline = default)
        {
            if (code.IsNull) code = 0;
            if (baseline.IsNull) baseline = Seq();
            Value report = work / $"Audit-v{BuildInfo.Version}-{label}.html";
            Value p = Run(Seq([cli, "audit", hosts[name], .. options, .. baseline, "--json", "--html", report]), code: code);
            Value data = ParseJson(p["stdout"]);
            Require(data["Status"] == Map((0, "Ready"), (2, "Blocked"), (3, "Review"))[code], "wrong audit status");
            Value page = report.ReadText();
            Require((page.Has("注入组") && page.Has("目标选择") && page.Has("transit.pass")), "missing selection HTML");
            Require(data["Findings"].All(f => page.Has(f["Code"])), "lost diagnostic");
            if (opt["reports"].HasValue)
            {
                opt["reports"].MakeDirectory(parents: true, existOk: true);
                using (var dest = new NewFile(opt["reports"] / report.Name))
                {
                    dest.Write(report.ReadBytes());
                }
            }
            return data;
        }

        foreach (var (name, active, raw, total, count) in Seq(Seq("App", "Quote", 25, 18, 2), Seq("Renamed", "Fare", 30, 22, 3)))
        {
            Value host = hosts[name];
            Require(Run(Seq(host))["stdout"].Trim() == $"total={raw}", "unmodified Transit");
            Value text = Run(Seq([cli, "plan", host, .. options]))["stdout"];
            Require((text.Has("[Group]") && text.Has("[skipped]") && text.Has("1/2")), "plain-text plan");
            Value source = Run(Seq([cli, "plan", host, .. options, "--json"]))["stdout"];
            Value path = work / $"{name}.json";
            path.WriteText(source);
            Value currentBaseline = Seq("--baseline", path);
            Value plan = ParseJson(source);
            Require((plan["SchemaVersion"] == CheckFreeze.PlanSchema && plan["Hooks"].Length == 2 &&
                    plan["Selections"].Length == 3),
                "grouped plan");
            Value group = plan["Groups"].Single();
            Require((AllEqual(group["Min"], group["Max"], group["Matched"], 1) && group["Total"] == 2), "group bounds");
            Value rows = Collect(plan["Selections"].Where(r => r["Group"] == "price"));
            Require(
                (Collect(rows.Where(r => r["Selected"].HasValue).Select(r => r["Method"])) == Seq(active) &&
                    Total(Collect(rows.Select(r => r["Target"].IsNull))) == 1),
                "overload filters or active target");
            Value site = Collect(plan["Selections"].Where(r => r["Method"] == "Batch")).Single();
            Require((site["Candidates"] == count && site["Selected"] == 1 && site["Ordinal"] == 1), "count vs ordinal");
            Value reply = Audit(name, ("Transit" + name), baseline: currentBaseline);
            Require((reply["Selections"] == plan["Selections"] && reply["Groups"] == plan["Groups"]), "plan vs audit");
            Require(Collect(reply["Findings"].Select(f => f["Code"])) == (count == 3 ? Seq("AM197") : Seq()), "Expect behavior");
            Value p = Run(Seq([cli, "run", host, .. options, .. currentBaseline]));
            Require((p["stdout"].Trim() == $"total={total}" && (p["stderr"].Has("AM197")) == (count == 3)), "guarded launch");
            Value dest = work / ("export " + name);
            Run(Seq([cli, "weave", host, .. options, .. currentBaseline, "--out", dest]));
            Require(ParseJson((dest / "astra-plan.json").ReadText()) == plan, "exported plan");
            Require(Run(Seq(dest / host.Name))["stdout"].Trim() == $"total={total}", "standalone result");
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
            Log($"PASS {name}: {active}(int), {count} candidates, one selected site, result {total}");
        }

        Value baseline = Seq("--baseline", work / "App.json");
        Value review = Audit("Renamed", "TransitChange", 3, baseline);
        Require(review["Findings"].Any(d => (d["Code"] == "AM198" && d["Before"].Has("Quote"))), "missed fallback");
        foreach (var (name, hits) in Seq(Seq("Both", 2), Seq("Missing", 0)))
        {
            Value report = Audit(name, ("Transit" + name), 2);
            Require((report["Groups"][0]["Matched"] == hits && report["Findings"].Any(d => d["Code"] == "AM196")),
                "invalid group was not blocked");
            Run(Seq([cli, "plan", hosts[name], .. options]), code: 2);
        }
        foreach (var (name, code, guard, error) in Seq(Seq("Renamed", 3, baseline, "AM198"), Seq("Both", 2, Seq(), "AM196"), Seq("Missing", 2, Seq(), "AM196")))
        {
            Value stopped = Run(Seq([cli, "run", hosts[name], .. options, .. guard]), code: code);
            Require((!stopped["stdout"].HasValue && stopped["stderr"].Has(error)), "host executed despite block");
            Value dest = work / ("blocked " + name);
            Run(Seq([cli, "weave", hosts[name], .. options, .. guard, "--out", dest]), code: code);
            Require(!dest.Exists(), "blocked export created output");
        }
        Value invalid = ParseJson((work / "App.json").ReadText());
        invalid["Groups"][0].Set("Matched", 0);
        Value forged = work / "invalid.json";
        forged.WriteText(Json(invalid));
        Value checkPlan = Run(Seq([cli, "audit", hosts["App"], .. options, "--baseline", forged, "--json"]), code: 2);
        Require(ParseJson(checkPlan["stdout"])["Findings"][0]["Code"] == "AM160", "inconsistent group accepted");
        Require(originals.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "changed input");
        Log("PASS changed candidate review, group underflow and overflow, invalid plan and atomic failure");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var folder = new Workspace(prefix: "astra-transit-"))
        {
            Check(parser.Parse(argv), FilePath(folder));
        }
        return 0;
    }
}
