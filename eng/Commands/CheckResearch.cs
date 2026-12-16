namespace Astra.Build;

internal static class CheckResearch
{
    internal const string Description = "Offline research probes. No change to the shipping framework or supported target frameworks.";

    internal static Value Exercise(Value work, Value options)
    {
        Value cli = Root / (options["bundle"].HasValue ? "cli" : "src/Astra.Mixin.Cli/bin/Release/net11.0") / "Astra.Mixin.Cli.dll";
        Value env = Merge(Variables(),
            Map(
                ("DOTNET_CLI_HOME", AsText(work / "home")), ("NUGET_PACKAGES", AsText(work / "cache")),
                ("UseSharedCompilation", "false"), ("DOTNET_NOLOGO", "1"), ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"),
                ("DOTNET_GENERATE_ASPNET_CERTIFICATE", "false"), ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "1")));
        Value feed = Root / (options["bundle"].HasValue ? "packages" : "artifacts/packages");
        Value sources = Seq("--source", feed);
        if (!options["bundle"].HasValue)
        {
            Value cache = FilePath(Variables().Get("NUGET_PACKAGES", Home / ".nuget/packages"));
            sources.Extend(Seq("--source", cache / "mono.cecil/0.11.6"));
        }
        Value current = FilePath(FindTool("dotnet")).Resolve();

        Value Run(Value args, Value sdk = default, Value codes = default)
        {
            if (sdk.IsNull) sdk = current;
            if (codes.IsNull) codes = Seq(0);
            Value result = Execute(
                Seq([sdk, .. args]), cwd: work,
                env: Merge(env, Map(("DOTNET_ROOT", AsText(sdk.Parent)), ("DOTNET_ROOT_X64", AsText(sdk.Parent)))),
                timeout: 180);
            Value text = ((result["stdout"] + result["stderr"])).Trim();
            Require(codes.Has(result["returncode"]), $"{args} exited {result["returncode"]}\n{text.Slice(-2000, Nil)}");
            return text;
        }

        Value Build(Value name, Value variant, Value tfm = default, Value sdk = default, Value package = default, Value incompatible = default)
        {
            if (tfm.IsNull) tfm = "net11.0";
            if (sdk.IsNull) sdk = current;
            if (incompatible.IsNull) incompatible = false;
            Value folder = work / variant / name;
            folder.MakeDirectory(parents: true);
            Copy(Root / "eng/research" / (name + ".cs"), folder / "Code.cs");
            Value output = ((name == "Rules" || tfm == "netstandard2.1") ? "Library" : "Exe");
            Value reference = (package.HasValue ? $"<PackageReference Include=\"{package}\" Version=\"[{BuildInfo.Version}]\" />" : "");
            Value project = folder / (name + ".csproj");
            project.WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>{tfm}</TargetFramework><OutputType>{output}</OutputType>\n    <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><LangVersion>latest</LangVersion>\n    <DefineConstants>$(DefineConstants);{variant}</DefineConstants>\n    <UseAppHost>false</UseAppHost><NuGetAudit>false</NuGetAudit>\n  </PropertyGroup>\n  <ItemGroup>{reference}</ItemGroup>\n</Project>");
            Value text = Run(
                Seq(["build", project, "-c", "Release", "--disable-build-servers", "-v:q", .. sources]), sdk: sdk,
                codes: (incompatible.HasValue ? Seq(1) : Seq(0)));
            if (incompatible.HasValue)
            {
                Require((text.Has("ASB001") && text.Has(tfm) && text.Has("net11.0") && !text.Has("CS0246")), text);
                return "ASB001";
            }
            return folder / "bin/Release" / tfm / (name + ".dll");
        }

        Value probe = Build("Probe", "PROBE", package: "Astra.Mixin.Runtime");
        Value rules = Build("Rules", "FIRST", package: "Astra.Mixin");
        Value update = Build("Rules", "NEXT", package: "Astra.Mixin");
        Value extension = Seq("--mod", rules, "--point", $"{probe}::UnitPricePoint");
        Value result = Map(("version", BuildInfo.Version), ("expressions", Map()), ("runtimes", Map()));
        foreach (var variant in Seq("BASE", "MOVED", "AMBIGUOUS", "BRANCH", "OTHER"))
        {
            Value game = Build("Shop", variant);
            Value accept = Seq("BASE", "MOVED").Has(variant);
            Value text = Run(Seq([cli, "plan", game, .. extension, "--json"]), codes: (accept.HasValue ? Seq(0) : Seq(2)));
            if (accept.HasValue)
            {
                Value hook = Collect(ParseJson(text)["Hooks"].Where(h => h["Point"] == "ModifyConstant")).First();
                Require((hook["Sites"] == 1 && Run(Seq([cli, "run", game, .. extension])).Has("quote=25 tick=11")), text);
                result["expressions"].Set(variant, hook["Offsets"]);
                if (variant == "BASE")
                {
                    Value status = Run(Seq(probe, game, rules, update));
                    Require(status.Has("PASS 14 released contexts"), status);
                    result.Set("sessions", status);
                    Log(status);
                }
            }
            else
            {
                Value count = (variant == "AMBIGUOUS" ? 2 : 0);
                Require((text.Has("AM131") && text.Has($"found {count},")), text);
                result["expressions"].Set(variant, Map(("blocked", "AM131"), ("candidates", count)));
            }
        }
        Log("PASS multiplication operand, reordered fee, ambiguity, branch and unrelated constant");

