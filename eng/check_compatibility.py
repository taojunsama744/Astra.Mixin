"""Verify one installed SDK/runtime pair in isolation without editing the project's global.json."""
import argparse
import json
import os
import platform
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

import check_fixes
from build_dependencies import composition_package
from check_pulse import ROOT, VERSION, require

TESTS = Path("tests/Astra.Mixin.Tests")
RELEASE = Path("bin/Release/net11.0")


def check(work, options):
    env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1",
               DOTNET_CLI_HOME=str(work / "home"), NUGET_PACKAGES=str(work / "packages"),
               DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1")

    def run(*args):
        process = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True,
                                 encoding="utf-8", timeout=420, env=env)
        log = process.stdout + process.stderr
        require(process.returncode == 0, log[-4000:])
        return process.stdout.strip()

    # SDK selection and runtime selection are independent when several patches coexist.
    (work / "global.json").write_text(json.dumps({
        "sdk": {"version": options.sdk, "rollForward": "disable", "allowPrerelease": False}
    }), encoding="utf-8")
    require(run("--version") == options.sdk, "SDK selection failed")
    require(any(line.startswith(f"Microsoft.NETCore.App {options.runtime} ")
                for line in run("--list-runtimes").splitlines()), "Requested runtime is missing")
    fx = ("--fx-version", options.runtime)
    print(f"Checking SDK {options.sdk} and Microsoft.NETCore.App {options.runtime}", flush=True)
    cli = (ROOT / "cli" if options.bundle else ROOT / "src/Astra.Mixin.Cli" / RELEASE) / "Astra.Mixin.Cli.dll"
    require({row["Code"] for row in json.loads(run(*fx, cli, "explain", "AM120", "--json"))} ==
            {"ASA003", "ASA034"}, "Offline diagnostic lookup changed")
    consumer = work / "consumer"
    consumer.mkdir()
    check_fixes.check(consumer, options, runtime=options.runtime)

    # Build the test executable and its product dependencies with this SDK, using only
    # local sources. Its normal suite also compiles plugins, runs code fixes and checks the API.
    for part in (Path("src"), TESTS):
        shutil.copytree(ROOT / part, work / part, ignore=shutil.ignore_patterns("bin", "obj"))
    (work / "docs").mkdir()
    for part in ("Directory.Build.props", "docs/PublicAPI.md"):
        shutil.copyfile(ROOT / part, work / part)
    cache = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
    feed = ROOT / "packages" if options.bundle else cache / "mono.cecil/0.11.6"
    extra = () if options.bundle else ("--source", composition_package().parent)
    run("build", TESTS, "-c", "Release", "--source", feed, *extra, "--disable-build-servers", "-m:1", "--nologo")
    runner = TESTS / RELEASE / "Astra.Mixin.Tests.dll"
    output = run(*fx, runner)
    summary = re.search(r"^(\d+) passed, 0 failed\.$", output, re.MULTILINE)
    require(summary is not None and int(summary[1]) > 0, output[-1500:])
    print(f"PASS {summary[0]}", flush=True)
    scale = run(*fx, runner, "--scale")
    require("256 plugins, 1024 hooks" in scale and "byte-identical reversed plan" in scale, scale)
    print(scale)
    return {"version": VERSION, "sdk": options.sdk, "runtime": options.runtime,
            "system": platform.system(), "machine": platform.machine(),
            "tests": int(summary[1]), "scale": "passed", "packagedPlugin": "passed",
            "offlineHelp": "passed", "sdkFormatter": "passed" if options.format else "not-run"}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--sdk", required=True, help="exact installed SDK, e.g. 11.0.101")
    parser.add_argument("--runtime", required=True, help="exact installed runtime, e.g. 11.0.1")
    parser.add_argument("--bundle", action="store_true", help="run from a release zip after extraction")
    parser.add_argument("--format", action="store_true", help="also exercise dotnet format in the temporary project")
    parser.add_argument("--report", type=Path, help="write the result to a new JSON file")
    args = parser.parse_args()
    if args.report and args.report.exists():
        parser.error("--report must be a new file")
    with tempfile.TemporaryDirectory(prefix="astra-sdk-") as directory:
        result = check(Path(directory), args)
    if args.report:
        with args.report.open("x", encoding="utf-8", newline="\n") as stream:
            stream.write(json.dumps(result, indent=2) + "\n")
