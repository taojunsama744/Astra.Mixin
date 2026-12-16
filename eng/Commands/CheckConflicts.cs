namespace Astra.Build;

internal static class CheckConflicts
{
    internal const string Description = "Rehearse a Market upgrade, from two blocked redirects to a verified, standalone checkout.";

    internal static Value Read(Value path)
    {
        return ParseJson(path.ReadText());
    }

    internal static void Save(Value path, Value data)
    {
        path.WriteText(Json(data));
    }

    internal static Value Run(Value args, Value code = default)
    {
        if (code.IsNull) code = 0;
        Value proc = Execute(Seq(["dotnet", .. args]), timeout: 120);
        Require(proc["returncode"] == code, $"expected {code} for {args}, got {proc["returncode"]}\n{proc["stdout"]}\n{proc["stderr"]}");
        return proc["stdout"].Trim();
    }

    internal static void Rehearsal(Value cli, Value work, Value options)
    {
        Value source = Root / (options["bundle"].HasValue ? "demo/market" : "samples/Market");
        Value folder = work / "商店 checkout";
        Value profiles = folder / "profiles";
        Value libs = folder / "lib";
        libs.MakeDirectory(parents: true);
        Value app = (options["bundle"].HasValue ? source : source / "App" / BuildInfo.Release);
        foreach (var name in Seq("App.dll", "App.runtimeconfig.json", "App.deps.json", "Pricing.dll", "Catalog.dll"))
        {
            Copy(app / ("Market." + name), folder);
        }
        Copy((options["bundle"].HasValue ? source / "lib" : source / "Rules" / BuildInfo.Release) / "Market.Rules.dll", libs);
        CopyTree(source / (options["bundle"].HasValue ? "profiles" : "Profiles"), profiles);
        if (!options["bundle"].HasValue)
        {
            foreach (var plugin in Seq("Standard", "Fee", "Promo", "Flash"))
            {
                Copy(source / plugin / BuildInfo.Release / $"Market.{plugin}.dll", profiles);
            }
        }

        Value host = folder / "Market.App.dll";
        var (ready, conflict) = Seq(profiles / "ready.json", profiles / "conflict.json");
        Value baseline = work / "baseline.json";
        Value args = Seq(host, "--lib", libs, "--profile");
        Value expected = Seq("store.rates", "sale.weekend", "store.fees", "store.promo");
        Require(Run(Seq(host)) == "units=4 total=20", "clean checkout changed");
        Run(Seq([cli, "plan", .. args, ready, "--out", baseline]));
        Value plan = Read(baseline);
        Require((plan["Profile"]["LoadOrder"] == expected && plan["Hooks"].Length == 6), "unexpected baseline");
        Value originals = FromPairs(Seq([baseline, .. folder.Recursive("*")]).Where(p => p.IsFile()).Select(p => Seq(p, CheckMarket.Digest(p))));
        Value guard = Seq("--baseline", baseline);

        Value Audit(Value name, Value config, Value code)
        {
            Value page = work / $"Audit-v{BuildInfo.Version}-{name}.html";
            Value result = ParseJson(Run(Seq([cli, "audit", .. args, config, .. guard, "--json", "--html", page]), code: code));
            Value html = page.ReadText();
            Require((!html.Has(AsText(work)) && !Json(result, unicode: true).Has(AsText(work))), "temporary path");
            if (options["reports"].HasValue)
            {
                options["reports"].MakeDirectory(parents: true, existOk: true);
                using (var stream = new NewFile(options["reports"] / page.Name))
                {
                    stream.Write(page.ReadBytes());
                }
            }
            return Seq(result, html);
        }

        var (graph, page) = Audit("MarketGraph", profiles / "graph.json", 2);
        Require(
            (graph["Status"] == "Blocked" && graph.Get("Profile").IsNull && !graph["Sites"].HasValue &&
                !graph["ComparedToBaseline"].HasValue &&
                !graph["HookCount"].HasValue &&
                Collect(graph["Findings"].Select(f => f["Code"])) == Seq("AM243", "AM242", "AM244")),
            "wrong graph failures");
        Require(Seq("fee-broken.json", "standard.json", "store.vat", "before", "optional").All(label => page.Has(label)),
            "missing manifest location");
        Log("PASS three independent configuration errors, no partial profile or baseline comparison");

        var (bad, html) = Audit("MarketConflict", conflict, 2);
        Require((bad["Status"] == "Blocked" && !bad["ComparedToBaseline"].HasValue && bad["Profile"]["LoadOrder"] == expected &&
                bad["HookCount"] == 8),
            "wrong conflict state");
        Value Claims(Value report)
        {
            return Collect(report["Findings"].Select(f => Seq(f["Severity"], f["Code"], f["Assembly"], Collect(f["Participants"].Select(c => c["Id"])))));
        }

        // The shared price chain survives the repair. It is advisory and must never
        // be counted as an exclusive owner or a reason to block the baseline.
        Value priceChain = Seq("Info", "AM187", "Market.App", Seq("flash.bulk", "market.shipping"));
        Require(
            Claims(bad) == Seq(
                Seq("Error", "AM134", "Market.App", Seq("standard.checkout", "flash.checkout")),
                Seq("Error", "AM134", "Market.Pricing", Seq("standard.unit", "flash.unit")), priceChain),
            Claims(bad));
        Value shared = Collect(bad["Sites"].Where(site => site["Conflict"].HasValue).SelectMany(site => site["Chain"].Select(link => link["Id"])));
        Require(shared.Has("fee.service"), "compatible wrapper missing from the execution chain");
        Value section = html.Split("冲突涉及的插件")[-1].Split("<h2>规划环境")[0];
        Require(
            (section.Occurrences("<article>") == 2 && section.Occurrences("依赖此插件的启用项") == 1 &&
                section.Has("store.fees, store.promo") &&
                !section.Has("fee.service") &&
                !section.Has("flash.bulk") &&
                section.Has("feature=flash") &&
                section.Has("whenPlugin=store.rates")),
            "incorrect dependency impact");
        Value text = Run(Seq([cli, "audit", .. args, conflict]), code: 2);
        Require(
            (text.Occurrences("[Conflict owner]") == 2 && text.Has("sale.weekend 2.1.0 / Market.Flash") &&
                text.Occurrences("Required by (direct or transitive): store.fees, store.promo") == 1),
            "incorrect owner summary");
        Log("PASS two independent AM134s, compatible wrapper, active required consumers and feature conditions");

        Value rejected = work / "rejected";
        Require(!Truthy(Run(Seq([cli, "run", .. args, conflict, .. guard]), code: 2)), "blocked checkout ran");
        Run(Seq([cli, "weave", .. args, conflict, .. guard, "--out", rejected]), code: 2);
        Run(Seq([cli, "plan", .. args, conflict, "--out", rejected]), code: 2);
        Require((!rejected.Exists() && !Truthy(Collect(work.Glob("*.stage-*")))), "partial output for blocked profile");

        // Change exactly one feature in a copy. Preserve the third rule of the same plugin.
        Value @fixed = profiles / "fixed.json";
        Value config = Read(conflict);
        config["features"].Remove("flash");
        Require(config == Read(ready), "repair requires more than a feature change");
        Save(@fixed, config);
        (Value good, page) = Audit("MarketReady", @fixed, 0);
        Require(
            (good["Status"] == "Ready" && good["ComparedToBaseline"].HasValue && Claims(good) == Seq(priceChain) &&
                good["Profile"] == plan["Profile"] &&
                !page.Has("冲突涉及的插件")),
            "recovery changed the baseline");
        foreach (var (n, total) in Seq(Seq(4, 25), Seq(10, 53)))
        {
            Require(Run(Seq([cli, "run", .. args, @fixed, .. guard, "--", AsText(n)])) == $"units={n} total={total}", "wrong rebate");
        }

        Value output = work / "export";
        Value verify = (options["verifier"].HasValue ? Seq("--verify-il", options["verifier"].Resolve()) : Seq());
        Value log = Run(Seq([cli, "weave", .. args, @fixed, .. guard, "--out", output, .. verify]));
        if (verify.HasValue)
        {
            Value dlls = Ordered(output.Glob("*.dll"));
            Require((dlls.Length == 9 && dlls.All(dll => log.Has(dll.Name))), "missing IL verification");
            Log("PASS ILVerify on all 9 exported assemblies");
        }
        Require((Read(output / "astra-plan.json") == plan &&
                originals.Items().All(pair0 => CheckMarket.Digest(pair0[0]) == pair0[1])),
            "changed baseline or input files");
        folder.Rename(work / "offline");
        Require(Run(Seq(output / host.Name, "10")) == "units=10 total=53", "standalone checkout lost bulk rebate");
        Log("PASS blocked run, plan and export, feature-only recovery, original hashes, saved plan and standalone result");
    }

