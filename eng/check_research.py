"""Offline research probes. No change to the shipping framework or supported target frameworks."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

from check_pulse import ROOT, VERSION, require


def exercise(work, options):
    cli = (ROOT / ("cli" if options.bundle else "src/Astra.Mixin.Cli/bin/Release/net11.0")) / "Astra.Mixin.Cli.dll"
    env = dict(os.environ, DOTNET_CLI_HOME=str(work / "home"), NUGET_PACKAGES=str(work / "cache"),
               UseSharedCompilation="false", DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1",
               DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1")
    feed = ROOT / ("packages" if options.bundle else "artifacts/packages")
    sources = ["--source", feed]
    if not options.bundle:
        cache = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
        sources.extend(["--source", cache / "mono.cecil/0.11.6"])
    current = Path(shutil.which("dotnet")).resolve()

    def run(*args, sdk=current, codes=(0,)):
        result = subprocess.run([sdk, *args], cwd=work, capture_output=True, encoding="utf-8", errors="replace",
                                env=dict(env, DOTNET_ROOT=str(sdk.parent), DOTNET_ROOT_X64=str(sdk.parent)), timeout=180)
        text = (result.stdout + result.stderr).strip()
        require(result.returncode in codes, f"{args} exited {result.returncode}\n{text[-2000:]}")
        return text

    def build(name, variant, tfm="net11.0", sdk=current, package=None, incompatible=False):
        folder = work / variant / name
        folder.mkdir(parents=True)
        shutil.copyfile(ROOT / "eng/research" / (name + ".cs"), folder / "Code.cs")
        output = "Library" if name == "Rules" or tfm == "netstandard2.1" else "Exe"
        reference = f'<PackageReference Include="{package}" Version="[{VERSION}]" />' if package else ""
        project = folder / (name + ".csproj")
        project.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>{tfm}</TargetFramework><OutputType>{output}</OutputType>
    <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><LangVersion>latest</LangVersion>
    <DefineConstants>$(DefineConstants);{variant}</DefineConstants>
    <UseAppHost>false</UseAppHost><NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup>{reference}</ItemGroup>
</Project>""", encoding="utf-8")
        text = run("build", project, "-c", "Release", "--disable-build-servers", "-v:q", *sources,
                   sdk=sdk, codes=(1,) if incompatible else (0,))
        if incompatible:
            require("ASB001" in text and tfm in text and "net11.0" in text and "CS0246" not in text, text)
            return "ASB001"
        return folder / "bin/Release" / tfm / (name + ".dll")

    probe = build("Probe", "PROBE", package="Astra.Mixin.Runtime")
    rules = build("Rules", "FIRST", package="Astra.Mixin")
    update = build("Rules", "NEXT", package="Astra.Mixin")
    extension = ("--mod", rules, "--point", f"{probe}::UnitPricePoint")
    result = {"version": VERSION, "expressions": {}, "runtimes": {}}
    for variant in ("BASE", "MOVED", "AMBIGUOUS", "BRANCH", "OTHER"):
        game = build("Shop", variant)
        accept = variant in ("BASE", "MOVED")
        text = run(cli, "plan", game, *extension, "--json", codes=(0,) if accept else (2,))
        if accept:
            hook = next(h for h in json.loads(text)["Hooks"] if h["Point"] == "ModifyConstant")
            require(hook["Sites"] == 1 and "quote=25 tick=11" in run(cli, "run", game, *extension), text)
            result["expressions"][variant] = hook["Offsets"]
            if variant == "BASE":
                status = run(probe, game, rules, update)
                require("PASS 14 released contexts" in status, status)
                result["sessions"] = status
                print(status, flush=True)
        else:
            count = 2 if variant == "AMBIGUOUS" else 0
            require("AM131" in text and f"found {count}," in text, text)
            result["expressions"][variant] = {"blocked": "AM131", "candidates": count}
    print("PASS multiplication operand, reordered fee, ambiguity, branch and unrelated constant", flush=True)

    def target(tfm, sdk):
        label = "TARGET_" + tfm.upper().replace(".", "_")
        image = build("Shop", label, tfm, sdk)
        original = sha256(image.read_bytes()).hexdigest()
        info = {"sdk": run("--version", sdk=sdk), "input": original}
        result["runtimes"][tfm] = info
        if tfm != "net11.0":
            info["officialPackage"] = build("Rules", label, tfm, sdk, "Astra.Mixin", incompatible=True)
        args = (image, *extension)
        output = work / label / "export"
        verify = ("--verify-il", options.verifier.resolve()) if options.verifier else ()
        log = run(cli, "weave", *args, "--out", output, *verify)
        info["verifiedExport"] = bool(verify)
        if tfm == "netstandard2.1":
            info["desktopSession"] = run(probe, image, rules, update)
        else:
            info["original"] = run(image, sdk=sdk)
            info["astra"] = run(cli, "run", *args)
            require("quote=15 tick=1" in info["original"] and "runtime=11." in info["astra"] and
                    "quote=25 tick=11" in info["astra"], info)
            require((output / "Shop.runtimeconfig.json").read_bytes() == image.with_suffix(".runtimeconfig.json").read_bytes(),
                    "runtime configuration changed")
            native = run(output / "Shop.dll", sdk=sdk, codes=(0, 72))
            if tfm == "net11.0":
                require("quote=25 tick=11" in native and "--fx-version" not in log, native)
            else:
                require("error=System.IO.FileNotFoundException" in native and "System.Runtime, Version=11." in native, native)
                version = json.loads(run(cli, "--version", "--json"))["Runtime"]
                require(f"dotnet --fx-version {version} Shop.dll" in log, log)
                info["forcedRuntimeExport"] = run("--fx-version", version, output / "Shop.dll")
                require("quote=25 tick=11" in info["forcedRuntimeExport"], info)
            info["originalRuntimeExport"] = native
        require(original == sha256(image.read_bytes()).hexdigest(), "game changed")
        print("PASS", tfm, info, flush=True)

    target("net11.0", current)
    for major in (8, 10):
        sdk = getattr(options, "sdk" + str(major))
        if sdk:
            sdk = sdk.resolve()
            require(run("--version", sdk=sdk).startswith(str(major) + "."), f"Wrong SDK {sdk}")
            target(f"net{major}.0", sdk)
            if major == 8:
                target("netstandard2.1", sdk)
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true")
    for major in (8, 10):
        parser.add_argument(f"--sdk{major}", type=Path, help=f"optional .NET {major} dotnet executable")
    parser.add_argument("--verifier", type=Path)
    parser.add_argument("--report", type=Path)
    opts = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="astra-lab-") as folder:
        data = exercise(Path(folder).resolve(), opts)
    if opts.report:
        with opts.report.open("x", encoding="utf-8") as stream:
            json.dump(data, stream, ensure_ascii=False, indent=2)
            stream.write("\n")
