namespace Astra.Build;

internal static class BundleOpenra
{
    internal const string Description = "Package editable OpenRA scenarios, excluding game content, settings, captures and local mods.";

    internal static readonly Value SAMPLE_FILES = Seq(
        "README.md", "OpenRA-Lab.slnx", "Directory.Build.props", "Play.cmd", "New-Mod.cmd", "Offline/Offline.csproj",
        "Offline/Program.cs", "Headless/Headless.csproj", "Headless/DisplayAdapter.cs", "DoubleOre/DoubleOre.csproj",
        "DoubleOre/Mixin.cs", "Storage/Storage.csproj", "Storage/Mixin.cs", "Capacity/Capacity.csproj",
        "Capacity/Mixin.cs", "CapacityLog/CapacityLog.csproj", "CapacityLog/Mixin.cs", "Client.cmd", "Play-Solo.cmd",
        "New-Client-Mod.cmd", "ClientTest/Project.props", "ClientTest/ClientTest.csproj", "ClientTest/Scenario.cs",
        "PowerPlant/PowerPlant.csproj", "PowerPlant/Mixin.cs", "ClientTest/PriceTrace.cs", "GridFee/GridFee.csproj",
        "GridFee/Mixin.cs", "EarlyFee/EarlyFee.csproj", "FixedPrice/FixedPrice.csproj", "FixedPrice/Mixin.cs",
        "Check-Prices.cmd", "Play-Stack.cmd");

    internal static void Package(Value bundle, Value folder)
    {
        Value cli = (bundle.HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli/bin/Release/net11.0/publish");
        Value feed = Root / (bundle.HasValue ? "packages" : "artifacts/packages");
        Value inputs = FromPairs(SAMPLE_FILES.Select(name => Seq(name, Root / "samples/OpenRA" / name)));
        inputs.Set("THIRD-PARTY-NOTICES.md", Root / "THIRD-PARTY-NOTICES.md");
        inputs.Set("LICENSE", Root / "LICENSE");
        foreach (var entry in cli.Entries())
        {
            if ((Truthy(entry.Name.StartsWith(Seq("Astra.Mixin.", "Mono.Cecil."))) && Seq(".dll", ".json").Has(entry.Suffix)))
            {
                inputs.Set(("cli/" + entry.Name), entry);
            }
        }
        Value name = $"Astra.Mixin.{BuildInfo.Version}.nupkg";
        inputs.Set(("packages/" + name), feed / name);
        folder.MakeDirectory(parents: true, existOk: true);
        Value target = folder / $"Astra-OpenRA-Lab-{BuildInfo.Version}.zip";
        Value checksum = target.WithSuffix(".zip.sha256");
        if ((target.Exists() || checksum.Exists()))
        {
            throw Failure("Use --output-dir with a fresh folder. Existing archives are preserved.");
        }
        Value data = FromPairs(inputs.Items().Select(pair0 => Seq(pair0[0], pair0[1].ReadBytes())));
        if ((!data.Has("cli/Astra.Mixin.Cli.dll") || !data["Directory.Build.props"].Has(BuildInfo.Version.Encode())))
        {
            throw Failure("Check the published CLI and the sample package version.");
        }
        using (var archive = new Archive(target, create: true))
        {
            foreach (var item42 in Ordered(data.Items()))
            {
                (name, Value content) = item42;
                archive.WriteEntry(("Astra-OpenRA-Lab/" + name), content);
            }
        }
        using (var stream = new NewFile(checksum))
        {
            stream.Write($"{Hash(target.ReadBytes())}  {target.Name}\n");
        }
        Log($"{target} | {inputs.Length} files | {target.StSize:N0} bytes");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", help: "use an extracted release", flag: true);
        parser.Add("--output-dir", fallback: Root / "artifacts");
        Value args = parser.Parse(argv);
        Package(args["bundle"], args["output_dir"]);
        return 0;
    }
}
