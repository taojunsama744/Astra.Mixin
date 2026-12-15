"""Bundle the editable two-version lab. Supply the locally built trial feed and the original preview.3 ZIP."""
import argparse
from hashlib import sha256
from pathlib import Path
import subprocess
import tempfile
from xml.etree import ElementTree
from zipfile import ZipFile, ZIP_DEFLATED

from check_previous import pinned_version
from check_pulse import ROOT, require
from check_upgrade_lab import LIBS

BASELINE = "1.0.0-preview.3"
TRIAL = "1.0.0-rc.1"
FOLDER = "Astra-UpgradeLab"


def bundle(previous, feed, output):
    require(pinned_version(previous) == BASELINE, "Use the original preview.3 ZIP")
    checksum = output.with_suffix(output.suffix + ".sha256")
    require(not output.exists() and not checksum.exists(), "Choose a new ZIP path")
    files = {}
    source = ROOT / "samples/UpgradeLab"
    for pattern in ("*.proj", "*.slnx", "*.props", "*.cmd", "*.Config", "*.md", "*/*.cs", "*/*.csproj"):
        for path in source.glob(pattern):
            relative = path.relative_to(source)
            if relative.parts[0] not in ("Stable", "Changed", "Renamed", "Runner", "Plugin") and len(relative.parts) > 1:
                continue
            files[relative.as_posix()] = path.read_bytes()
    with ZipFile(previous) as archive:
        prefix = f"Astra.Mixin-{BASELINE}/"
        for name in archive.namelist():
            relative = name.removeprefix(prefix)
            if relative.startswith("cli/") or relative in ("global.json", "THIRD-PARTY-NOTICES.md",
                                                          "packages/mono.cecil.0.11.6.nupkg"):
                files[relative] = archive.read(name)
        for lib in LIBS:
            key = f"packages/{lib}.{BASELINE}.nupkg"
            files[key] = archive.read(prefix + key)
    for lib in LIBS:
        package = feed / f"{lib}.{TRIAL}.nupkg"
        with ZipFile(package) as archive:
            metadata = ElementTree.fromstring(archive.read(f"{lib}.nuspec")).find("{*}metadata")
            require(metadata.findtext("{*}id") == lib and metadata.findtext("{*}version") == TRIAL,
                    f"Wrong trial package {package.name}")
            require(archive.read(f"lib/net11.0/{lib}.dll") != files[f"cli/{lib}.dll"],
                    "Trial must contain newly built assemblies")
        files["packages/" + package.name] = package.read_bytes()
    files["SHA256SUMS"] = "".join(f"{sha256(data).hexdigest()}  {name}\n"
                                    for name, data in sorted(files.items())).encode()
    with tempfile.TemporaryDirectory(prefix="astra trial ") as directory:
        scratch = Path(directory)
        candidate = scratch / "candidate.zip"
        with ZipFile(candidate, "x", ZIP_DEFLATED, compresslevel=9) as archive:
            for name, data in sorted(files.items()):
                archive.writestr(FOLDER + "/" + name, data)
        with ZipFile(candidate) as archive:
            require(archive.testzip() is None and len({n.casefold() for n in archive.namelist()}) == len(files),
                    "Invalid archive or case-insensitive filename collision")
            archive.extractall(scratch)
        project = scratch / FOLDER
        require(all((project / name).read_bytes() == data for name, data in files.items()), "Readback mismatch")
        subprocess.run(["dotnet", "msbuild", "Rehearse.proj", "-nologo", "-m:1", "-v:minimal"],
                       cwd=project, timeout=420, check=True)
        data = candidate.read_bytes()
    with output.open("xb") as stream:
        stream.write(data)
    with checksum.open("x", encoding="ascii", newline="\n") as stream:
        stream.write(f"{sha256(data).hexdigest()}  {output.name}\n")
    print(f"PASS offline rehearsal from {output.name} ({len(files)} files)")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("previous", type=Path)
    parser.add_argument("--trial-packages", type=Path, required=True, help="trusted local RC1 rehearsal packages")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    bundle(args.previous, args.trial_packages, args.output)
