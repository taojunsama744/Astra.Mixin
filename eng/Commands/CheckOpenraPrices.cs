namespace Astra.Build;

internal static class CheckOpenraPrices
{
    internal const string Description = "Inspect the OpenRA price mods without opening the game. Keep the audits for mod authors.";

    internal static void Exercise(Value kit, Value @out)
    {
        Value game = kit / "Game";
        Value tool = kit / "cli/Astra.Mixin.Cli.dll";
        Require((tool.IsFile() && (game / "RedAlert.dll").IsFile()), "Use the extracted kit with its Game folder.");
        @out.MakeDirectory(parents: true, existOk: false);
        Value environment = Merge(Variables(), Map(("OPENRA_DIR", AsText(game))));
        Execute(
            Seq(
                "dotnet", "build", kit / "OpenRA-Lab.slnx", "-c", "Release", "--source", kit / "packages",
                "--disable-build-servers", "-m:2", "-v:q"),
            env: environment, cwd: kit, timeout: 150, check: true);

        Value Command(Value action, Value mods, Value options, Value code = default)
        {
            if (code.IsNull) code = 0;
            Value args = Seq("dotnet", tool, action, game / "RedAlert.dll");
            foreach (var name in Seq("OpenRA.Mods.Common", "OpenRA.Mods.Cnc", "OpenRA.Platforms.Default"))
            {
                args += Seq("--module", game / (name + ".dll"));
            }
            foreach (var name in mods)
            {
                args += Seq("--mod", kit / name / "bin/Release/net11.0" / (name + ".dll"));
            }
            Value result = Execute(Seq([.. args, .. options]), cwd: kit, env: environment, timeout: 120);
            Require(result["returncode"] == code, $"{action} returned {result["returncode"]}\n{result["stderr"].Slice(-1000, Nil)}");
            return ((code.HasValue && action != "audit") ? result["stderr"] : result["stdout"]);
        }

        Value Audit(Value name, Value mods, Value options, Value code = default)
        {
            if (code.IsNull) code = 0;
            Value trace = Command("audit", mods, Seq([.. options, "--json", "--html", @out / $"{name}.html"]), code: code);
            Value @record = ParseJson(trace);
            (@out / $"{name}.json").WriteText(trace, lf: true);
            return @record;
        }

        Value regular = Seq("PowerPlant", "GridFee");
        Value early = Seq("PowerPlant", "EarlyFee");
        Value conflict = Seq("PowerPlant", "FixedPrice");
        Value baseline = @out / "stack-plan.json";
        Command("plan", regular, Seq("--out", baseline));
        Require(ParseJson(Command("plan", regular.Slice(Nil, Nil, -1), Seq("--json"))) == ParseJson(baseline.ReadBytes()),
            "The order of DLL arguments changed the plan.");
        Value expected = Seq("lab.power", "lab.grid-fee");
        foreach (var (name, mods, owners) in Seq(Seq("stack", regular, expected), Seq("fee-first", early, expected.Slice(Nil, Nil, -1))))
        {
            Value result = Audit(name, mods, Seq());
            Require((result["Status"] == "Ready" && result["Findings"].Length == 2), name);
            foreach (var row in result["Findings"])
            {
                Require(
                    (row["Code"] == "AM187" && row["Severity"] == "Info" &&
                        Collect(row["Participants"].Select(p => p["Id"])) == owners &&
                        row["Target"].Has("GetProductionCost")),
                    row);
            }
            Require(!result["Sites"].Any(s => s["Conflict"].HasValue), name);
            Require(result == ParseJson(Command("audit", mods.Slice(Nil, Nil, -1), Seq("--json"))), "Audit changed with DLL order.");
        }
        Value reviewed = Audit("order-change", early, Seq("--baseline", baseline), code: 3);
        Require((reviewed["Status"] == "Review" && reviewed["ComparedToBaseline"].HasValue), "Lost the saved plan guard.");
        Require(!Truthy(ParseJson(Command("audit", Seq("PowerPlant", "ClientTest"), Seq("--strict-returns", "--json")))["Findings"]),
            "The read-only price probes were flagged as writers.");
        Log("PASS ordered price chains, stable reversed inputs, baseline and passive probes");

        foreach (var (name, mods, flags, diagnostic) in Seq(Seq("strict", regular, Seq("--strict-returns"), "AM187"), Seq("exclusive", conflict, Seq(), "AM184")))
        {
            Value denied = Audit(name, mods, flags, code: 2);
            Require((denied["Status"] == "Blocked" && denied["Findings"].Length == (name == "strict" ? 2 : 1)), name);
            foreach (var row in denied["Findings"])
            {
                Require(
                    (row["Code"] == diagnostic && row["Severity"] == "Error" && row["Resolution"].HasValue &&
                        Distinct(row["Participants"].Select(p => p["Assembly"])) == Distinct(mods)),
                    row);
            }
            if (name == "strict")
            {
                Require(
                    Distinct(denied["Sites"].Where(s => s["Conflict"].HasValue).Select(s => s["Offset"])) == Distinct(denied["Findings"].Select(f => f["Offset"])),
                    name);
            }
            foreach (var (action, options) in Seq(Seq("plan", Seq("--out", @out / "rejected.json")), Seq("weave", Seq("--out", @out / "rejected"))))
            {
                Value message = Command(action, mods, Seq([.. flags, .. options]), code: 2);
                Require(Seq([diagnostic, "GetProductionCost", .. Collect(mods.Select(m => (m + ".dll")))]).All(x => message.Has(x)),
                    message);
            }
            Require(!Truthy(Collect(@out.Glob("rejected*"))), "A blocked operation published a file.");
        }
        Log("PASS strict and exclusive errors name both parties and prevent publication");
        if (OsName == "nt")
        {
            foreach (var (mode, status, diagnostic) in Seq(Seq("--preview", 0, "AM187"), Seq("--strict", 2, "AM187"), Seq("--conflict", 2, "AM184")))
            {
                Value result = Execute(
                    Seq(Variables()["COMSPEC"], "/d", "/c", "Client.cmd", mode, "--no-pause"), cwd: kit,
                    env: environment, timeout: 150);
                Value log = (result["stdout"] + result["stderr"]);
                Require((result["returncode"] == status && log.Has(diagnostic) && log.Has("PowerPlant/Mixin.cs:") &&
                        !log.Has("Starting a local OpenRA game")),
                    $"{mode} exited {result["returncode"]}\n{log.Slice(-1600, Nil)}");
            }
            Log("PASS Windows price scripts, expected exit codes, source locations and no client startup");
        }
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--kit", required: true);
        parser.Add("--out", required: true, help: "new directory for HTML and JSON reports");
        Value args = parser.Parse(argv);
        Exercise(args["kit"].Resolve(), args["out"].Resolve());
        return 0;
    }
}
