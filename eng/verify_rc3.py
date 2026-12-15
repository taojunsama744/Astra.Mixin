"""Exercise the exact RC3 distribution on one native host, using only local package feeds."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from xml.sax.saxutils import escape

from check_freeze import BASELINE, verify
from check_portable import CHECKS, PLAN, PREFIX, RIDS, check_archive, combine, digest, extract, native_rid, read_report
from check_pulse import ROOT, VERSION, require

IL_PACKAGE = "dotnet-ilverify.11.0.1.nupkg"
IL_SHA256 = "7808d593420e4b2d3175567b3178a1137a68dac03d81259670c37b064321e531"


def validate(record, rid):
    require(record["rid"] == rid and record["version"] == BASELINE["reference"] and
            record["schema"] == PLAN and record["checks"] == CHECKS and
            record["archiveSha256"] == BASELINE["archiveSha256"] and
            record["bindingsSha256"] == BASELINE["bindingsSha256"], f"Unexpected RC3 result on {rid}")


def exercise(work, args):
    rid = args.rid
    require(native_rid() == rid, f"Expected {rid}, found {native_rid()}. Use the matching native Python and SDK.")
    require(VERSION == BASELINE["reference"], "Use the RC3 verification kit")
    kit = work / (PREFIX + ".zip")
    shutil.copyfile(args.archive, kit)
    shutil.copyfile(args.archive.with_suffix(".zip.sha256"), kit.with_suffix(".zip.sha256"))
    checksum = check_archive(kit)
    require(checksum == BASELINE["archiveSha256"], "Not the frozen RC3 ZIP, even if its sidecar matches")
    root = extract(kit, work)
    report = work / "verified"
    report.mkdir()
    env = dict(os.environ, DOTNET_CLI_HOME=str(work / "home"), NUGET_PACKAGES=str(work / "cache"),
               DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1",
               DOTNET_GENERATE_ASPNET_CERTIFICATE="false", NuGetAudit="false", UseSharedCompilation="false",
               MSBUILDDISABLENODEREUSE="1", DOTNET_CLI_USE_MSBUILD_SERVER="0", PYTHONUTF8="1")

    def run(label, *command):
        print(f"Checking {label}", flush=True)
        proc = subprocess.run(command, cwd=root, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                              encoding="utf-8", errors="replace", timeout=1800)
        require(proc.returncode == 0, f"{label} failed ({proc.returncode})\n{proc.stdout[-2500:]}")
        (report / (label + ".log")).write_text(proc.stdout, encoding="utf-8")
        return proc.stdout.strip()

    cli = root / "cli/Astra.Mixin.Cli.dll"
    sdk = run("sdk", "dotnet", "--version")
    identity = json.loads(run("identity", "dotnet", cli, "--version", "--json"))
    require(identity["RuntimeIdentifier"] == rid and identity["Architecture"] == rid.split("-")[1],
            f"Unexpected .NET process: {identity}")
    stamp = verify(root, cli, env)
    raw = report / (rid + ".json")
    run("portable", sys.executable, "eng/check_portable.py", kit, "--rid", rid, "--report", raw)
    record = read_report(raw)
    validate(record, rid)
    require(record["runtime"] == identity["Runtime"], "Mixed .NET runtimes")
    launcher = work / "launcher.json"
    run("launcher", sys.executable, "eng/check_platforms.py", "--source", "./packages", "--rid", rid,
        "--require-native", "--report", launcher)
    require(read_report(launcher) == [{"rid": rid, "publish": "passed", "native": "passed"}], "Native launch missing")
    verifier = args.verifier
    if verifier is None:
        tools = ROOT / "tools"
        require(digest((tools / IL_PACKAGE).read_bytes()) == IL_SHA256, "Wrong ILVerify package")
        config = work / "NuGet.Config"
        config.write_text('<configuration><packageSources><clear/><add key="local" value="' +
                          escape(str(tools)) + '"/></packageSources></configuration>', encoding="utf-8")
        run("install", "dotnet", "tool", "install", "dotnet-ilverify", "--version", "11.0.1",
            "--configfile", config, "--tool-path", work / "tools")
        verifier = work / "tools" / ("ilverify.exe" if os.name == "nt" else "ilverify")
    tool_version = run("ilversion", verifier.resolve(), "--version")
    require(tool_version.split("+")[0] == "11.0.1", "Use ILVerify 11.0.1 for RC3")
    tests = root / "tests/Astra.Mixin.Tests"
    runner = tests / "bin/Release/net11.0/Astra.Mixin.Tests.dll"
    run("build", "dotnet", "build", tests, "-c", "Release", "--source", "./packages",
        "--disable-build-servers", "-m:2", "-v:q")
    summary = run("tests", "dotnet", runner).splitlines()[-1]
    require(summary == "1594 passed, 0 failed.", summary)
    run("il", "dotnet", runner, "--verify-il", verifier.resolve())
    run("scale", "dotnet", runner, "--scale")
    run("author", sys.executable, "eng/check_game_mods.py", "--bundle")
    checks = dict(identity=identity, sdk=sdk, contractSha256=stamp, portable=record, nativeLaunch=True,
                  regression=summary, ilVerify=tool_version, scale=True, author=True)
    (report / "verification.json").write_text(json.dumps(checks, indent=2) + "\n", encoding="utf-8")
    if args.peers:
        others = [read_report(p) for p in sorted(args.peers.glob("*.json"))]
        merged = combine([record, *others], checksum)
        (report / "platforms.json").write_text(json.dumps(merged, indent=2) + "\n", encoding="utf-8")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rid", choices=RIDS, required=True)
    parser.add_argument("--archive", type=Path, default=ROOT / "artifacts" / (PREFIX + ".zip"))
    parser.add_argument("--peers", type=Path, help="directory containing only the other two native JSON reports")
    parser.add_argument("--verifier", type=Path, help="trusted ILVerify 11.0.1 executable, otherwise use the kit")
    parser.add_argument("--out", type=Path, required=True, help="new directory for reports and logs")
    options = parser.parse_args()
    if options.out.exists():
        parser.error("Choose a new output directory. Existing results are preserved.")
    options.out.parent.mkdir(parents=True, exist_ok=True)
    try:
        with tempfile.TemporaryDirectory(dir=options.out.parent.resolve(), prefix=".rc3-") as stage:
            results = exercise(Path(stage), options)
            if options.out.exists():
                parser.error("Results already exist. Choose a new output directory.")
            results.rename(options.out)
    except (RuntimeError, OSError, ValueError, subprocess.SubprocessError) as error:
        parser.exit(1, f"RC3 verification stopped. {error}\n")
    print(f"PASS {options.rid} RC3 verification: {options.out}")
