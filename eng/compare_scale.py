"""Compare a pinned 0.19.0 archive with the current source. No timings are pass/fail criteria."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
from statistics import median
import subprocess
import tempfile
from zipfile import ZipFile

from build_dependencies import composition_package
from check_pulse import ROOT, VERSION, require

BASELINE = "0.19.0"
DIGEST = "147ebe89ea22ce36fd8b003f1ed1da7d517c6958b5db4abe04e20aae95716621"
PROJECT = Path("tests/Astra.Mixin.Tests")
DLL = PROJECT / "bin/Release/net11.0/Astra.Mixin.Tests.dll"
PROFILES = {"small": (16, 1), "sparse": (8192, 1), "batch": (8192, 256)}
STAGES = ("cold", "weave", "bind", "first", "hot")


def compare(work, args):
    # Only the known release can supply build files and executable code.
    require(sha256(args.baseline.read_bytes()).hexdigest() == DIGEST, "Expected the original 0.19.0 release zip")
    with ZipFile(args.baseline) as bundle:
        bundle.extractall(work)
    previous = work / f"Astra.Mixin-{BASELINE}"
    current = work / "candidate"
    current.mkdir()
    for file in ("global.json", "Directory.Build.props"):
        shutil.copyfile(ROOT / file, current / file)
    for part in (Path("src"), PROJECT):
        shutil.copytree(ROOT / part, current / part, ignore=shutil.ignore_patterns("bin", "obj"))
    (current / "docs").mkdir()
    shutil.copyfile(ROOT / "docs/PublicAPI.md", current / "docs/PublicAPI.md")
    for file in ("ScaleWorld.cs", "ScaleBench.cs", "Fixture.cs"):
        shutil.copyfile(current / PROJECT / file, previous / PROJECT / file)

    env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1",
               DOTNET_PROCESSOR_COUNT="3", DOTNET_TieredCompilation="1" if args.tiered else "0",
               DOTNET_CLI_HOME=str(work / "home"), NUGET_PACKAGES=str(work / "packages"))

    def run(root, *cmd):
        process = subprocess.run(["dotnet", *cmd], cwd=root, env=env, capture_output=True,
                                 text=True, encoding="utf-8", timeout=360)
        require(process.returncode == 0, process.stdout + process.stderr)
        return process.stdout.strip()

    sdk = run(previous, "--version")
    builds = {BASELINE: previous, VERSION: current}
    require(len(builds) == 2, "Use a distinct candidate version")
    for root in builds.values():
        require(sdk == run(root, "--version"), "SDK mismatch")
        (root / PROJECT / "Program.cs").write_text(
            "using Astra.Mixin.Tests; using var f = new Fixture(); return ScaleBench.Run(f, args.Single());\n",
            encoding="utf-8")
        extra = ("--source", composition_package().parent) if root == current else ()
        run(root, "build", PROJECT, "-c", "Release", "--source", previous / "packages", *extra,
            "--disable-build-servers", "-m:1", "--nologo")
    report = dict(sdk=sdk, baseline=BASELINE, archiveSha256=DIGEST, candidate=VERSION,
                  tiered=args.tiered, rounds=args.rounds, scenarios=[])
    system = {}
    profiles = {"steady": PROFILES["batch"]} if args.steady else PROFILES
    stages = (*STAGES, "sustained") if args.steady else STAGES
    for name, (methods, mods) in profiles.items():
        order, seen, scenario = [], {}, {}
        results = {version: [] for version in builds}
        # Alternate the first participant, never running the two benchmarks concurrently.
        for i in range(args.rounds):
            for version in list(builds)[::1 if i % 2 == 0 else -1]:
                data = json.loads(run(builds[version], DLL, name))
                require(data.pop("version").partition("+")[0] == version, "Stale binaries")
                machine = {key: data.pop(key) for key in ("runtime", "rid", "processors", "samples", "calls")}
                if not system:
                    system = machine
                require(machine == system, "Mixed runtime or settings")
                result = {stage: data.pop(stage) for stage in STAGES}
                if args.steady:
                    extra = data.pop("sustained")
                    data["warmupCalls"] = extra["warmupCalls"]
                    result["sustained"] = extra["hot"]
                hashes = {key: data.pop(key) for key in ("plan", "output")}
                require(hashes == seen.setdefault(version, hashes), f"Unstable plan or emitted IL for {version}")
                require((data["profile"], data["generatedMethods"], data["mods"], data["hooks"]) ==
                        (name, methods, mods, 4 * mods), "Wrong workload")
                if not scenario:
                    scenario = data
                require(data == scenario, "Original host, selections, fingerprints, hooks or checksums differ")
                order.append(version)
                results[version].append(result)
            print(f"PASS {name} pair {i + 1}/{args.rounds}", flush=True)
        versions = {}
        for version, runs in results.items():
            summary = {stage: {k: median(r[stage][k] for r in runs) for k in ("ns", "bytes")} for stage in stages}
            versions[version] = dict(**seen[version], median=summary, runs=runs)
            print(f"{name:8} {version} weave {summary['weave']['ns'] / 1e6:.3f} ms, "
                  f"{summary['weave']['bytes'] / 1e6:.3f} MB allocated, hot {summary['hot']['ns']:.2f} ns", flush=True)
            if args.steady:
                print(f"{version} sustained {summary['sustained']['ns']:.2f} ns per call", flush=True)
        report["scenarios"].append(dict(**scenario, order=order, versions=versions))
    return {**report, **system}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=Path, help="original Astra.Mixin-0.19.0.zip")
    parser.add_argument("--rounds", type=int, default=4, help="even number of pairs per scenario")
    parser.add_argument("--steady", action="store_true", help="batch only, also measure one long-lived runtime")
    parser.add_argument("--tiered", action="store_true", help="enable tiered JIT for both runs")
    parser.add_argument("--report", type=Path, help="write all process results to a new JSON file")
    options = parser.parse_args()
    if options.rounds < 2 or options.rounds % 2:
        parser.error("--rounds must be even and at least 2")
    if options.report and options.report.exists():
        parser.error("--report must be a new file")
    with tempfile.TemporaryDirectory(prefix="astra-scale-") as workdir:
        data = compare(Path(workdir), options)
    if options.report:
        with options.report.open("x", encoding="utf-8", newline="\n") as stream:
            stream.write(json.dumps(data, indent=2) + "\n")
