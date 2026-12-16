"""Run one trusted release zip natively, or combine reports for that exact zip from all supported hosts."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path, PurePosixPath
import platform
import re
import subprocess
import sys
import tempfile
from xml.sax.saxutils import escape
from zipfile import ZipFile

from check_freeze import BASELINE, PLAN
from check_platforms import RIDS
from check_pulse import ROOT, VERSION, require

CHECKS = ["manifest", "identity", "plan", "audit", "callbacks", "export", "localTool", "onboarding",
          "conflictRecovery", "publicApi", "expressions", "members"]
PREFIX = f"Astra.Mixin-{VERSION}"


def digest(data):
    return sha256(data).hexdigest()


def check_archive(path):
    actual = digest(path.read_bytes())
    sidecar = path.with_suffix(".zip.sha256").read_text(encoding="ascii").split()
    require(sidecar == [actual, path.name] and path.name == PREFIX + ".zip", "Archive version or SHA-256 mismatch")
    return actual


def extract(path, work):
    with ZipFile(path) as archive:
        manifest = PREFIX + "/SHA256SUMS"
        expected = {manifest}
        for row in archive.read(manifest).decode("utf-8").splitlines():
            checksum, name = row.split("  ", 1)
            member = PREFIX + "/" + name
            require(member not in expected and PurePosixPath(name).as_posix() == name and
                    not name.startswith("/") and ".." not in name.split("/") and "\\" not in name and ":" not in name,
                    f"Invalid manifest path {name}")
            require(digest(archive.read(member)) == checksum, f"Checksum mismatch for {name}")
            expected.add(member)
        require(set(archive.namelist()) == expected and len(archive.namelist()) == len(expected),
                "Missing, unlisted or repeated file in zip")
        archive.extractall(work)
    return work / PREFIX


def native_rid():
    system = {"Windows": "win", "Darwin": "osx", "Linux": "linux"}.get(platform.system())
    cpu = {"x86_64": "x64", "amd64": "x64", "aarch64": "arm64", "arm64": "arm64"}.get(platform.machine().lower())
    return f"{system}-{cpu}"


def inspect(path, work, rid, checksum):
    require(native_rid() == rid, f"Requested {rid} but this computer is {native_rid()}")
    root = extract(path, work)
    cli = root / "cli/Astra.Mixin.Cli.dll"
    env = dict(os.environ, DOTNET_CLI_HOME=str(work / "home"), NUGET_PACKAGES=str(work / "cache"),
               DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1",
               DOTNET_CLI_USE_MSBUILD_SERVER="0")

    def run(*args, timeout=120):
        result = subprocess.run(args, cwd=work, env=env, capture_output=True, text=True, encoding="utf-8", timeout=timeout)
        require(result.returncode == 0, f"{args}: {result.stdout[-1200:]} {result.stderr[-1200:]}")
        return result.stdout.strip()

    def tool(*args):
        return run("dotnet", cli, *args)

    identity = json.loads(tool("--version", "--json"))
    require(identity["RuntimeIdentifier"] == rid and identity["Architecture"] == rid.split("-")[1] and
            identity["Version"] == VERSION and identity["PlanSchema"] == PLAN, f"Wrong process: {identity}")
    print(f"PASS {rid} verified release archive and actual runtime {identity['Runtime']}", flush=True)
    shop, mods = root / "demo/Shop.dll", root / "demo/mods"
    inputs = (shop, "--mods", mods)
    raw = tool("plan", *inputs, "--json")
    plan = json.loads(raw)
    require(plan["SchemaVersion"] == PLAN and len(plan["Hooks"]) == 3 and len(plan["Mods"]) == 2, "Unexpected plan")
    saved = work / "原始 plan.json"
    require(not tool("plan", *inputs, "--out", saved) and saved.read_text(encoding="utf-8").strip() == raw,
            "Saved plan differs from stdout or produced extra output")
    audited = json.loads(tool("audit", *inputs, "--baseline", saved, "--json"))
    require(audited["Status"] == "Ready" and audited["ComparedToBaseline"], "Missing baseline comparison")
    for arg, expected in (("4", "18.00 calls=1"), ("0", "0.00 calls=0"), ("13", "42.00 calls=1")):
        require(tool("run", *inputs, "--baseline", saved, "--", arg) == f"quantity={arg} total={expected}",
                f"Unexpected callback result for {arg}")
    output = work / "导出 host"
    tool("weave", *inputs, "--baseline", saved, "--out", output)
    require(json.loads((output / "astra-plan.json").read_text(encoding="utf-8")) == plan, "Export changed the plan")
    require(run("dotnet", output / "Shop.dll") == "quantity=4 total=18.00 calls=1", "Standalone export failed")

    config = work / "NuGet.Config"
    config.write_text('<configuration><packageSources><clear/><add key="local" value="' +
                      escape(str(root / "packages")) + '"/></packageSources></configuration>', encoding="utf-8")
    run("dotnet", "tool", "install", "Astra.Mixin.Cli", "--version", VERSION, "--tool-path", "tools",
        "--configfile", config)
    installed = work / "tools" / ("astra-mixin.exe" if os.name == "nt" else "astra-mixin")
    require(json.loads(run(installed, "--version", "--json")) == identity, "Package and DLL identity differ")
    require(json.loads(run(installed, "plan", *inputs, "--json")) == plan, "Installed tool produced a different plan")
    print(run(sys.executable, root / "eng/check_onboarding.py", "--bundle", timeout=420), flush=True)
    print(run(sys.executable, root / "eng/check_conflicts.py", "--bundle", timeout=300), flush=True)
    print(run(sys.executable, root / "eng/check_public_api.py", "--bundle", timeout=300), flush=True)
    print(run(sys.executable, root / "eng/check_expressions.py", "--bundle", timeout=420), flush=True)
    if rid == "win-x64":
        # Exercise the same entry point as a double-click, with a disposable temp directory.
        smoke = subprocess.run([os.environ["COMSPEC"], "/d", "/c", "Check-Windows.cmd", "--no-pause"],
                               cwd=root, env=dict(env, TEMP=str(work), TMP=str(work)),
                               capture_output=True, timeout=300)
        require(smoke.returncode == 0 and b"PASSED - .NET 11 SDK" in smoke.stdout,
                f"Windows starter failed: {smoke.stdout[-1000:]!r} {smoke.stderr[-1000:]!r}")
    # Compare user-visible binding decisions, independent of output-file layout and console newlines.
    bindings = {key: plan[key] for key in ("Host", "OriginalSha256", "Mods", "Hooks", "Targets", "Selections")}
    stand = root / "demo/farmstand"
    merged = json.loads(tool("plan", stand / "FarmStand.dll", "--mods", stand / "mods", "--json"))
    bindings["FarmStand"] = {key: merged[key] for key in ("Members", "Interfaces", "Constructors")}
    bindings["Expressions"] = json.loads(tool("targets", stand / "FarmStand.dll", "--expressions", "Stand::Quote", "--json"))
    return {"version": VERSION, "archiveSha256": checksum, "rid": rid, "runtime": identity["Runtime"],
            "schema": PLAN, "checks": CHECKS, "bindingsSha256": digest(json.dumps(bindings, sort_keys=True).encode())}


def combine(records, checksum):
    by_rid = {}
    for result in records:
        require(isinstance(result, dict) and all(isinstance(result.get(k), str) for k in
                ("rid", "runtime", "version", "archiveSha256", "bindingsSha256")) and
                type(result.get("schema")) is int and isinstance(result.get("checks"), list),
                "Malformed native report")
        rid = result["rid"]
        require(rid in RIDS and rid not in by_rid, f"Duplicate or unsupported platform {rid}")
        require(result["version"] == VERSION and result["archiveSha256"] == checksum and result["schema"] == PLAN,
                f"Mismatched release for {rid}")
        require(result["checks"] == CHECKS and re.fullmatch(r"11\.0\.\d+", result["runtime"]) and
                re.fullmatch("[0-9a-f]{64}", result["bindingsSha256"]), f"Incomplete checks for {rid}")
        by_rid[rid] = result
    require(set(by_rid) == set(RIDS), f"Missing native platforms: {sorted(set(RIDS) - set(by_rid))}")
    require(len({r["bindingsSha256"] for r in records}) == 1, "Cross-platform binding drift")
    if checksum == BASELINE["archiveSha256"]:
        require(records[0]["bindingsSha256"] == BASELINE["bindingsSha256"], "Binding drift from frozen RC3")
    return {"version": VERSION, "archiveSha256": checksum, "platforms": [by_rid[rid] for rid in RIDS]}


def read_report(path):
    def unique(pairs):
        result = {}
        for key, value in pairs:
            require(key not in result, f"Repeated JSON property {key} in {path.name}")
            result[key] = value
        return result
    return json.loads(path.read_bytes(), object_pairs_hook=unique)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path, nargs="?", default=ROOT / "artifacts" / (PREFIX + ".zip"),
                        help="zip with adjacent .zip.sha256 file, defaults to the current release")
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--rid", choices=RIDS, help="run on this native platform")
    mode.add_argument("--merge", type=Path, help="directory containing only native JSON reports")
    parser.add_argument("--report", type=Path, required=True, help="new output JSON file")
    opts = parser.parse_args()
    if opts.report.exists():
        parser.error("--report must name a new file")
    checksum = check_archive(opts.archive)
    if opts.merge:
        reports = [read_report(p) for p in sorted(opts.merge.glob("*.json"))]
        result = combine(reports, checksum)
    else:
        with tempfile.TemporaryDirectory(prefix="astra kit ") as folder:
            result = inspect(opts.archive, Path(folder).resolve(), opts.rid, checksum)
    with opts.report.open("x", encoding="utf-8", newline="\n") as stream:
        stream.write(json.dumps(result, indent=2) + "\n")
    print(f"PASS {opts.rid or 'all native platforms'} {checksum}")
