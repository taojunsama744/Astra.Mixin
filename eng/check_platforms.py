"""Publish a framework-dependent CLI for each requested RID and check its native launcher."""
import argparse
import json
import platform
from pathlib import Path
import struct
import subprocess
import tempfile
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]
RIDS = ("linux-x64", "win-x64", "osx-arm64")


def check_header(rid, path):
    data = path.read_bytes()
    if rid == "linux-x64":
        valid = data[:6] == b"\x7fELF\x02\x01" and struct.unpack_from("<H", data, 18)[0] == 62
    elif rid == "win-x64":
        offset = struct.unpack_from("<I", data, 60)[0]
        valid = data[:2] == b"MZ" and data[offset:offset + 6] == b"PE\0\0\x64\x86"
    else:
        valid = struct.unpack_from("<II", data) == (0xFEEDFACF, 0x0100000C)
    if not valid or b"Astra.Mixin.Cli.dll" not in data:
        raise RuntimeError(f"Unexpected apphost for {rid}")


def check(rid, sources, folder, require_native):
    output = folder / "published"
    cmd = ["dotnet", "publish", "src/Astra.Mixin.Cli", "-c", "Release", "-r", rid,
           "--self-contained", "false", "-p:UseAppHost=true", "-p:PackAsTool=false",
           "--artifacts-path", folder / "artifacts", "-o", output,
           "--disable-build-servers", "-m:1", "--nologo", "--verbosity", "quiet"]
    for source in sources:
        cmd.extend(["--source", source])
    subprocess.run(cmd, check=True, cwd=ROOT, timeout=300)
    launcher = output / ("Astra.Mixin.Cli.exe" if rid == "win-x64" else "Astra.Mixin.Cli")
    check_header(rid, launcher)
    deps = json.loads((output / "Astra.Mixin.Cli.deps.json").read_text(encoding="utf-8-sig"))
    if not deps["runtimeTarget"]["name"].endswith("/" + rid):
        raise RuntimeError(f"Wrong runtime target for {rid}")
    print(f"PASS {rid} publish, launcher and runtime target", flush=True)
    system = {"Windows": "win", "Darwin": "osx", "Linux": "linux"}.get(platform.system())
    cpu = {"x86_64": "x64", "amd64": "x64", "arm64": "arm64", "aarch64": "arm64"}.get(platform.machine().lower())
    if rid == f"{system}-{cpu}":
        result = subprocess.run([launcher, "--help"], capture_output=True, text=True, check=True, timeout=30)
        if "astra-mixin plan" not in result.stdout:
            raise RuntimeError("CLI help missing")
        lookup = subprocess.run([launcher, "explain", "AM120", "--json"], capture_output=True, text=True,
                                encoding="utf-8", check=True, timeout=30)
        if {item["Code"] for item in json.loads(lookup.stdout)} != {"ASA003", "ASA034"}:
            raise RuntimeError("Native CLI diagnostics changed")
        version = ElementTree.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/Version")
        def native(*args):
            result = subprocess.run([launcher, *args], capture_output=True, text=True, encoding="utf-8",
                                    check=True, timeout=60)
            return json.loads(result.stdout)

        identity = native("--version", "--json")
        if (identity["Version"], identity["RuntimeIdentifier"], identity["Architecture"]) != (version, rid, cpu):
            raise RuntimeError(f"Launcher identity mismatch: {identity}")
        if native("schema", "plan")["properties"]["SchemaVersion"]["const"] != identity["PlanSchema"]:
            raise RuntimeError("Reported schema version differs from plan format")
        if native("run", output / "Astra.Mixin.Cli.dll", "--", "--version", "--json") != identity:
            raise RuntimeError("A native launch and an isolated managed entry point disagreed")
        print(f"PASS {rid} native launch, diagnostics, schema and isolated CLI entry point")
        return {"rid": rid, "publish": "passed", "native": "passed"}
    elif require_native:
        raise RuntimeError(f"Cannot run {rid} on {system}-{cpu}")
    else:
        print(f"SKIP {rid} native launch on {system}-{cpu}")
        return {"rid": rid, "publish": "passed", "native": "not-run"}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", action="append", default=[], help="optional NuGet source, repeatable")
    parser.add_argument("--rid", choices=RIDS, action="append", help="repeatable, defaults to all three")
    parser.add_argument("--require-native", action="store_true", help="fail if the native launch is skipped")
    parser.add_argument("--report", type=Path, help="write publish and native results to a new JSON file")
    args = parser.parse_args()
    if args.report and args.report.exists():
        parser.error("--report must be a new file")
    with tempfile.TemporaryDirectory(prefix="astra-rids-") as tmp:
        results = [check(runtime, args.source, Path(tmp) / runtime, args.require_native)
                   for runtime in args.rid or RIDS]
    if args.report:
        with args.report.open("x", encoding="utf-8", newline="\n") as output:
            output.write(json.dumps(results, indent=2) + "\n")
