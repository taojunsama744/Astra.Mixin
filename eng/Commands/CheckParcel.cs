namespace Astra.Build;

internal static class CheckParcel
{
    internal const string Description = "Exercise two independent wrappers, value transforms and standalone execution.";

    internal static void Check(Value bundle, Value configuration, Value folder)
    {
        Value output = FilePath("bin") / configuration / "net11.0";
        Value example = Root / "samples/Parcel";
        Value cli = Root / (bundle.HasValue ? "cli" : FilePath("src/Astra.Mixin.Cli") / output) / "Astra.Mixin.Cli.dll";

        Value Component(Value name)
        {
            Value source = example / name / output;
            if (bundle.HasValue)
            {
                source = Root / "demo/parcel";
                if (name != "Desk")
                {
                    source /= "mods";
                }
            }
            return source / $"Parcel.{name}.dll";
        }

        Value Run(Value args)
        {
            Value result = Execute(Seq(["dotnet", .. args]), cwd: folder, timeout: 60);
            if (result["returncode"].HasValue)
            {
                throw Failure((result["stdout"] + result["stderr"]));
            }
            return result["stdout"].Trim();
        }

        var (host, outer, inner) = Collect(Seq("Desk", "Member", "Allowance").Select(Component));
        Value original = FromPairs(Seq(host, outer, inner).Select(p => Seq(p, Hash(p.ReadBytes()).Upper())));
        Value mods = Seq("--mod", inner, "--mod", outer);
        Value reverse = Seq("--mod", outer, "--mod", inner);
        Value plan = ParseJson(Run(Seq([cli, "plan", host, .. mods, "--json"])));
        Require(plan == ParseJson(Run(Seq([cli, "plan", host, .. reverse, "--json"]))), "Reordered plan changed");
        Value hooks = plan["Hooks"];
        Require(hooks.Length == 4, hooks);
        var (local, first, second, transform) = hooks;
        Require((local["Point"] == "ModifyVariable" && local["LocalAccess"] == "Store" && local["LocalIndex"] == 0 &&
                local["Sites"] == 1),
            local);
        Require(Collect(Seq(first, second).Select(h => h["Id"])) == Seq("parcel.member", "parcel.allowance"), hooks);
        Require((AllEqual(first["Point"], second["Point"], "WrapOperation") && transform["Point"] == "ModifyExpressionValue"), hooks);
        Require(
            (AllEqual(first["Offsets"], second["Offsets"], transform["Offsets"]) &&
                first["Offsets"][0] < local["Offsets"][0] &&
                first["Members"][0].Has("::Charge(")),
            hooks);
        Require(Run(Seq([cli, "plan", host, .. mods])).Has("Store V_0"), "Missing local in the text plan");
        Log("PASS Parcel plan, two wrapper priorities, value transform and local store");

        Require(Run(Seq(host)) == "kg=4 amount=20 charges=1 quotes=1", "Wrong baseline");
        foreach (var mod in Seq(outer, inner))
        {
            Require(Truthy(Run(Seq(cli, "run", host, "--mod", mod)).EndsWith("kg=4 amount=17 charges=1 quotes=1")),
                $"Incorrect isolated result for {mod}");
        }
        Value @out = folder / "parcel export";
        Run(Seq([cli, "weave", host, .. reverse, "--out", @out]));
        Require(plan == ParseJson((@out / "astra-plan.json").ReadText()), "Export plan drift");
        Require(plan["OutputSha256"] == Hash((@out / host.Name).ReadBytes()).Upper(), "Export hash");
        foreach (var (kg, price) in Seq(Seq(0, 0), Seq(1, 0), Seq(4, 14), Seq(10, 30)))
        {
            Value trace = (kg.HasValue ? Seq("member.in", "allowance.in", "allowance.out", "member.out") : Seq("member.free"));
            trace.Add($"kg={kg} amount={price} charges={Number(kg != 0)} quotes=1");
            Require(Run(Seq([cli, "run", host, .. mods, "--", AsText(kg)])).Lines() == trace, $"Runtime {kg}");
            Require(Run(Seq(@out / host.Name, AsText(kg))).Lines() == trace, $"Export {kg}");
        }
        Require(original.Items().All(pair0 => Hash(pair0[0].ReadBytes()).Upper() == pair0[1]), "Input changed");
        Log("PASS Parcel standalone mods, nesting, short circuit, fee and cap at 0, 1, 4 and 10 kg");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", flag: true);
        parser.Add("--configuration", choices: Seq("Release", "Debug"), fallback: "Release");
        Value options = parser.Parse(argv);
        using (var work = new Workspace(prefix: "astra-parcel-"))
        {
            Check(options["bundle"], options["configuration"], FilePath(work));
        }
        return 0;
    }
}