        void Target(Value tfm, Value sdk)
        {
            Value label = ("TARGET_" + tfm.Upper().Replace(".", "_"));
            Value image = Build("Shop", label, tfm, sdk);
            Value original = Hash(image.ReadBytes());
            Value info = Map(("sdk", Run(Seq("--version"), sdk: sdk)), ("input", original));
            result["runtimes"].Set(tfm, info);
            if (tfm != "net11.0")
            {
                info.Set("officialPackage", Build("Rules", label, tfm, sdk, "Astra.Mixin", incompatible: true));
            }
            Value args = Seq([image, .. extension]);
            Value output = work / label / "export";
            Value verify = (options["verifier"].HasValue ? Seq("--verify-il", options["verifier"].Resolve()) : Seq());
            Value log = Run(Seq([cli, "weave", .. args, "--out", output, .. verify]));
            info.Set("verifiedExport", verify.HasValue);
            if (tfm == "netstandard2.1")
            {
                info.Set("desktopSession", Run(Seq(probe, image, rules, update)));
            }
            else
            {
                info.Set("original", Run(Seq(image), sdk: sdk));
                info.Set("astra", Run(Seq([cli, "run", .. args])));
                Require((info["original"].Has("quote=15 tick=1") && info["astra"].Has("runtime=11.") &&
                        info["astra"].Has("quote=25 tick=11")),
                    info);
                Require((output / "Shop.runtimeconfig.json").ReadBytes() == image.WithSuffix(".runtimeconfig.json").ReadBytes(),
                    "runtime configuration changed");
                Value native = Run(Seq(output / "Shop.dll"), sdk: sdk, codes: Seq(0, 72));
                if (tfm == "net11.0")
                {
                    Require((native.Has("quote=25 tick=11") && !log.Has("--fx-version")), native);
                }
                else
                {
                    Require((native.Has("error=System.IO.FileNotFoundException") && native.Has("System.Runtime, Version=11.")), native);
                    Value version = ParseJson(Run(Seq(cli, "--version", "--json")))["Runtime"];
                    Require(log.Has($"dotnet --fx-version {version} Shop.dll"), log);
                    info.Set("forcedRuntimeExport", Run(Seq("--fx-version", version, output / "Shop.dll")));
                    Require(info["forcedRuntimeExport"].Has("quote=25 tick=11"), info);
                }
                info.Set("originalRuntimeExport", native);
            }
            Require(original == Hash(image.ReadBytes()), "game changed");
            Log($"PASS {tfm} {info}");
        }

        Target("net11.0", current);
        foreach (var major in Seq(8, 10))
        {
            Value sdk = options[("sdk" + AsText(major))];
            if (sdk.HasValue)
            {
                sdk = sdk.Resolve();
                Require(Truthy(Run(Seq("--version"), sdk: sdk).StartsWith((AsText(major) + "."))), $"Wrong SDK {sdk}");
                Target($"net{major}.0", sdk);
                if (major == 8)
                {
                    Target("netstandard2.1", sdk);
                }
            }
        }
        return result;
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", flag: true);
        foreach (var major in Seq(8, 10))
        {
            parser.Add($"--sdk{major}", help: $"optional .NET {major} dotnet executable");
        }
        parser.Add("--verifier");
        parser.Add("--report");
        Value opts = parser.Parse(argv);
        Value data = default;
        using (var folder = new Workspace(prefix: "astra-lab-"))
        {
            data = Exercise(FilePath(folder).Resolve(), opts);
        }
        if (opts["report"].HasValue)
        {
            using (var stream = new NewFile(opts["report"]))
            {
                stream.Write(Json(data, pretty: true, unicode: true));
                stream.Write("\n");
            }
        }
        return 0;
    }
}
