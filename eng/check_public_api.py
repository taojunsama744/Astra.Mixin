"""Verify the public API from an isolated NuGet consumer and compare the actual shipped assemblies."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from xml.etree import ElementTree
from zipfile import ZipFile

import check_freeze
from check_pulse import ROOT, VERSION, require

LIBRARIES = ("Astra.Mixin", "Astra.Mixin.Weaver", "Astra.Mixin.Runtime")
CLI = "Astra.Mixin.Cli"
OUTPUT = Path("bin/Release/net11.0")


def check(work, bundle):
    packages = ROOT / ("packages" if bundle else "artifacts/packages")
    cli = ROOT / "cli" if bundle else ROOT / "src" / CLI / OUTPUT / "publish"
    cache = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
    feed = work / "feed"
    feed.mkdir()
    cecil = "mono.cecil.0.11.6.nupkg"
    shutil.copy2((packages if bundle else cache / "mono.cecil/0.11.6") / cecil, feed)
    snapshot = (ROOT / "docs/PublicAPI.md").read_bytes()
    for name in (*LIBRARIES, CLI):
        package = Path(shutil.copy2(packages / f"{name}.{VERSION}.nupkg", feed))
        with ZipFile(package) as archive:
            require(archive.read("docs/PublicAPI.md") == snapshot, f"{name} ships a stale API list")
            metadata = ElementTree.fromstring(archive.read(name + ".nuspec")).find("{*}metadata")
            license_node = metadata.find("{*}license")
            require(license_node is not None and license_node.get("type") == "expression" and license_node.text == "MIT",
                    f"{name} must declare the MIT license")
            for file in ("LICENSE", "README.md", "README.zh-CN.md", "docs/Tutorial.md", "docs/Tutorial.zh-CN.md",
                         "docs/AuthorGuide.md", "docs/MixinParity.md", "docs/MixinParity.en.md",
                         "docs/Signatures.md", "docs/Signatures.zh-CN.md", "docs/Expressions.md", "docs/Expressions.zh-CN.md",
                         "docs/Members.md", "docs/Members.zh-CN.md"):
                require(archive.read(file) == (ROOT / file).read_bytes(), f"{name} ships a stale {file}")
            if name == "Astra.Mixin":
                members = ElementTree.fromstring(archive.read("lib/net11.0/Astra.Mixin.xml")).find("members")
                documented = {m.get("name") for m in members if m.find("summary") is not None}
                require({"T:Astra.Mixin.ModifyReturnValueAttribute", "P:Astra.Mixin.ShareAttribute.Namespace",
                         "P:Astra.Mixin.LocalCaptureAttribute.Writable", "F:Astra.Mixin.At.InvokeAssign",
                         "T:Astra.Mixin.ExpressionAttribute", "T:Astra.Mixin.UniqueAttribute",
                         "T:Astra.Mixin.MixinInterfaceAttribute"} <= documented,
                        "Missing author documentation in the contract package")
                print(f"PASS packaged XML summaries for {len(documented)} declarations")
            if name == CLI:
                for tool in (*LIBRARIES, CLI):
                    filename = tool + ".dll"
                    require(archive.read("tools/net11.0/any/" + filename) == (cli / filename).read_bytes(),
                            f"{filename} differs between dotnet tool and portable CLI")
            else:
                require(archive.read(f"lib/net11.0/{name}.dll") == (cli / (name + ".dll")).read_bytes(),
                        f"{name} differs between NuGet library and CLI")
    print(f"PASS {VERSION} library packages, tool and portable CLI carry identical core DLLs and API lists")

    # Reuse the same reflection + Roslyn contract as the source tests. Reference
    # only Runtime so a broken transitive package dependency also fails this check.
    shutil.copy2(ROOT / "global.json", work)
    shutil.copy2(ROOT / "tests/Astra.Mixin.Tests/PublicApi.cs", work)
    (work / "PublicAPI.md").write_bytes(snapshot)
    (work / "NuGet.Config").write_text(
        '<configuration><packageSources><clear/><add key="offline" value="feed"/></packageSources></configuration>',
        encoding="utf-8")
    (work / "Consumer.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Astra.Mixin.Runtime" Version="[{VERSION}]" />
    <Reference Include="Microsoft.CodeAnalysis" HintPath="$(MSBuildToolsPath)/Roslyn/bincore/Microsoft.CodeAnalysis.dll" />
    <Reference Include="Microsoft.CodeAnalysis.CSharp" HintPath="$(MSBuildToolsPath)/Roslyn/bincore/Microsoft.CodeAnalysis.CSharp.dll" />
    <EmbeddedResource Include="PublicAPI.md" LogicalName="PublicAPI.md" />
  </ItemGroup>
</Project>
""", encoding="utf-8")
    (work / "Program.cs").write_text("""using Astra.Mixin;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using Astra.Mixin.Tests;
PublicApi.Verify();
foreach (var assembly in new[] { typeof(CallbackInfo).Assembly, typeof(MixinWeaver).Assembly, typeof(MixinRuntime).Assembly })
    Console.WriteLine($"PASS public surface {assembly.GetName().Name} ({assembly.GetExportedTypes().Length} types)");
""", encoding="utf-8")
    env = dict(os.environ, NUGET_PACKAGES=str(work / "cache"), DOTNET_CLI_HOME=str(work / "home"),
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1")
    subprocess.run(["dotnet", "build", "Consumer.csproj", "-c", "Release", "--disable-build-servers", "-m:1", "-v:q"],
                   cwd=work, env=env, check=True, timeout=180)
    for name in LIBRARIES:
        filename = name + ".dll"
        require((work / OUTPUT / filename).read_bytes() == (cli / filename).read_bytes(),
                f"Consumer resolved unexpected {filename}")
    subprocess.run(["dotnet", work / OUTPUT / "Consumer.dll"], cwd=work, env=env, check=True, timeout=60)
    check_freeze.verify(ROOT, cli / "Astra.Mixin.Cli.dll")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true", help="test the extracted ZIP instead of build outputs")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="astra-api-") as tmp:
        check(Path(tmp), args.bundle)
