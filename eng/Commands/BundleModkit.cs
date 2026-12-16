namespace Astra.Build;

internal static class BundleModkit
{
    internal const string Description = "Make an editable, offline orchard kit from the release CLI and the contract package.";

    internal static void Prepare(Value kit, Value bundle)
    {
        Value release = BuildInfo.Release;
        Value cli = (bundle.HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / release / "publish");
        Value game = (bundle.HasValue ? Root / "demo/orchard" : Root / "samples/Orchard" / release);
        Value packages = Root / (bundle.HasValue ? "packages" : "artifacts/packages");
        Value examples = Root / "samples/OrchardMods";
        foreach (var folder in Seq("cli", "demo/orchard", "packages", "docs"))
        {
            (kit / folder).MakeDirectory(parents: true);
        }
        foreach (var p in cli.Entries())
        {
            if (Seq(".dll", ".json").Has(p.Suffix))
            {
                Copy(p, kit / "cli");
            }
        }
        foreach (var suffix in Seq(".dll", ".runtimeconfig.json", ".deps.json"))
        {
            Copy(game / ("Orchard" + suffix), kit / "demo/orchard");
        }
        Copy(packages / $"Astra.Mixin.{BuildInfo.Version}.nupkg", kit / "packages");
        foreach (var name in Seq("New-Mod.cmd", "LICENSE", "THIRD-PARTY-NOTICES.md", "docs/GameMods.md"))
        {
            Copy(Root / name, kit / name);
        }

        // Keep references to full-release examples readable in the smaller orchard kit.
        Value guide = kit / "docs/GameMods.md";
        Value text = Substitute("\\[([^\\]]+)\\]\\((?:\\.\\./samples/OpenRA/|API\\.md|Tutorial)[^)]*\\)", "\\1（见完整发行包）", guide.ReadText());
        guide.WriteText(text, lf: true);
        Copy(examples / "Play.cmd", kit);
        Value readme = (examples / "README.md").ReadText().Replace("../../docs/", "docs/");
        foreach (var (folder, plugin, selector, source, mode, options) in Seq(
            Seq(
                "Apples", "farm.apples", "Orchard.Rewards::OpenCrate()", "AppleRewards.cs", "rewards",
                Seq("--call", "1", "--modify-arg", "1", "--by-id")),
            Seq("Basket", "farm.route", "Orchard.Basket::Collect(int)", "BasketRules.cs", "round", Seq("--call", "3")),
            Seq("Festival", "farm.gift", "Orchard.Festival::Reward()", "FestivalGift.cs", "round", Seq("--optional"))))
        {
            Execute(
                Seq(["dotnet", "cli/Astra.Mixin.Cli.dll", "new", plugin, "--game", "demo/orchard/Orchard.dll", "--target", selector, "--out", folder, .. options]),
                cwd: kit, check: true, timeout: 60);
            Value project = kit / folder;
            Copy(examples / source, project / "Mixin.cs");
            text = (project / "Mod.csproj").ReadText();
            Require((text.Has($"[{BuildInfo.Version}]") && text.Has(" --</RunArguments>")), "unexpected generated project");
            (project / "Mod.csproj").WriteText(text.Replace(" --</RunArguments>", $" -- {mode}</RunArguments>"), lf: true);
            (project / "README.md").WriteText($"# {plugin}\n\n修改 [Mixin.cs](Mixin.cs)，双击 Start.cmd 或运行 `dotnet run -c Release`。三个 Mod 一起运行请用上级目录的 Play.cmd。\n",
                lf: true);
            readme = readme.Replace($"]({source})", $"]({folder}/Mixin.cs)");
        }
        (kit / "README.md").WriteText(readme, lf: true);
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", help: "use the extracted release", flag: true);
        parser.Add("--output-dir", fallback: Root / "artifacts");
        Value args = parser.Parse(argv);
        args["output_dir"].MakeDirectory(parents: true, existOk: true);
        Value target = args["output_dir"] / $"Astra-ModKit-{BuildInfo.Version}.zip";
        Value checksum = target.WithSuffix(".zip.sha256");
        if ((target.Exists() || checksum.Exists()))
        {
            throw new ArgumentException("Use an empty output directory. Existing archives are preserved.");
        }
        using (var scratch = new Workspace(prefix: "astra-orchard-"))
        {
            Value kit = FilePath(scratch) / target.Stem;
            Prepare(kit, args["bundle"]);
            using (var archive = new Archive(target, create: true))
            {
                foreach (var @file in Ordered(kit.Recursive("*")))
                {
                    if (@file.IsFile())
                    {
                        archive.Write(@file, @file.RelativeTo(kit.Parent).Posix());
                    }
                }
            }
        }
        using (var f = new NewFile(checksum))
        {
            f.Write((((Hash(target.ReadBytes()) + "  ") + target.Name) + "\n"));
        }
        Log(target);
        return 0;
    }
}
