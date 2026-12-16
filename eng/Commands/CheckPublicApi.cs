namespace Astra.Build;

internal static class CheckPublicApi
{
    internal const string Description = "Verify the public API from an isolated NuGet consumer and compare the actual shipped assemblies.";

    internal static readonly Value LIBRARIES = Seq("Astra.Mixin", "Astra.Mixin.Weaver", "Astra.Mixin.Runtime");
    internal static readonly Value CLI = "Astra.Mixin.Cli";

    internal static void Check(Value work, Value bundle)
    {
        Value packages = Root / (bundle.HasValue ? "packages" : "artifacts/packages");
        Value cli = (bundle.HasValue ? Root / "cli" : Root / "src" / CLI / BuildInfo.Release / "publish");
        Value cache = FilePath(Variables().Get("NUGET_PACKAGES", Home / ".nuget/packages"));
        Value feed = work / "feed";
        feed.MakeDirectory();
        Value cecil = "mono.cecil.0.11.6.nupkg";
        Copy((bundle.HasValue ? packages : cache / "mono.cecil/0.11.6") / cecil, feed);
        Value snapshot = (Root / "docs/PublicAPI.md").ReadBytes();
        foreach (var name in Seq([.. LIBRARIES, CLI]))
        {
            Value package = FilePath(Copy(packages / $"{name}.{BuildInfo.Version}.nupkg", feed));
            using (var archive = new Archive(package))
            {
                Require(archive.ReadEntry("docs/PublicAPI.md") == snapshot, $"{name} ships a stale API list");
                if (BuildInfo.Version != CheckFreeze.BASELINE["reference"])
                {
                    Value metadata = ParseXml(archive.ReadEntry((name + ".nuspec"))).Find("{*}metadata");
                    Value licenseNode = metadata.Find("{*}license");
                    Require((!licenseNode.IsNull && licenseNode.Get("type") == "expression" && licenseNode.Text == "MIT"),
                        $"{name} must declare the MIT license");
                    foreach (var @file in Seq(
                        "LICENSE", "README.md", "README.zh-CN.md", "docs/Tutorial.md", "docs/Tutorial.zh-CN.md",
                        "docs/AuthorGuide.md", "docs/MixinParity.md", "docs/MixinParity.en.md", "docs/Signatures.md",
                        "docs/Signatures.zh-CN.md", "docs/Expressions.md", "docs/Expressions.zh-CN.md",
                        "docs/Members.md", "docs/Members.zh-CN.md"))
                    {
                        Require(archive.ReadEntry(@file) == (Root / @file).ReadBytes(), $"{name} ships a stale {@file}");
                    }
                    if (name == "Astra.Mixin")
                    {
                        Value members = ParseXml(archive.ReadEntry("lib/net11.0/Astra.Mixin.xml")).Find("members");
                        Value documented = Distinct(members.Where(m => !m.Find("summary").IsNull).Select(m => m.Get("name")));
                        Require(
                            Distinct(Seq(
                                    "T:Astra.Mixin.ModifyReturnValueAttribute", "P:Astra.Mixin.ShareAttribute.Namespace",
                                    "P:Astra.Mixin.LocalCaptureAttribute.Writable", "F:Astra.Mixin.At.InvokeAssign",
                                    "T:Astra.Mixin.ExpressionAttribute", "T:Astra.Mixin.UniqueAttribute",
                                    "T:Astra.Mixin.MixinInterfaceAttribute")) <= documented,
                            "Missing author documentation in the contract package");
                        Log($"PASS packaged XML summaries for {documented.Length} declarations");
                    }
                }
                if (name == CLI)
                {
                    foreach (var tool in Seq([.. LIBRARIES, CLI]))
                    {
                        Value filename = (tool + ".dll");
                        Require(archive.ReadEntry(("tools/net11.0/any/" + filename)) == (cli / filename).ReadBytes(),
                            $"{filename} differs between dotnet tool and portable CLI");
                    }
                }
                else
                {
                    Require(archive.ReadEntry($"lib/net11.0/{name}.dll") == (cli / (name + ".dll")).ReadBytes(),
                        $"{name} differs between NuGet library and CLI");
                }
            }
        }
        Log($"PASS {BuildInfo.Version} library packages, tool and portable CLI carry identical core DLLs and API lists");

        // Reuse the same reflection + Roslyn contract as the source tests. Reference
        // only Runtime so a broken transitive package dependency also fails this check.
        Copy(Root / "global.json", work);
        Copy(Root / "tests/Astra.Mixin.Tests/PublicApi.cs", work);
        (work / "PublicAPI.md").WriteBytes(snapshot);
        (work / "NuGet.Config").WriteText("<configuration><packageSources><clear/><add key=\"offline\" value=\"feed\"/></packageSources></configuration>");
        (work / "Consumer.csproj").WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <TargetFramework>net11.0</TargetFramework>\n    <ImplicitUsings>enable</ImplicitUsings>\n    <Nullable>enable</Nullable>\n    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Astra.Mixin.Runtime\" Version=\"[{BuildInfo.Version}]\" />\n    <Reference Include=\"Microsoft.CodeAnalysis\" HintPath=\"$(MSBuildToolsPath)/Roslyn/bincore/Microsoft.CodeAnalysis.dll\" />\n    <Reference Include=\"Microsoft.CodeAnalysis.CSharp\" HintPath=\"$(MSBuildToolsPath)/Roslyn/bincore/Microsoft.CodeAnalysis.CSharp.dll\" />\n    <EmbeddedResource Include=\"PublicAPI.md\" LogicalName=\"PublicAPI.md\" />\n  </ItemGroup>\n</Project>\n");
        (work / "Program.cs").WriteText(
            """
            using Astra.Mixin;
            using Astra.Mixin.Runtime;
            using Astra.Mixin.Weaver;
            using Astra.Mixin.Tests;
            PublicApi.Verify();
            foreach (var assembly in new[] { typeof(CallbackInfo).Assembly, typeof(MixinWeaver).Assembly, typeof(MixinRuntime).Assembly })
                Console.WriteLine($"PASS public surface {assembly.GetName().Name} ({assembly.GetExportedTypes().Length} types)");

            """);
        Value env = Merge(Variables(),
            Map(
                ("NUGET_PACKAGES", AsText(work / "cache")), ("DOTNET_CLI_HOME", AsText(work / "home")),
                ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"), ("DOTNET_NOLOGO", "1"),
                ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "1")));
        Execute(
            Seq("dotnet", "build", "Consumer.csproj", "-c", "Release", "--disable-build-servers", "-m:1", "-v:q"),
            cwd: work, env: env, check: true, timeout: 180);
        foreach (var name in LIBRARIES)
        {
            Value filename = (name + ".dll");
            Require((work / BuildInfo.Release / filename).ReadBytes() == (cli / filename).ReadBytes(),
                $"Consumer resolved unexpected {filename}");
        }
        Execute(Seq("dotnet", work / BuildInfo.Release / "Consumer.dll"), cwd: work, env: env, check: true, timeout: 60);
        CheckFreeze.Verify(Root, cli / "Astra.Mixin.Cli.dll");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", help: "test the extracted ZIP instead of build outputs", flag: true);
        Value args = parser.Parse(argv);
        using (var tmp = new Workspace(prefix: "astra-api-"))
        {
            Check(FilePath(tmp), args["bundle"]);
        }
        return 0;
    }
}
