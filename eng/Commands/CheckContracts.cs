namespace Astra.Build;

internal static class CheckContracts
{
    internal const string Description = "Compare offline schemas to the reviewed documents and validate real files.";

    internal static readonly Value SCHEMAS = Seq("profile", "manifest", "mapping", "refmap", "plan", "audit", "resolve");

    internal static Value Read(Value path)
    {
        return ParseJson(path.ReadText());
    }

    internal static void Check(Value work, Value bundle)
    {
        Value cli = (bundle.HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / BuildInfo.Release) / "Astra.Mixin.Cli.dll";

        Value Command(Value args, Value code = default)
        {
            if (code.IsNull) code = 0;
            Value result = Execute(Seq(["dotnet", cli, .. args]), cwd: work, timeout: 120);
            Require(result["returncode"] == code,
                $"{args} -> {result["returncode"]} {result["stderr"]} {result["stdout"].Slice(Nil, 600)}");
            return result["stdout"].Trim();
        }

        Value Sample(Value project, Value filename, Value folder = default)
        {
            if (folder.IsNull) folder = "";
            return (bundle.HasValue ? Root / "demo" / folder : Root / "samples" / project / BuildInfo.Release) / filename;
        }

        Value details = ParseJson(Command(Seq("--version", "--json")));
        Value assembly = ReadXml(Root / "Directory.Build.props").FindText("PropertyGroup/AstraContractVersion");
        Require(
            (details["ContractVersion"] == assembly &&
                AllEqual(details["Version"], Command(Seq("--version")), BuildInfo.Version) &&
                details["PlanSchema"] == CheckFreeze.PlanSchema &&
                details["Runtime"].StartsWith("11.")),
            "wrong contract identity");
        Value validators = Map();
        foreach (var name in SCHEMAS)
        {
            Value expected = Read(Root / "docs/schemas" / $"{name}.schema.json");
            Value actual = ParseJson(Command(Seq("schema", name)));
            Require(actual == expected, $"Review JSON contract drift in {name}.schema.json");
            Schema.Check(actual);
            validators.Set(name, actual);
        }
        Value target = work / "插件 说明.json";
        Command(Seq("schema", "manifest", "--out", target));
        Value before = target.ReadBytes();
        Command(Seq("schema", "profile", "--out", target), code: 1);
        Require((target.ReadBytes() == before && Read(target) == validators["manifest"]), "schema output clobbered");
        Command(Seq("schema", "unknown", "--out", "oops.json"), code: 1);
        Require(!(work / "oops.json").Exists(), "unknown schema left a file");
        Log("PASS version, seven reviewed Draft 2020-12 schemas, offline export and safe file creation");

        void Invalid(Value name, Value value)
        {
            Require(!Truthy(Schema.IsValid(validators[name], value)), $"{name} accepted {AsText(value).Slice(Nil, 180)}");
        }

        Value doc = default, manifest = default, resolved = default;
        foreach (var name in Seq("standard", "lite"))
        {
            Value profile = Root / "samples/Pulse/Profiles" / $"{name}.json";
            doc = Read(profile);
            Schema.Validate(validators["profile"], doc);
            foreach (var relative in doc["plugins"])
            {
                manifest = Read(profile.Parent / relative);
                Schema.Validate(validators["manifest"], manifest);
            }
            resolved = ParseJson(Command(Seq("resolve", profile, "--json")));
            Schema.Validate(validators["resolve"], resolved);
        }

        // All files are valid in isolation. Cross-file errors must still produce a valid audit report.
        Value market = Root / "samples/Market/Profiles";
        foreach (var config in Seq("ready.json", "conflict.json", "graph.json"))
        {
            Value item = Read(market / config);
            Schema.Validate(validators["profile"], item);
            foreach (var @file in item["plugins"])
            {
                Schema.Validate(validators["manifest"], Read(market / @file));
            }
        }
        Value blocked = ParseJson(Command(Seq("audit", work / "missing.dll", "--profile", market / "graph.json", "--json"), code: 2));
        Schema.Validate(validators["audit"], blocked);
        Require(Distinct(blocked["Findings"].Select(f => f["Code"])) == Distinct(Seq("AM242", "AM243", "AM244")), "incomplete audit");
        Log("PASS individually valid Market manifests and blocked multi-error profile");
        Invalid("manifest", Merge(manifest, Map(("id", "Invalid"))));
        Invalid("manifest", Merge(manifest, Map(("version", "1.0.0-rc.1"))));
        Invalid("manifest", Merge(manifest, Map(("mixins", Seq()))));
        Invalid("manifest", Merge(manifest, Map(("assembly", "../bad.dll"))));
        Invalid("profile", Merge(doc, Map(("plugins", Seq("../outside.json")))));
        Invalid("profile", Merge(doc, Map(("schema", 2))));
        Invalid("resolve", FromPairs(resolved.Items().Where(pair0 => pair0[0] != "LoadOrder").Select(pair0 => Seq(pair0[0], pair0[1]))));
        foreach (var bad in Seq(
            Merge(doc, Map(("plguins", Seq()))), Merge(doc, Map(("features", Seq("BAD")))),
            Merge(doc, Map(("features", Seq("one", "one"))))))
        {
            Invalid("profile", bad);
            Value badFile = work / "bad.json";

            // Invalid feature IDs are checked after the listed manifests have been read.
            badFile.WriteText(Json(Merge(bad, Map(("plugins", Seq())))));
            Command(Seq("resolve", badFile), code: 2);
        }
        Log("PASS Pulse profiles, manifests, resolve reports and invalid plugin declarations");

        Value source = (Root / "samples/Station/Promo").Glob("*.astra-map.json").First();
        Value mapping = Read(source);
        Value plugin = Sample("Station/Promo", "Station.Promo.dll", "station/mods");
        Value refmap = ParseJson(Command(Seq("refmap", plugin, "--environment", "ship")));
        Schema.Validate(validators["mapping"], mapping);
        Schema.Validate(validators["refmap"], refmap);
        Invalid("refmap", mapping);
        Invalid("mapping", refmap);
        Value mapped = Sample("Station/Ship", "Station.App.dll", "station/ship");
        Value mappedPlan = ParseJson(Command(Seq("plan", mapped, "--mod", plugin, "--environment", "ship", "--json")));
        Schema.Validate(validators["plan"], mappedPlan);
        Log("PASS separate source and deployment mappings and the mapped Station plan");

        Value configs = work / "profile";
        CopyTree(Root / "samples/Pulse/Profiles", configs);
        foreach (var part in Seq("Guard", "Scale", "Stats", "Tariff", "Fixed"))
        {
            Copy(Sample(("Pulse/" + part), $"Pulse.{part}.dll", "pulse/profile"), configs);
        }
        foreach (var scenario in Seq(
            Seq(Sample("Pulse/App", "Pulse.App.dll", "pulse"), "--profile", configs / "standard.json"),
            Seq(
                Sample("Generic/App", "Generic.App.dll", "generic/app"), "--mod",
                Sample("Generic/Rules", "Generic.Rules.dll", "generic/mods")),
            Seq(
                Sample("FarmStand", "FarmStand.dll", "farmstand"), "--mod",
                Sample("FarmStandMods/Ledger", "FarmStand.Ledger.dll", "farmstand/mods"), "--mod",
                Sample("FarmStandMods/Receipt", "FarmStand.Receipt.dll", "farmstand/mods")),
            Seq(
                Sample("Beacon/App", "Beacon.App.dll", "beacon"), "--mod",
                Sample("Beacon/Rules", "Beacon.Rules.dll", "beacon/mods"), "--side", "client", "--service",
                (AsText(Sample("Beacon/Policy", "Beacon.Policy.dll", "beacon/policy")) + "::Beacon.DisplayService"))))
        {
            foreach (var kind in Seq("plan", "audit"))
            {
                Schema.Validate(validators[kind], ParseJson(Command(Seq([kind, .. scenario, "--json"]))));
            }
        }
        Log("PASS full profile, closed generics, merged properties/events and custom service plans and audits");

        Value shop = Sample("Shop", "Shop.dll");
        Value discount = Sample("Discount", "Discount.dll", "mods");
        Value shipping = Sample("Shipping", "Shipping.dll", "mods");
        Value args = Seq(shop, "--mod", discount, "--mod", shipping);
        Value plan = ParseJson(Command(Seq(["plan", .. args, "--json"])));
        Schema.Validate(validators["plan"], plan);
        Invalid("plan", Merge(plan, Map(("SchemaVersion", 16))));
        Invalid("plan", Merge(plan, Map(("NewRequiredField", true))));
        Invalid("plan", FromPairs(plan.Items().Where(pair0 => pair0[0] != "Profile").Select(pair0 => Seq(pair0[0], pair0[1]))));
        Value path = work / "saved.json";
        path.WriteText(Json(plan));

        Value Audit(Value expected, Value inputs, Value code)
        {
            Value review = ParseJson(Command(Seq(["audit", .. inputs, "--baseline", path, "--json"]), code: code));
            Schema.Validate(validators["audit"], review);
            Require(review["Status"] == expected, $"expected {expected}");
            Invalid("audit", FromPairs(review.Items().Where(pair0 => pair0[0] != "Status").Select(pair0 => Seq(pair0[0], pair0[1]))));
            return review;
        }

        Audit("Ready", args, 0);
        Audit("Review", Seq(shop, "--mod", discount), 3);
        foreach (var kind in Seq("Head, Head", "Head,", 0, Nil))
        {
            Value wrong = Clone(plan);
            wrong["Hooks"][0].Set("Point", kind);
            Invalid("plan", wrong);
            path.WriteText(Json(wrong));
            Value finding = Audit("Blocked", args, 2)["Findings"][0];
            Require((finding["Code"] == "AM160" && finding["Message"].Has("$.Hooks[0].Point")), "missing plan location");
        }
        Log("PASS plan fields, malformed points and actual Ready, Review and Blocked audit reports");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", help: "check an extracted release", flag: true);
        using (var temp = new Workspace(prefix: "astra-schema-"))
        {
            Check(FilePath(temp), parser.Parse(argv)["bundle"]);
        }
        return 0;
    }
}
