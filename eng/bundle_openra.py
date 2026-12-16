"""Package editable OpenRA scenarios, excluding game content, settings, captures and local mods."""
import argparse
from hashlib import sha256
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED

from check_pulse import ROOT, VERSION

SAMPLE_FILES = (
    "README.md", "OpenRA-Lab.slnx", "Directory.Build.props", "Play.cmd", "New-Mod.cmd",
    "Offline/Offline.csproj", "Offline/Program.cs", "Headless/Headless.csproj", "Headless/DisplayAdapter.cs",
    "DoubleOre/DoubleOre.csproj", "DoubleOre/Mixin.cs", "Storage/Storage.csproj", "Storage/Mixin.cs",
    "Capacity/Capacity.csproj", "Capacity/Mixin.cs", "CapacityLog/CapacityLog.csproj", "CapacityLog/Mixin.cs",
    "Client.cmd", "Play-Solo.cmd", "New-Client-Mod.cmd", "ClientTest/Project.props", "ClientTest/ClientTest.csproj",
    "ClientTest/Scenario.cs", "PowerPlant/PowerPlant.csproj", "PowerPlant/Mixin.cs",
    "ClientTest/PriceTrace.cs", "GridFee/GridFee.csproj", "GridFee/Mixin.cs", "EarlyFee/EarlyFee.csproj",
    "FixedPrice/FixedPrice.csproj", "FixedPrice/Mixin.cs",
    "Check-Prices.cmd", "Play-Stack.cmd",
)


def package(bundle, folder):
    cli = ROOT / "cli" if bundle else ROOT / "src/Astra.Mixin.Cli/bin/Release/net11.0/publish"
    feed = ROOT / ("packages" if bundle else "artifacts/packages")
    inputs = {name: ROOT / "samples/OpenRA" / name for name in SAMPLE_FILES}
    inputs["THIRD-PARTY-NOTICES.md"] = ROOT / "THIRD-PARTY-NOTICES.md"
    inputs["LICENSE"] = ROOT / "LICENSE"
    for entry in cli.iterdir():
        if entry.name.startswith(("Astra.Mixin.", "Mono.Cecil.")) and entry.suffix in (".dll", ".json"):
            inputs["cli/" + entry.name] = entry
    name = f"Astra.Mixin.{VERSION}.nupkg"
    inputs["packages/" + name] = feed / name
    folder.mkdir(parents=True, exist_ok=True)
    target = folder / f"Astra-OpenRA-Lab-{VERSION}.zip"
    checksum = target.with_suffix(".zip.sha256")
    if target.exists() or checksum.exists():
        raise FileExistsError("Use --output-dir with a fresh folder. Existing archives are preserved.")
    data = {name: path.read_bytes() for name, path in inputs.items()}
    if "cli/Astra.Mixin.Cli.dll" not in data or VERSION.encode() not in data["Directory.Build.props"]:
        raise ValueError("Check the published CLI and the sample package version.")
    with ZipFile(target, "x", ZIP_DEFLATED, compresslevel=9) as archive:
        for name, content in sorted(data.items()):
            archive.writestr("Astra-OpenRA-Lab/" + name, content)
    with checksum.open("x", encoding="ascii", newline="\n") as stream:
        stream.write(f"{sha256(target.read_bytes()).hexdigest()}  {target.name}\n")
    print(f"{target} | {len(inputs)} files | {target.stat().st_size:,} bytes")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true", help="use an extracted release")
    parser.add_argument("--output-dir", type=Path, default=ROOT / "artifacts")
    args = parser.parse_args()
    package(args.bundle, args.output_dir)
