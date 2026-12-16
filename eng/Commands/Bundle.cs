namespace Astra.Build;

internal static class Bundle
{
    internal const string Description = "Create a portable release zip using Release outputs and offline build dependencies.";

    internal static int Start(string[] argv)
    {
        Value root = Root;
        Value version = ReadXml(root / "Directory.Build.props").FindText("PropertyGroup/Version");
        Value packageId = $"Astra.Mixin-{version}";
        var parser = new Arguments(Description);
        parser.Add(
            "--output-dir",
            help: "directory for a new ZIP and checksum, existing archives are never replaced",
            fallback: root / "artifacts");
        Value destination = parser.Parse(argv)["output_dir"];
        destination.MakeDirectory(parents: true, existOk: true);
        Value archive = destination / (packageId + ".zip");
        Value sidecar = archive.WithSuffix(".zip.sha256");
        if ((archive.Exists() || sidecar.Exists()))
        {
            throw new ArgumentException($"Preserving the release or checksum in {destination}. Use --output-dir with a fresh directory.");
        }
        Value cache = FilePath(Variables().Get("NUGET_PACKAGES", Home / ".nuget/packages"));
        Value output = BuildInfo.Release;
        Value inputs = Map();

        void Collect(Value folder, Value source)
        {
            Value path = FilePath(source);
            if (!path.IsFile())
            {
                throw Failure(path);
            }
            Value name = PosixPath((FilePath(folder) / path.Name).Posix());
            if (inputs.Has(name))
            {
                throw Failure($"Duplicate entry {name}");
            }
            inputs.Set(name, path);
        }

        foreach (var part in Seq(
            ".gitignore", "global.json", "Directory.Build.props", "Astra.Mixin.slnx", "Check-Windows.cmd", "New-Mod.cmd",
            "README.md", "README.zh-CN.md", "LICENSE", "THIRD-PARTY-NOTICES.md"))
        {
            Collect("", root / part);
        }
        Collect(".github/workflows", root / ".github/workflows/verify.yml");
        Collect("eng", root / "eng/frozen-1.0.json");
        foreach (var schema in Ordered((root / "docs/schemas").Glob("*.schema.json")))
        {
            Collect("docs/schemas", schema);
        }
        foreach (var pattern in Seq("Stress-v*.json", "Compatibility-v*.json"))
        {
            foreach (var report in Ordered((root / "docs").Glob(pattern)))
            {
                Collect("docs", report);
            }
        }
        foreach (var folder in Seq("src", "tests", "samples", "docs", "eng"))
        {
            foreach (var path in Ordered((root / folder).Recursive("*")))
            {
                if (path.IsRelativeTo(root / "samples/OpenRA"))
                {
                    continue;
                }
                if (path.IsRelativeTo(root / "samples/Oligopoly/Game"))
                {
                    continue;
                }
                if (Truthy(Distinct(Seq("bin", "obj")).Intersection(path.RelativeTo(root).Parts)))
                {
                    continue;
                }
                if ((path.IsFile() &&
                    (Seq(".cs", ".csproj", ".targets", ".md").Has(path.Suffix) ||
                    (folder == "docs" && path.Match("Audit-v*.html")))))
                {
                    Collect(path.Parent.RelativeTo(root), path);
                }
            }
        }

        foreach (var project in Seq("Astra.Mixin", "Astra.Mixin.Weaver", "Astra.Mixin.Runtime", "Astra.Mixin.Cli"))
        {
            Collect("packages", root / "artifacts/packages" / $"{project}.{version}.nupkg");
        }
        Collect("packages", cache / "mono.cecil/0.11.6/mono.cecil.0.11.6.nupkg");
        Collect("packages", BuildDependencies.CompositionPackage());
        Value published = root / "src/Astra.Mixin.Cli" / output / "publish";
        foreach (var path in Ordered(published.Entries()))
        {
            if (Seq(".dll", ".json").Has(path.Suffix))
            {
                Collect("cli", path);
            }
        }
        if (!inputs.Has("cli/Astra.Mixin.Cli.dll"))
        {
            throw Failure("Run dotnet pack before bundling.");
        }
        foreach (var filename in Seq("Orchard.dll", "Orchard.deps.json", "Orchard.runtimeconfig.json"))
        {
            Collect("demo/orchard", root / "samples/Orchard" / output / filename);
        }
        foreach (var filename in Seq("FarmStand.dll", "FarmStand.deps.json", "FarmStand.runtimeconfig.json"))
        {
            Collect("demo/farmstand", root / "samples/FarmStand" / output / filename);
        }
        foreach (var mod in Seq("Contracts", "Ledger", "Receipt"))
        {
            Value folder = (mod == "Contracts" ? "demo/farmstand" : "demo/farmstand/mods");
            Collect(folder, root / "samples/FarmStandMods" / mod / output / $"FarmStand.{mod}.dll");
        }
        foreach (var filename in Seq("Shop.dll", "Shop.deps.json", "Shop.runtimeconfig.json"))
        {
            Collect("demo", root / "samples/Shop" / output / filename);
        }
        foreach (var mod in Seq("Shipping", "Discount"))
        {
            Collect("demo/mods", root / "samples" / mod / output / (mod + ".dll"));
        }

        foreach (var name in Seq("Bakery.dll", "Bakery.runtimeconfig.json", "Bakery.deps.json"))
        {
            Collect("demo/bakery", root / "samples/Bakery" / output / name);
        }
        Collect("demo/bakery/mods", root / "samples/BakeryPromo" / output / "BakeryPromo.dll");
        Collect("demo/diagnostics", root / "samples/PlanStats" / output / "PlanStats.dll");

        Value climb = root / "samples/Climb";
        foreach (var name in Seq("Climb.App.dll", "Climb.App.runtimeconfig.json", "Climb.App.deps.json"))
        {
            Collect("demo/climb", climb / "App" / output / name);
        }
        foreach (var mod in Seq("Bonus", "Event"))
        {
            Collect("demo/climb/mods", climb / mod / output / $"Climb.{mod}.dll");
        }

        Value workshop = root / "samples/Workshop";
        foreach (var suffix in Seq(".dll", ".deps.json", ".runtimeconfig.json"))
        {
            Collect("demo/workshop", workshop / "App" / output / ("Workshop.App" + suffix));
        }
        Collect("demo/workshop/mods", workshop / "Rules" / output / "Workshop.Rules.dll");

        Value generic = root / "samples/Generic";
        foreach (var part in Seq("App", "Broken"))
        {
            foreach (var suffix in Seq(".dll", ".deps.json", ".runtimeconfig.json"))
            {
                Collect(("demo/generic/" + part.Lower()), generic / part / output / ("Generic.App" + suffix));
            }
        }
        Collect("demo/generic/mods", generic / "Rules" / output / "Generic.Rules.dll");

        Value beacon = root / "samples/Beacon";
        foreach (var suffix in Seq(".dll", ".deps.json", ".runtimeconfig.json"))
        {
            Collect("demo/beacon", beacon / "App" / output / ("Beacon.App" + suffix));
        }
        Collect("demo/beacon/mods", beacon / "Rules" / output / "Beacon.Rules.dll");
        Collect("demo/beacon/policy", beacon / "Policy" / output / "Beacon.Policy.dll");

        Value twin = root / "samples/Twin";
        foreach (var part in Seq("App", "Broken"))
        {
            foreach (var suffix in Seq(".dll", ".deps.json", ".runtimeconfig.json"))
            {
                Collect(("demo/twin/" + part.Lower()), twin / part / output / ("Twin.App" + suffix));
            }
        }
        Collect("demo/twin/mods", twin / "Rules" / output / "Twin.Rules.dll");

        Value studio = root / "samples/Studio";
        foreach (var suffix in Seq(".dll", ".deps.json", ".runtimeconfig.json"))
        {
            Collect("demo/studio", studio / "App" / output / ("Studio.App" + suffix));
        }
        foreach (var part in Seq("Markers", "Overlap", "Review", "Reversed"))
        {
            Value folder = (part == "Markers" ? "mods" : part.Lower());
            Collect(("demo/studio/" + folder), studio / part / output / "Studio.Markers.dll");
        }

        Value station = root / "samples/Station";
        foreach (var part in Seq("Dev", "Ship", "Upgrade"))
        {
            foreach (var suffix in Seq(".dll", ".runtimeconfig.json", ".deps.json"))
            {
                Collect(("demo/station/" + part.Lower()), station / part / output / ("Station.App" + suffix));
            }
        }
        Collect("demo/station/mods", station / "Promo" / output / "Station.Promo.dll");
        Collect("samples/Station/Promo", station / "Promo/ship.astra-map.json");

        Value signal = root / "samples/Signal";
        foreach (var suffix in Seq(".dll", ".runtimeconfig.json", ".deps.json"))
        {
            Collect("demo/signal", signal / "App" / output / ("Signal.App" + suffix));
        }
        Collect("demo/signal/mods", signal / "Rules" / output / "Signal.Rules.dll");

        Value receipt = root / "samples/Receipt";
        foreach (var suffix in Seq(".dll", ".runtimeconfig.json", ".deps.json"))
        {
            Collect("demo/receipt", receipt / "App" / output / ("Receipt.App" + suffix));
        }
        Collect("demo/receipt/mods", receipt / "Rules" / output / "Receipt.Rules.dll");
        Collect("demo/receipt/points", receipt / "Points" / output / "Receipt.Points.dll");

        Value pulse = root / "samples/Pulse";
        foreach (var suffix in Seq(".dll", ".runtimeconfig.json", ".deps.json"))
        {
            Collect("demo/pulse", pulse / "App" / output / ("Pulse.App" + suffix));
        }
        foreach (var mod in Seq("Guard", "Scale", "Stats", "Tariff", "Fixed"))
        {
            Collect((mod == "Fixed" ? "demo/pulse/conflict" : "demo/pulse/mods"), pulse / mod / output / $"Pulse.{mod}.dll");
            Collect("demo/pulse/profile", pulse / mod / output / $"Pulse.{mod}.dll");
        }
        foreach (var profileFile in Ordered((pulse / "Profiles").Glob("*.json")))
        {
            Collect("samples/Pulse/Profiles", profileFile);
            Collect("demo/pulse/profile", profileFile);
        }

        Value parcel = root / "samples/Parcel";
        foreach (var name in Seq("Parcel.Desk.dll", "Parcel.Desk.runtimeconfig.json", "Parcel.Desk.deps.json"))
        {
            Collect("demo/parcel", parcel / "Desk" / output / name);
        }
        foreach (var mod in Seq("Member", "Allowance"))
        {
            Collect("demo/parcel/mods", parcel / mod / output / $"Parcel.{mod}.dll");
        }

        Value roastery = root / "samples/Roastery";
        foreach (var name in Seq("Roastery.App.dll", "Roastery.App.runtimeconfig.json", "Roastery.App.deps.json"))
        {
            Collect("demo/roastery", roastery / "App" / output / name);
        }
        foreach (var mod in Seq("Rates", "Labels"))
        {
            Collect("demo/roastery/mods", roastery / mod / output / $"Roastery.{mod}.dll");
        }
        Collect("demo/roastery/extra", roastery / "Exact" / output / "Roastery.Exact.dll");

        Value library = root / "samples/Library";
        foreach (var name in Seq("Library.App.dll", "Library.App.runtimeconfig.json", "Library.App.deps.json", "Library.Core.dll"))
        {
            Collect("demo/library", library / "App" / output / name);
        }
        foreach (var mod in Seq("Fees", "Loans"))
        {
            Collect("demo/library/mods", library / mod / output / $"Library.{mod}.dll");
        }

        Value ledger = root / "samples/Ledger";
        foreach (var name in Seq("Ledger.App.dll", "Ledger.App.runtimeconfig.json", "Ledger.App.deps.json"))
        {
            Collect("demo/ledger", ledger / "App" / output / name);
        }
        foreach (var mod in Seq("Bonus", "Pair"))
        {
            Collect("demo/ledger/mods", ledger / mod / output / $"Ledger.{mod}.dll");
        }
        foreach (var mod in Seq("Rewards", "Promo", "Rate"))
        {
            Collect("demo/rewards/mods", ledger / mod / output / $"Ledger.{mod}.dll");
        }
        Collect("demo/rewards/lib", ledger / "Api" / output / "Ledger.Api.dll");

        Value notebook = root / "samples/Notebook";
        foreach (var name in Seq("Notebook.App.dll", "Notebook.App.runtimeconfig.json", "Notebook.App.deps.json"))
        {
            Collect("demo/notebook", notebook / "App" / output / name);
        }
        Collect("demo/notebook/mods", notebook / "Journal" / output / "Notebook.Journal.dll");

        Value printlab = root / "samples/PrintLab";
        foreach (var variant in Seq("App", "Changed", "Partial"))
        {
            foreach (var name in Seq("PrintLab.App.dll", "PrintLab.App.runtimeconfig.json", "PrintLab.App.deps.json"))
            {
                Collect(("demo/printlab/" + variant.Lower()), printlab / variant / output / name);
            }
        }
        Collect("demo/printlab/mods", printlab / "Offer" / output / "PrintLab.Offer.dll");

        Value transit = root / "samples/Transit";
        foreach (var variant in Seq("App", "Renamed", "Both", "Missing"))
        {
            foreach (var name in Seq("Transit.App.dll", "Transit.App.runtimeconfig.json", "Transit.App.deps.json"))
            {
                Collect(("demo/transit/" + variant.Lower()), transit / variant / output / name);
            }
        }
        Collect("demo/transit/mods", transit / "Pass" / output / "Transit.Pass.dll");

        Value market = root / "samples/Market";
        foreach (var name in Seq(
            "Market.App.dll", "Market.App.runtimeconfig.json", "Market.App.deps.json", "Market.Catalog.dll",
            "Market.Pricing.dll"))
        {
            Collect("demo/market", market / "App" / output / name);
        }
        Collect("demo/market/mods", market / "Promo" / output / "Market.Promo.dll");
        Collect("demo/market/lib", market / "Rules" / output / "Market.Rules.dll");
        foreach (var plugin in Seq("Standard", "Flash", "Fee", "Promo"))
        {
            Collect("demo/market/profiles", market / plugin / output / $"Market.{plugin}.dll");
        }
        foreach (var profile in Ordered((market / "Profiles").Glob("*.json")))
        {
            Collect("demo/market/profiles", profile);
            Collect("samples/Market/Profiles", profile);
        }

        Collect("samples/OrchardMods", root / "samples/OrchardMods/Play.cmd");
        foreach (var filename in Seq("Directory.Build.props", "Oligopoly-Lab.slnx", "Play.cmd"))
        {
            Collect("samples/Oligopoly", root / "samples/Oligopoly" / filename);
        }
        foreach (var filename in BundleOpenra.SAMPLE_FILES)
        {
            Collect(FilePath("samples/OpenRA") / FilePath(filename).Parent, root / "samples/OpenRA" / filename);
        }
        foreach (var filename in Seq("Directory.Build.props", "NuGet.Config", "UpgradeLab.slnx", "Rehearse.proj", "Start.cmd"))
        {
            Collect("samples/UpgradeLab", root / "samples/UpgradeLab" / filename);
        }

        Value manifest = Seq();
        using (var bundle = new Archive(archive, create: true))
        {
            foreach (var (name, path) in Ordered(inputs.Items()))
            {
                Value data = path.ReadBytes();
                manifest.Add($"{Hash(data)}  {name}\n");
                bundle.WriteEntry(((packageId + "/") + name), data);
            }
            bundle.WriteEntry((packageId + "/SHA256SUMS"), JoinText(manifest));
        }

        using (var stream = new NewFile(sidecar))
        {
            stream.Write($"{Hash(archive.ReadBytes())}  {archive.Name}\n");
        }
        Log($"{archive} | {inputs.Length} files + hashes | {archive.StSize:N0} bytes");
        return 0;
    }
}
