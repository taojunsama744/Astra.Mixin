namespace Astra.Build;

internal static class CheckUpgrade
{
    internal const string Description = "Run the archived 0.1.0 Shop mods against seven hosts, using both CLI versions.";

    internal static readonly Value CURRENT = Root / "src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll";
    internal static readonly Value BASELINE_SHA256 = "dae22caccf6d600aab49a4ed5e7477b51ede31b1ab73787ac9d9bc3c5b8724f7";

    internal static void Run(Value args, Value code = default, Value contains = default)
    {
        if (code.IsNull) code = 0;
        if (contains.IsNull) contains = Seq();
        Value result = Execute(Seq(["dotnet", .. args]), timeout: 120, merge: true);
        if ((result["returncode"] != code || contains.Any(text => !result["stdout"].Has(text))))
        {
            throw Failure($"dotnet {args} exited {result["returncode"]}, expected {code}, {contains}\n{result["stdout"]}");
        }
    }

    internal static void Check(Value archive, Value folder)
    {
        if (Hash(archive.ReadBytes()) != BASELINE_SHA256)
        {
            throw Failure("Expected the original Astra.Mixin-0.1.0.zip");
        }
        using (var bundle = new Archive(archive))
        {
            bundle.ExtractTo(folder);
        }
        Value @base = folder / "Astra.Mixin-0.1.0";
        Value old = @base / "cli/Astra.Mixin.Cli.dll";
        Value mods = @base / "demo/mods";
        Value shop = (@base / "samples/Shop/Program.cs").ReadText();
        Value cases = Seq(
            Seq("original", shop, "18.00", Nil), Seq("price", shop.Replace("5m;", "6m;"), "21.20", Nil),
            Seq("version", shop, "18.00", Nil),
            Seq(
                "overload",
                shop.Replace("public decimal Quote(int", "public decimal Quote() => 0m; public decimal Quote(int"),
                "AM120", Nil),
            Seq("rename", shop.Replace("Quote(", "Cost("), "AM120", Nil),
            Seq("field", shop.Replace("Calls { get; private set; }", "Calls;"), "AM140", "MissingMethodException"),
            Seq("internal", shop.Replace("public int Calls", "internal int Calls"), "AM141", "MethodAccessException"));
        foreach (var (name, source, expected, previousError) in cases)
        {
            Value host = folder / name;
            host.MakeDirectory();
            Value version = (name == "version" ? "2.0.0.0" : "0.1.0.0");
            (host / "Program.cs").WriteText(source);
            (host / "Shop.csproj").WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <TargetFramework>net11.0</TargetFramework>\n    <AssemblyVersion>{version}</AssemblyVersion>\n    <ImplicitUsings>enable</ImplicitUsings>\n  </PropertyGroup>\n</Project>");
            Run(Seq("build", host, "-c", "Release", "--source", @base / "packages", "--disable-build-servers", "-m:1"));
            Value target = host / "bin/Release/net11.0/Shop.dll";
            Value before = target.ReadBytes();
            Value inputs = Seq(target, "--mods", mods);
            if (previousError.HasValue)
            {
                Run(Seq([old, "plan", .. inputs]));
                Run(Seq([old, "run", .. inputs]), code: 1, contains: Seq(previousError, "get_Calls"));
                Value diagnostic = Seq(expected, "shop.shipping", "get_Calls");
                Run(Seq([CURRENT, "plan", .. inputs]), code: 2, contains: diagnostic);
                Run(Seq([CURRENT, "weave", .. inputs, "--out", host / "output"]), code: 2, contains: diagnostic);
                if ((host / "output").Exists())
                {
                    throw Failure("Failed upgrade wrote an output folder");
                }
            }
            else
            {
                foreach (var cli in Seq(old, CURRENT))
                {
                    if (expected == "AM120")
                    {
                        Run(Seq([cli, "plan", .. inputs]), code: 2, contains: Seq(expected, "Quote"));
                    }
                    else
                    {
                        Run(Seq([cli, "plan", .. inputs]), contains: Seq("2 mods, 3 hooks"));
                        Run(Seq([cli, "run", .. inputs]), contains: Seq($"quantity=4 total={expected} calls=1"));
                    }
                }
            }
            if (target.ReadBytes() != before)
            {
                throw Failure("Input host modified");
            }
            Log($"PASS {name} -> {expected}");
        }
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("archive", help: "original Astra.Mixin-0.1.0.zip");
        using (var tmp = new Workspace(prefix: "astra-upgrade-"))
        {
            Check(parser.Parse(argv)["archive"], FilePath(tmp));
        }
        return 0;
    }
}
