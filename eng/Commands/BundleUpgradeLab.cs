namespace Astra.Build;

internal static class BundleUpgradeLab
{
    internal const string Description = "Bundle the editable two-version lab. Supply the locally built trial feed and the original preview.3 ZIP.";

    internal static readonly Value BASELINE = "1.0.0-preview.3";
    internal static readonly Value TRIAL = "1.0.0-rc.1";
    internal static readonly Value FOLDER = "Astra-UpgradeLab";

    internal static void Bundle(Value previous, Value feed, Value output)
    {
        Require(CheckPrevious.PinnedVersion(previous) == BASELINE, "Use the original preview.3 ZIP");
        Value checksum = output.WithSuffix((output.Suffix + ".sha256"));
        Require((!output.Exists() && !checksum.Exists()), "Choose a new ZIP path");
        Value files = Map();
        Value source = Root / "samples/UpgradeLab";
        foreach (var pattern in Seq("*.proj", "*.slnx", "*.props", "*.cmd", "*.Config", "*.md", "*/*.cs", "*/*.csproj"))
        {
            foreach (var path in source.Glob(pattern))
            {
                Value relative = path.RelativeTo(source);
                if ((!Seq("Stable", "Changed", "Renamed", "Runner", "Plugin").Has(relative.Parts[0]) && relative.Parts.Length > 1))
                {
                    continue;
                }
                files.Set(relative.Posix(), path.ReadBytes());
            }
        }
        using (var archive = new Archive(previous))
        {
            Value prefix = $"Astra.Mixin-{BASELINE}/";
            foreach (var name in archive.Names())
            {
                Value relative = name.RemovePrefix(prefix);
                if ((relative.StartsWith("cli/") ||
                    Seq("global.json", "THIRD-PARTY-NOTICES.md", "packages/mono.cecil.0.11.6.nupkg").Has(relative)))
                {
                    files.Set(relative, archive.ReadEntry(name));
                }
            }
            foreach (var lib in CheckUpgradeLab.LIBS)
            {
                Value key = $"packages/{lib}.{BASELINE}.nupkg";
                files.Set(key, archive.ReadEntry((prefix + key)));
            }
        }
        foreach (var lib in CheckUpgradeLab.LIBS)
        {
            Value package = feed / $"{lib}.{TRIAL}.nupkg";
            using (var archive = new Archive(package))
            {
                Value metadata = ParseXml(archive.ReadEntry($"{lib}.nuspec")).Find("{*}metadata");
                Require((metadata.FindText("{*}id") == lib && metadata.FindText("{*}version") == TRIAL),
                    $"Wrong trial package {package.Name}");
                Require(archive.ReadEntry($"lib/net11.0/{lib}.dll") != files[$"cli/{lib}.dll"],
                    "Trial must contain newly built assemblies");
            }
            files.Set(("packages/" + package.Name), package.ReadBytes());
        }
        files.Set("SHA256SUMS", JoinText(Collect(Ordered(files.Items()).Select(pair0 => $"{Hash(pair0[1])}  {pair0[0]}\n"))).Encode());
        Value data = default;
        using (var directory = new Workspace(prefix: "astra trial "))
        {
            Value scratch = FilePath(directory);
            Value candidate = scratch / "candidate.zip";
            using (var archive = new Archive(candidate, create: true))
            {
                foreach (var (name, content) in Ordered(files.Items()))
                {
                    archive.WriteEntry(((FOLDER + "/") + name), content);
                }
            }
            using (var archive = new Archive(candidate))
            {
                Require((archive.VerifyEntries().IsNull && Distinct(archive.Names().Select(n => n.Lower())).Length == files.Length),
                    "Invalid archive or case-insensitive filename collision");
                archive.ExtractTo(scratch);
            }
            Value project = scratch / FOLDER;
            Require(files.Items().All(pair0 => (project / pair0[0]).ReadBytes() == pair0[1]), "Readback mismatch");
            Execute(Seq("dotnet", "msbuild", "Rehearse.proj", "-nologo", "-m:1", "-v:minimal"), cwd: project, timeout: 420, check: true);
            data = candidate.ReadBytes();
        }
        using (var stream = new NewFile(output))
        {
            stream.Write(data);
        }
        using (var stream = new NewFile(checksum))
        {
            stream.Write($"{Hash(data)}  {output.Name}\n");
        }
        Log($"PASS offline rehearsal from {output.Name} ({files.Length} files)");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("previous");
        parser.Add("--trial-packages", required: true, help: "trusted local RC1 rehearsal packages");
        parser.Add("--output", required: true);
        Value args = parser.Parse(argv);
        Bundle(args["previous"], args["trial_packages"], args["output"]);
        return 0;
    }
}
