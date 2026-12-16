namespace Astra.Build;

internal static class CheckStudio
{
    internal const string Description = "Exercise per-selector ranges, overlap, scope-only review and atomic export in Studio.";

    internal static void Check(Value opt, Value work)
    {
        Value @out = FilePath("bin") / opt["configuration"] / "net11.0";
        Value cli = (opt["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / @out) / "Astra.Mixin.Cli.dll";
        Value sample = Root / (opt["bundle"].HasValue ? "demo/studio" : "samples/Studio");
        Value app = (opt["bundle"].HasValue ? sample : sample / "App" / @out) / "Studio.App.dll";

        Value Plugin(Value name)
        {
            Value folder = (opt["bundle"].HasValue ? (name == "Markers" ? "mods" : name.Lower()) : FilePath(name) / @out);
            return sample / folder / "Studio.Markers.dll";
        }

        var (markers, overlap, review, reversedMod) = Collect(Seq("Markers", "Overlap", "Review", "Reversed").Select(Plugin));
        Value originals = FromPairs(Seq(app, markers, overlap, review, reversedMod).Select(p => Seq(p, Hash(p.ReadBytes()))));

        Value Run(Value args, Value code = default) =>
            RunDotnet(work, args, code, 120)["stdout"].Trim();

        Value Command(Value task, Value mod, Value args, Value code = default)
        {
            if (code.IsNull) code = 0;
            return Run(Seq([cli, task, app, "--mod", mod, .. args]), code: code);
        }

        Value Audit(Value name, Value mod, Value args, Value code = default)
        {
            if (code.IsNull) code = 0;
            Value path = work / $"Audit-v{BuildInfo.Version}-Studio{name}.html";
            Value data = ParseJson(Command("audit", mod, Seq([.. args, "--json", "--html", path]), code: code));
            if (opt["reports"].HasValue)
            {
                opt["reports"].MakeDirectory(parents: true, existOk: true);
                using (var output = new NewFile(opt["reports"] / path.Name))
                {
                    output.Write(path.ReadBytes());
                }
            }
            return Seq(data, path.ReadText());
        }

        Value PlanFor(Value mod, Value count)
        {
            Value text = Command("plan", mod, Seq("--json"));
            Value plan = ParseJson(text);
            Value hook = plan["Hooks"].Single();
            Value row = plan["Selections"].Single();
            Require((plan["SchemaVersion"] == CheckFreeze.PlanSchema && hook["Point"] == "Multi" && hook["Slice"].IsNull), "multi");
            Value parts = row["Slices"];
            Require((Collect(parts.Select(s => s["Id"])) == Seq("encore", "opening") && row["SliceSha256"].Length == 64), "slice IDs");
            Value offsets = Seq();
            foreach (var s in parts)
            {
                Require(s["CandidateOffsets"].All(o => s["Range"]["StartOffset"] <= o && o <= s["Range"]["EndOffset"]),
                    "candidate outside range");
                offsets.Extend(s["CandidateOffsets"]);
            }
            Require((offsets.Length == count && Ordered(Distinct(offsets)) == hook["Offsets"] &&
                    AllEqual(row["Candidates"], row["Selected"], 3)),
                "ordered union");
            return Seq(plan, text);
        }

        Require(Run(Seq(app)) == "played=6 marked=0", "unchanged host");
        Value expected = "played=6 marked=235";
        var (@base, text) = PlanFor(markers, 3);
        Value planFile = work / "录音室 plan.json";
        planFile.WriteText(text);
        Value baseline = Seq("--baseline", planFile);
        var (ready, html) = Audit("", markers, baseline);
        Value plain = Command("plan", markers, Seq());
        Require(
            (ready["Status"] == "Ready" && ready["Selections"] == @base["Selections"] &&
                Seq("Slice opening", "Slice encore", "IL_").All(s => (html.Has(s) && plain.Has(s)))),
            "slice diagnostics");
        Require(Command("run", markers, baseline) == expected, "disjoint ranges");
        var (other, _) = PlanFor(overlap, 4);
        var (shared, _) = Audit("Overlap", overlap, Seq());
        Require((shared["Status"] == "Ready" && shared["Sites"].Length == 3 &&
                shared["Sites"].All(s => s["Chain"].Length == 1)),
            "one handler per physical site");
        Require((Command("run", overlap, Seq()) == "played=6 marked=234" &&
                @base["Hooks"][0]["Offsets"] != other["Hooks"][0]["Offsets"]),
            "overlap executes once");
        Log("PASS Studio disjoint and overlapping slices, three unique calls, plan, text, HTML and audit");

        var (revised, _) = PlanFor(review, 3);
        Require(@base["Hooks"][0]["Offsets"] == revised["Hooks"][0]["Offsets"], "same selected calls");
        (Value changed, html) = Audit("Review", review, baseline, code: 3);
        Value drift = Collect(changed["Findings"].Where(f => f["Code"] == "AM303")).Single();
        Require((changed["Status"] == "Review" && html.Has("AM303") && drift["Before"].Has("ordinal=-1") &&
                drift["After"].Has("ordinal=0")),
            "boundary-only change");
        Require(!Truthy(Command("run", review, baseline, code: 3)), "unexpected launch");
        Command("weave", review, Seq([.. baseline, "--out", work / "review"]), code: 3);
        var (invalid, page) = Audit("Reversed", reversedMod, Seq(), code: 2);
        Require((invalid["Status"] == "Blocked" && page.Has("AM137") && page.Has("encore")), "reversed range");
        Command("weave", reversedMod, Seq("--out", work / "bad"), code: 2);
        @base["Selections"][0]["Slices"][0]["CandidateOffsets"].Set(0, @base["Selections"][0]["Slices"][0]["CandidateOffsets"][0] + 1);
        Value damaged = work / "altered.json";
        damaged.WriteText(Json(@base));
        Require(Command("audit", markers, Seq("--baseline", damaged, "--json"), code: 2).Has("AM160"), "altered slice");
        Require((!(work / "review").Exists() && !(work / "bad").Exists() && !Truthy(Collect(work.Glob("*.stage-*")))),
            "unexpected partial output");
        Value verify = (opt["verifier"].HasValue ? Seq("--verify-il", opt["verifier"].Resolve()) : Seq());
        Value target = work / "standalone";
        Command("weave", markers, Seq([.. baseline, "--out", target, .. verify]));
        Require((Run(Seq(target / app.Name)) == expected &&
                ParseJson((target / "astra-plan.json").ReadText()) == ParseJson(text)),
            "standalone");
        Require(originals.Items().All(pair0 => Hash(pair0[0].ReadBytes()) == pair0[1]), "originals modified");
        Log("PASS Studio AM303 on identical sites, AM137 on reversed bounds, AM160, guarded launch and export");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        using (var tmp = new Workspace(prefix: "astra-studio-"))
        {
            Check(parser.Parse(argv), FilePath(tmp));
        }
        return 0;
    }
}
