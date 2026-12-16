namespace Astra.Build;

internal static class CheckBakery
{
    internal const string Description = "Check the instruction-level example with a Release build, or pass --bundle for an extracted ZIP.";

    internal static void Check(Value bundle, Value directory)
    {
        Value cli = default, host = default, mod = default;
        if (bundle.HasValue)
        {
            cli = Root / "cli/Astra.Mixin.Cli.dll";
            host = Root / "demo/bakery/Bakery.dll";
            mod = Root / "demo/bakery/mods/BakeryPromo.dll";
        }
        else
        {
            cli = Root / "src/Astra.Mixin.Cli" / BuildInfo.Release / "Astra.Mixin.Cli.dll";
            host = Root / "samples/Bakery" / BuildInfo.Release / "Bakery.dll";
            mod = Root / "samples/BakeryPromo" / BuildInfo.Release / "BakeryPromo.dll";
        }

        Value Run(Value args)
        {
            return Execute(Seq(["dotnet", .. args]), cwd: directory, check: true, timeout: 45)["stdout"].Trim();
        }

        Value args = Seq(host, "--mod", mod);
        Value plan = ParseJson(Run(Seq([cli, "plan", .. args, "--json"])));
        Value hooks = plan["Hooks"];
        Require(Collect(hooks.Select(h => h["Point"])) == Seq("Invoke", "ModifyArg", "Redirect", "Invoke", "Field"), hooks);
        var (before, change, redirect, after, posted) = hooks;
        Require((before["Shift"] == "Before" && after["Shift"] == "After"), hooks);
        Require(hooks.Slice(Nil, 4).All(h => (h["Offsets"] == before["Offsets"] && h["Sites"] == 1)), hooks);
        Require((posted["Access"] == "Write" && posted["Shift"] == "After"), posted);
        Require((change["Slice"] == redirect["Slice"] && change["ArgumentIndex"] == 0), change);
        Require(change["Slice"]["StartOffset"] <= change["Offsets"][0] && change["Offsets"][0] <= change["Slice"]["EndOffset"], change);
        Require((before["Members"][0].Has("::Charge(") && posted["Members"][0].Has("::Offer")), hooks);
        Log("PASS five hooks, two physical sites, before/after, field write and slice range");
        Require(Run(Seq(host)) == "regular=5 offer=20 total=25", "Wrong baseline");
        Value @out = directory / "bakery-export";
        Run(Seq([cli, "weave", .. args, "--out", @out]));
        Require(plan == ParseJson((@out / "astra-plan.json").ReadText()), "Plan drift");
        foreach (var (n, price) in Seq(Seq(2, 8), Seq(4, 12), Seq(7, 24)))
        {
            Value lines = Seq("before-offer", "after-offer", $"posted={price}", $"regular=5 offer={price} total={(5 + price)}");
            Require(Run(Seq([cli, "run", .. args, "--", AsText(n)])).Lines() == lines, $"In-memory checkout {n}");
            Require(Run(Seq(@out / "Bakery.dll", AsText(n))).Lines() == lines, $"Exported checkout {n}");
        }
        Require(plan["OriginalSha256"] == Hash(host.ReadBytes()).Upper(), "Input modified");
        Require(plan["OutputSha256"] == Hash((@out / "Bakery.dll").ReadBytes()).Upper(), "Bad output");
        Log("PASS real checkout at 2, 4 and 7 units, stable original, matching export");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", flag: true);
        using (var work = new Workspace(prefix: "astra-bakery-"))
        {
            Check(parser.Parse(argv)["bundle"], FilePath(work));
        }
        return 0;
    }
}
