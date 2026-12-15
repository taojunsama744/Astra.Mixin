"""Build a temporary consumer against the packaged compiler tools and verify editor changes."""
import argparse
import os
from pathlib import Path
import subprocess
import tempfile
from xml.etree import ElementTree
from xml.sax.saxutils import escape
from zipfile import ZipFile

from check_pulse import ROOT, VERSION, require


def check(work, options, *, runtime=None):
    # MSBuild expands Windows 8.3 paths. Give dotnet format the same path or it can skip every file.
    work = work.resolve()
    feed = ROOT / ("packages" if options.bundle else "artifacts/packages")
    release = Path("bin/Release/net11.0")
    sample = ROOT / "samples/Workshop"
    host = (ROOT / "demo/workshop" if options.bundle else sample / "App" / release) / "Workshop.App.dll"
    cli = (ROOT / "cli" if options.bundle else ROOT / "src/Astra.Mixin.Cli" / release) / "Astra.Mixin.Cli.dll"
    with ZipFile(feed / f"Astra.Mixin.{VERSION}.nupkg") as package:
        analyzers = {Path(name).name for name in package.namelist() if name.startswith("analyzers/") and name.endswith(".dll")}
        require(analyzers == {"Astra.Mixin.Analyzers.dll", "Astra.Mixin.Generator.dll", "Astra.Mixin.CodeFixes.dll"},
                "Unexpected editor dependencies in contract package")
        metadata = ElementTree.fromstring(package.read("Astra.Mixin.nuspec"))
        require(not any(item.get("id", "").casefold() == "system.composition.attributedmodel"
                        for item in metadata.iterfind(".//{*}dependency")),
                "Editor dependency leaked into consumer restores")
        require(not any(Path(name).name.casefold() == "system.composition.attributedmodel.dll"
                        for name in package.namelist()), "The editor must provide the MEF assembly")

    env = dict(os.environ, NUGET_PACKAGES=str(work / "cache"), DOTNET_CLI_HOME=str(work / "home"),
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1")

    def run(*args, fails=False):
        result = subprocess.run(["dotnet", *args], env=env, cwd=work, capture_output=True, text=True,
                                encoding="utf-8", timeout=150)
        log = result.stdout + result.stderr
        require((result.returncode != 0) == fails and "AD0001" not in log and "CS8032" not in log, log)
        return log

    project = work / "Rules.csproj"
    project.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Astra.Mixin" Version="{VERSION}" />
    <Reference Include="Workshop.App" HintPath="{escape(str(host))}" Private="false" />
  </ItemGroup>
</Project>
""", encoding="utf-8")
    valid = (sample / "Rules/Rules.cs").read_text(encoding="utf-8")
    path = work / "Rules.cs"
    build = ("build", project, "-c", "Release", "--no-restore", "--disable-build-servers", "-m:1")
    run("restore", project, "--source", feed, "--disable-build-servers", "-m:1")
    for before, after, code in [
        ('nameof(Counter.Quote)', '"Unknown"', "ASA034"),
        ('"Discount"', '"Changed"', "ASG007"),
        ('CallbackRef<int> result', 'CallbackRef<long> result', "ASA002"),
        (', ParameterTypes = new[] { typeof(int) }', '', "ASA003")
    ]:
        path.write_text(valid.replace(before, after), encoding="utf-8")
        errors = run(*build, fails=True)
        require(code in errors, f"Expected {code} in {errors}")
    print("PASS Workshop package contains three compiler components, stale target and bridge diagnostics")

    if options.format:
        damaged = valid.replace(", ParameterTypes = new[] { typeof(int) }", "").replace(
            "CallbackRef<int> result", "CallbackRef<long> result").replace("CallbackInfo<int> callback", "")
        # An optional target lets the consumer check both fixes independently of the host's local layout.
        damaged = damaged.replace("public static class Offers\n{", """public static class Offers
{
    [Inject("OptionalFee", At.Return, Require = 0)]
    public static void Extra([LocalCapture(0, Writable = true)] int fee,
        [Share("seen")] int seen, CallbackRef<int> result) {}
""")
        path.write_text(damaged, encoding="utf-8")
        # Re-analyze the signature after each correction. Share is checked before LocalCapture.
        for diagnostic in ("ASA003", "ASA002", "ASA043", "ASA018"):
            run("format", "analyzers", project, "--diagnostics", diagnostic, "--severity", "error", "--no-restore")
        updated = path.read_text(encoding="utf-8")
        require("typeof(int)" in updated and "CallbackRef<int>" in updated and "CallbackInfo<int> callback" in updated,
                "Incomplete fixes: " + updated)
        require("ref int fee" in updated and "ref int seen" in updated, "Missing writable or shared input fix")
        print("PASS Workshop dotnet format overload, callback, writable capture and shared input edits")
    else:
        path.write_text(valid, encoding="utf-8")
    run(*build)
    fx = ("--fx-version", runtime) if runtime else ()
    actual = run(*fx, cli, "run", host, "--mod", work / release / "Rules.dll").strip()
    require(actual == "total=13 label=A fee=3", actual)
    print("PASS Workshop packaged plugin builds and runs with only the integer overload changed")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--format", action="store_true", help="Run the SDK formatter in a temporary project")
    with tempfile.TemporaryDirectory(prefix="astra-editor-") as directory:
        check(Path(directory), parser.parse_args())