    internal static void LargeGraph(Value cli, Value work)
    {
        // Two tiny cycles leave thousands of downstream vertices in Kahn's residue.
        // No DLL is present. Selecting every residual vertex as "cyclic" fails here.
        Value size = 4096;
        Value names = Collect(Range(size).Select(i => $"p{i:D4}"));
        Value files = Collect(names.Select(name => (name + ".json")));
        Value mid = (size / 2);
        foreach (var (i, name) in Enumerate(names))
        {
            Value entry = Map(
                ("schema", 1), ("id", name), ("version", "1.0.0"), ("assembly", $"P{i:D4}.dll"),
                ("mixins", Seq(Map(("id", name)))), ("before", names.Slice((i + 1), (i + 2))));
            if (Seq(1, (mid + 1)).Has(i))
            {
                entry["before"].Add(names[(i - 1)]);
                entry.Set("optional", Map((names[(i - 1)], Map())));
            }
            if (i == (size - 1))
            {
                entry.Set("requires", Map(("missing", Map()), (names[0], Map(("min", "2.0.0")))));
            }
            Save(work / files[i], entry);
        }
        Value profile = work / "chain.json";
        Value problems = Seq();
        foreach (var order in Seq(files, files.Slice(Nil, Nil, -1)))
        {
            Save(profile, Map(("schema", 1), ("plugins", order)));
            problems.Add(Run(Seq(cli, "audit", work / "missing.dll", "--profile", profile, "--json"), code: 2));
        }
        Value result = ParseJson(problems[0]);
        Value findings = result["Findings"];
        Require(
            (problems[0] == problems[1] && result["Status"] == "Blocked" && result.Get("Profile").IsNull &&
                !result["Sites"].HasValue &&
                !result["ComparedToBaseline"].HasValue),
            "non-deterministic or partial graph");
        Require(Collect(findings.Select(f => f["Code"])) == Seq("AM242", "AM243", "AM244", "AM244"), "lost independent errors");
        foreach (var (idx, finding) in Pairs(Seq(0, mid), findings.Slice(2, Nil)))
        {
            var (a, b) = names.Slice(idx, (idx + 2));
            Require((finding["Message"].Has($"{a} -> {b} -> {a}.") && finding["Message"].Has($"{b}.json optional '{a}'")),
                "wrong cycle or missing edge source");
        }

        foreach (var i in Seq(1, (mid + 1)))
        {
            Value path = work / files[i];
            Value entry = Read(path);
            entry["before"].Remove(names[(i - 1)]);
            Save(path, entry);
        }
        Value last = work / files[-1];
        Value data = Read(last);
        data.Set("requires", Map((names[0], Map(("min", "1.0.0")))));
        Save(last, data);
        Require(ParseJson(Run(Seq(cli, "resolve", profile, "--json")))["LoadOrder"] == names, "chain recovery failed");
        Log($"PASS {size} manifests, reversed inputs, two independent cycles, missing dependency, version and recovery");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", flag: true);
        parser.Add("--reports");
        parser.Add("--verifier");
        parser.Add("--scale", help: "also test a synthetic 4096-manifest graph without DLLs", flag: true);
        Value args = parser.Parse(argv);
        Value cli = (args["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / BuildInfo.Release) / "Astra.Mixin.Cli.dll";
        using (var tmp = new Workspace(prefix: "astra-market-conflict-"))
        {
            Rehearsal(cli, FilePath(tmp), args);
            if (args["scale"].HasValue)
            {
                LargeGraph(cli, FilePath(tmp));
            }
        }
        return 0;
    }
}
