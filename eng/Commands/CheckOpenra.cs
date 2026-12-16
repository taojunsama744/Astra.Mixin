namespace Astra.Build;

internal static class CheckOpenra
{
    internal const string Description = "Reproduce the OpenRA offline economy checks with a user-supplied portable game.";

    internal static Value Exercise(Value game, Value bundle)
    {
        Value audit = default, check = default;
        Value sample = Root / "samples/OpenRA";
        Value binary = BuildInfo.Release;
        Value cli = Root / (bundle.HasValue ? "cli" : Val("src/Astra.Mixin.Cli") / binary / "publish") / "Astra.Mixin.Cli.dll";
        Value feed = Root / (bundle.HasValue ? "packages" : "artifacts/packages");
        var (common, cnc) = Collect(Seq("Common", "Cnc").Select(name => game / $"OpenRA.Mods.{name}.dll"));
        Value inputs = Seq(common, cnc, game / "OpenRA.Game.dll", game / "mods/ra/maps/a-path-beyond.oramap");

        Value Hashes()
        {
            return FromPairs(inputs.Select(p => Seq(p.Name, Hash(p.ReadBytes()))));
        }

        Value Assembly(Value name)
        {
            return sample / name / binary / (name + ".dll");
        }

        Value Dotnet(Value args, Value events = default)
        {
            Value result = Execute(
                Seq(["dotnet", .. args]), cwd: sample, env: Merge(Variables(), Map(("OPENRA_DIR", AsText(game)))),
                timeout: 180);
            Require(result["returncode"] == 0,
                $"{args} failed\n{result["stdout"].Slice(-1500, Nil)}\n{result["stderr"].Slice(-1500, Nil)}");
            if (!events.IsNull)
            {
                events.Extend(Collect(result["stderr"].Lines().Where(line => line.StartsWith("capacity="))));
            }
            return result["stdout"];
        }

        Value before = Hashes();
        Dotnet(Seq("build", "OpenRA-Lab.slnx", "-c", "Release", "--source", feed, "--disable-build-servers", "-m:2"));
        Value hits = ParseJson(Dotnet(Seq(cli, "targets", common, "--find", "PlayerResources::Give", "--json")));
        Require(Collect(hits.Select(x => x["Selector"].Split("::")[-1])) == Seq("GiveCash(int)", "GiveResources(int)"), hits);
        Value host = Seq(Assembly("Offline"), "--module", common, "--module", cnc, "--mod", Assembly("Headless"));
        var (ore, storage) = Seq(Seq("--mod", Assembly("DoubleOre")), Seq("--mod", Assembly("Storage")));
        Value scenarios = Map();
        foreach (var (name, mods, expected) in Seq(
            Seq("control", Seq(), Seq(3000, 1000, 2000, 1500)), Seq("doubleOre", ore, Seq(3000, 2000, 3000, 2500)),
            Seq("storage", storage, Seq(4500, 1000, 2000, 1500)),
            Seq("combined", (ore + storage), Seq(4500, 2000, 4000, 3500)),
            Seq("reversed", (storage + ore), Seq(4500, 2000, 4000, 3500)),
            Seq("restored", Seq(), Seq(3000, 1000, 2000, 1500))))
        {
            Value row = ParseJson(Dotnet(Seq([cli, "run", .. host, .. mods, "--", "--json"])));
            Require(
                (row["version"] == "release-20250330" && row["uid"] == "7e767f4aef4530b9a79842a240db60a6bd8d9e6c" &&
                    row["rules"] == 307 &&
                    row["silo"] == "silo"),
                row);
            Value actual = Seq(row["size"], row["ore"]["stored"], row["gems"]["stored"], row["spent"]["stored"]);
            Require((actual == expected && AllEqual(row["removed"]["capacity"], row["removed"]["stored"], 0)), row);
            foreach (var (tick, key) in Enumerate(Seq("start", "ore", "gems", "spent", "removed"), 3))
            {
                Require((row[key]["tick"] == tick && row[key]["cash"] == 5000), row);
            }
            Require(row["spent"]["earned"] == row["gems"]["stored"], row);
            scenarios.Set(name, row);
            Log($"PASS {name} {actual}");
        }
        Require((scenarios["control"] == scenarios["restored"] && scenarios["combined"] == scenarios["reversed"]),
            "Order or rollback mismatch");
        var (capacity, history) = Seq(Seq("--mod", Assembly("Capacity")), Seq("--mod", Assembly("CapacityLog")));
        Value expressions = Seq();
        foreach (var (op, sign) in Seq(Seq("Add", "+"), Seq("Remove", "-")))
        {
            Value method = (("PlayerResources::" + op) + "StorageCapacity");
            Value sites = ParseJson(Dotnet(Seq(cli, "targets", common, "--expressions", method, "--json")));
            Value match = Collect(sites.Where(s => s["Pattern"] == $"this.ResourceCapacity {sign} capacity"));
            Require((match.Length == 1 && match[0]["Result"] == "int"), sites);
            expressions.Add(Merge(match[0], Map(("method", method))));
        }
        Value logs = Map();
        Value stack = ((capacity + history) + ore);
        foreach (var (name, mods, control) in Seq(
            Seq("historyOnly", history, "control"), Seq("expressionOnly", capacity, "storage"),
            Seq("stack", stack, "combined"), Seq("stackReversed", ((ore + history) + capacity), "combined"),
            Seq("unloaded", Seq(), "control")))
        {
            Value events = Seq();
            Value result = ParseJson(Dotnet(Seq([cli, "run", .. host, .. mods, "--", "--json"]), events: events));
            Require(result == scenarios[control], $"{name} changed the economy: {result}");
            Value size = result["size"];
            Value expected = (mods.Has(Assembly("CapacityLog")) ? Seq($"capacity={size} peak={size}", $"capacity=0 peak={size}") : Seq());
            Require(events == expected, $"{name} missing, duplicate or leaked notifications: {events}");
            logs.Set(name, events);
            Log($"PASS {name} {size} {events}");
        }
        using (var folder = new Workspace(prefix: "astra OpenRA "))
        {
            Value output = FilePath(folder).Resolve() / "staged";
            Dotnet(Seq([cli, "weave", .. host, .. ore, .. storage, "--out", output]));
            audit = ParseJson(Dotnet(Seq([cli, "audit", .. host, .. ore, .. storage, "--baseline", output / "astra-plan.json", "--json"])));
            Require((audit["Status"] == "Ready" && audit["ComparedToBaseline"].HasValue && audit["HookCount"] == 6), audit);
            Require(ParseJson(Dotnet(Seq(output / "Offline.dll", "--json"))) == scenarios["combined"], "Export mismatch");
            Value merged = output.WithName("merged");
            Dotnet(Seq([cli, "weave", .. host, .. stack, "--out", merged]));
            Value baseline = merged / "astra-plan.json";
            Value plan = ParseJson(baseline.ReadBytes());
            Require(Distinct(Seq("UniqueProperty", "UniqueEvent")) <= Distinct(plan["Members"].Select(m => m["Kind"])),
                "Missing history");
            check = ParseJson(Dotnet(Seq([cli, "audit", .. host, .. ore, .. history, .. capacity, "--baseline", baseline, "--json"])));
            Require((check["Status"] == "Ready" && check["ComparedToBaseline"].HasValue), check);
            Value events = Seq();
            Require((ParseJson(Dotnet(Seq(merged / "Offline.dll", "--json"), events: events)) == scenarios["combined"] &&
                    events == logs["stack"]),
                "Standalone event history did not match");
        }
        Require(Hashes() == before, "Changed an OpenRA input");
        Log("PASS baseline audit, standalone run and original files");
        return Map(
            ("version", BuildInfo.Version), ("inputs", before), ("audit", audit["Status"]), ("standalone", true),
            ("scenarios", scenarios), ("expressions", expressions), ("events", logs), ("historyAudit", check["Status"]),
            ("inputsUnchanged", true));
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--game", required: true, help: "trusted release-20250330 x64 portable folder");
        parser.Add("--bundle", flag: true);
        parser.Add("--report");
        Value opts = parser.Parse(argv);
        if ((opts["report"].HasValue && opts["report"].Exists()))
        {
            throw new ArgumentException("Choose a new report file.");
        }
        Value result = Exercise(opts["game"].Resolve(), opts["bundle"]);
        if (opts["report"].HasValue)
        {
            using (var stream = new NewFile(opts["report"]))
            {
                stream.Write((Json(result, pretty: true) + "\n"));
            }
        }
        return 0;
    }
}
