"""Compare the previous release, this release and this release with nested wrappers."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
from statistics import median
import subprocess
import tempfile
from xml.etree import ElementTree
from zipfile import ZipFile

from build_dependencies import composition_package

ROOT = Path(__file__).resolve().parents[1]
BASELINES = {
    "d623245edb86c73df24a731f1e266341d9c7c76a3282510d4b715590955aa496": "0.3.1",
    "c7b7718b5231d4de318c476cf1b85aaf21509d0508ac4e4d5840404b7878cf88": "0.3.0",
    "128eb605f5170db4e69869f87a4c6b2a1985767fe7bce38f910ec125b1ce5361": "0.2.0",
    "80d8497f495f92f9e724f72220c510c0b1c40d6a3e973b4f6f841e54a2d81c4c": "0.2.1",
}
PROJECT = Path("tests/Astra.Mixin.Tests")
TEST_DLL = PROJECT / "bin/Release/net11.0/Astra.Mixin.Tests.dll"
STAGES = ("weave", "bind", "first", "mixed", "direct")


def run(root, *args):
    env = dict(os.environ, DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1",
               DOTNET_PROCESSOR_COUNT="2")
    result = subprocess.run(["dotnet", *args], cwd=root, env=env, text=True, capture_output=True, timeout=300)
    if result.returncode:
        raise RuntimeError(result.stdout + result.stderr)
    return result.stdout.strip()


def compare(archive, folder):
    digest = sha256(archive.read_bytes()).hexdigest()
    if digest not in BASELINES:
        raise ValueError("Expected an original Astra.Mixin 0.2.0, 0.2.1, 0.3.0 or 0.3.1 release archive")
    baseline = BASELINES[digest]
    with ZipFile(archive) as bundle:
        bundle.extractall(folder)
    old = folder / f"Astra.Mixin-{baseline}"
    version = ElementTree.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/Version")
    new = folder / f"Astra.Mixin-{version}"
    new.mkdir()
    for name in ("Directory.Build.props", "global.json"):
        shutil.copyfile(ROOT / name, new / name)
    for part in ("src", PROJECT):
        shutil.copytree(ROOT / part, new / part, ignore=shutil.ignore_patterns("bin", "obj"))
    (new / "docs").mkdir()
    shutil.copyfile(ROOT / "docs/PublicAPI.md", new / "docs/PublicAPI.md")
    # Replace only the test driver on the old side. Both product trees stay independent.
    for name in ("StressBench.cs", "StressWorld.cs", "Fixture.cs"):
        shutil.copyfile(new / PROJECT / name, old / PROJECT / name)
    (old / PROJECT / "Program.cs").write_text(
        "using Astra.Mixin.Tests; using var f = new Fixture(); return StressBench.Run(f);\n", encoding="utf-8")
    sdk = run(old, "--version")
    if sdk != run(new, "--version"):
        raise RuntimeError("Both builds must use the same SDK")
    for path in (old, new):
        extra = ("--source", composition_package().parent) if path == new else ()
        run(path, "build", PROJECT, "-c", "Release", "--source", old / "packages", *extra,
            "--disable-build-servers", "-m:1")

    # Rotate the three configurations so each runs first, middle and last once.
    modes = [(baseline, old, baseline, False), (version, new, version, False),
             (version + "+wrap", new, version, True)]
    records = {mode[0]: [] for mode in modes}
    fingerprints = {}
    settings = None
    order = []
    for i in range(3):
        for label, path, product, wrap in modes[i:] + modes[:i]:
            result = json.loads(run(path, TEST_DLL, "--stress-bench", *(["--wrap"] if wrap else [])))
            if result.pop("version").split("+")[0] != product or result.pop("wrap") != wrap:
                raise RuntimeError("Unexpected product version or workload")
            rows = result.pop("scenarios")
            hashes = [{k: row[k] for k in ("mods", "sha256", "reportSha256")} for row in rows]
            if settings is None:
                settings = result
            if settings != result or hashes != fingerprints.setdefault(label, hashes):
                raise RuntimeError("Runtime settings, woven bytes or hook reports changed within a configuration")
            records[label].append([{stage: row[stage] for stage in STAGES} for row in rows])
            order.append(label)

    # The new contract assembly version changes the emitted AssemblyRef. Compare the actual
    # hook reports across versions and retain deterministic binary fingerprints per build.
    if any([r["mods"] for r in rows] != [0, 1, 10, 50, 100] for rows in fingerprints.values()):
        raise RuntimeError("Unexpected scenario sizes")
    if [r["reportSha256"] for r in fingerprints[baseline]] != [r["reportSha256"] for r in fingerprints[version]]:
        raise RuntimeError("The common workload changed its hook report across versions")

    scenarios = []
    for i, fingerprint in enumerate(fingerprints[baseline]):
        by_version = {}
        for release, runs in records.items():
            samples = [run_rows[i] for run_rows in runs]
            summary = {stage: {k: median(row[stage][k] for row in samples) for k in ("ns", "bytes")}
                       for stage in STAGES}
            by_version[release] = {**fingerprints[release][i], "median": summary, "runs": samples}
        scenarios.append({"mods": fingerprint["mods"], "versions": by_version})
    return {"sdk": sdk, **settings, "baselineSha256": digest, "order": order, "scenarios": scenarios}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path, help="Original 0.3.1, 0.3.0, 0.2.1 or 0.2.0 release ZIP")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="astra-stress-") as temp:
        print(json.dumps(compare(args.archive.resolve(), Path(temp)), indent=2))
