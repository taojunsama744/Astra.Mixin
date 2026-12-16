"""Create a portable release zip using Release outputs and offline build dependencies."""
import argparse
from hashlib import sha256
import os
from pathlib import Path
from xml.etree import ElementTree
from zipfile import ZipFile, ZIP_DEFLATED

from build_dependencies import composition_package
from bundle_openra import SAMPLE_FILES

root = Path(__file__).resolve().parents[1]
version = ElementTree.parse(root / "Directory.Build.props").findtext("PropertyGroup/Version")
package_id = f"Astra.Mixin-{version}"
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--output-dir", type=Path, default=root / "artifacts",
                    help="directory for a new ZIP and checksum, existing archives are never replaced")
destination = parser.parse_args().output_dir
destination.mkdir(parents=True, exist_ok=True)
archive = destination / (package_id + ".zip")
sidecar = archive.with_suffix(".zip.sha256")
if archive.exists() or sidecar.exists():
    parser.error(f"Preserving the release or checksum in {destination}. Use --output-dir with a fresh directory.")
cache = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
output = Path("bin/Release/net11.0")
inputs = {}


def collect(folder, source):
    path = Path(source)
    if not path.is_file():
        raise FileNotFoundError(path)
    name = (Path(folder) / path.name).as_posix()
    if name in inputs:
        raise ValueError(f"Duplicate entry {name}")
    inputs[name] = path


for part in [".gitignore", "global.json", "Directory.Build.props", "Astra.Mixin.slnx", "Check-Windows.cmd", "New-Mod.cmd",
             "README.md", "README.zh-CN.md", "LICENSE", "THIRD-PARTY-NOTICES.md"]:
    collect("", root / part)
collect(".github/workflows", root / ".github/workflows/verify.yml")
collect("eng", root / "eng/frozen-1.0.json")
for schema in sorted((root / "docs/schemas").glob("*.schema.json")):
    collect("docs/schemas", schema)
for pattern in ("Stress-v*.json", "Compatibility-v*.json"):
    for report in sorted((root / "docs").glob(pattern)):
        collect("docs", report)
for folder in ("src", "tests", "samples", "docs", "eng"):
    for path in sorted((root / folder).rglob("*")):
        if path.is_relative_to(root / "samples/OpenRA"):
            continue
        if path.is_relative_to(root / "samples/Oligopoly/Game"):
            continue
        if {"bin", "obj", "__pycache__"}.intersection(path.relative_to(root).parts):
            continue
        if path.is_file() and (path.suffix in (".cs", ".csproj", ".targets", ".md", ".py") or
                               (folder == "docs" and path.match("Audit-v*.html"))):
            collect(path.parent.relative_to(root), path)

for project in ("Astra.Mixin", "Astra.Mixin.Weaver", "Astra.Mixin.Runtime", "Astra.Mixin.Cli"):
    collect("packages", root / "artifacts/packages" / f"{project}.{version}.nupkg")
collect("packages", cache / "mono.cecil/0.11.6/mono.cecil.0.11.6.nupkg")
collect("packages", composition_package())
published = root / "src/Astra.Mixin.Cli" / output / "publish"
for path in sorted(published.iterdir()):
    if path.suffix in (".dll", ".json"):
        collect("cli", path)
if "cli/Astra.Mixin.Cli.dll" not in inputs:
    raise FileNotFoundError("Run dotnet pack before bundling.")
for filename in ("Orchard.dll", "Orchard.deps.json", "Orchard.runtimeconfig.json"):
    collect("demo/orchard", root / "samples/Orchard" / output / filename)
for filename in ("FarmStand.dll", "FarmStand.deps.json", "FarmStand.runtimeconfig.json"):
    collect("demo/farmstand", root / "samples/FarmStand" / output / filename)
for mod in ("Contracts", "Ledger", "Receipt"):
    folder = "demo/farmstand" if mod == "Contracts" else "demo/farmstand/mods"
    collect(folder, root / "samples/FarmStandMods" / mod / output / f"FarmStand.{mod}.dll")
for filename in ("Shop.dll", "Shop.deps.json", "Shop.runtimeconfig.json"):
    collect("demo", root / "samples/Shop" / output / filename)
for mod in ("Shipping", "Discount"):
    collect("demo/mods", root / "samples" / mod / output / (mod + ".dll"))

for name in ("Bakery.dll", "Bakery.runtimeconfig.json", "Bakery.deps.json"):
    collect("demo/bakery", root / "samples/Bakery" / output / name)
collect("demo/bakery/mods", root / "samples/BakeryPromo" / output / "BakeryPromo.dll")
collect("demo/diagnostics", root / "samples/PlanStats" / output / "PlanStats.dll")

climb = root / "samples/Climb"
for name in ("Climb.App.dll", "Climb.App.runtimeconfig.json", "Climb.App.deps.json"):
    collect("demo/climb", climb / "App" / output / name)
for mod in ("Bonus", "Event"):
    collect("demo/climb/mods", climb / mod / output / f"Climb.{mod}.dll")

workshop = root / "samples/Workshop"
for suffix in (".dll", ".deps.json", ".runtimeconfig.json"):
    collect("demo/workshop", workshop / "App" / output / ("Workshop.App" + suffix))
collect("demo/workshop/mods", workshop / "Rules" / output / "Workshop.Rules.dll")

generic = root / "samples/Generic"
for part in ("App", "Broken"):
    for suffix in (".dll", ".deps.json", ".runtimeconfig.json"):
        collect("demo/generic/" + part.lower(), generic / part / output / ("Generic.App" + suffix))
collect("demo/generic/mods", generic / "Rules" / output / "Generic.Rules.dll")

beacon = root / "samples/Beacon"
for suffix in (".dll", ".deps.json", ".runtimeconfig.json"):
    collect("demo/beacon", beacon / "App" / output / ("Beacon.App" + suffix))
collect("demo/beacon/mods", beacon / "Rules" / output / "Beacon.Rules.dll")
collect("demo/beacon/policy", beacon / "Policy" / output / "Beacon.Policy.dll")

twin = root / "samples/Twin"
for part in ("App", "Broken"):
    for suffix in (".dll", ".deps.json", ".runtimeconfig.json"):
        collect("demo/twin/" + part.lower(), twin / part / output / ("Twin.App" + suffix))
collect("demo/twin/mods", twin / "Rules" / output / "Twin.Rules.dll")

studio = root / "samples/Studio"
for suffix in (".dll", ".deps.json", ".runtimeconfig.json"):
    collect("demo/studio", studio / "App" / output / ("Studio.App" + suffix))
for part in ("Markers", "Overlap", "Review", "Reversed"):
    folder = "mods" if part == "Markers" else part.lower()
    collect("demo/studio/" + folder, studio / part / output / "Studio.Markers.dll")

station = root / "samples/Station"
for part in ("Dev", "Ship", "Upgrade"):
    for suffix in (".dll", ".runtimeconfig.json", ".deps.json"):
        collect("demo/station/" + part.lower(), station / part / output / ("Station.App" + suffix))
collect("demo/station/mods", station / "Promo" / output / "Station.Promo.dll")
collect("samples/Station/Promo", station / "Promo/ship.astra-map.json")

signal = root / "samples/Signal"
for suffix in (".dll", ".runtimeconfig.json", ".deps.json"):
    collect("demo/signal", signal / "App" / output / ("Signal.App" + suffix))
collect("demo/signal/mods", signal / "Rules" / output / "Signal.Rules.dll")

receipt = root / "samples/Receipt"
for suffix in (".dll", ".runtimeconfig.json", ".deps.json"):
    collect("demo/receipt", receipt / "App" / output / ("Receipt.App" + suffix))
collect("demo/receipt/mods", receipt / "Rules" / output / "Receipt.Rules.dll")
collect("demo/receipt/points", receipt / "Points" / output / "Receipt.Points.dll")

pulse = root / "samples/Pulse"
for suffix in (".dll", ".runtimeconfig.json", ".deps.json"):
    collect("demo/pulse", pulse / "App" / output / ("Pulse.App" + suffix))
for mod in ("Guard", "Scale", "Stats", "Tariff", "Fixed"):
    collect("demo/pulse/conflict" if mod == "Fixed" else "demo/pulse/mods",
            pulse / mod / output / f"Pulse.{mod}.dll")
    collect("demo/pulse/profile", pulse / mod / output / f"Pulse.{mod}.dll")
for manifest in sorted((pulse / "Profiles").glob("*.json")):
    collect("samples/Pulse/Profiles", manifest)
    collect("demo/pulse/profile", manifest)

parcel = root / "samples/Parcel"
for name in ("Parcel.Desk.dll", "Parcel.Desk.runtimeconfig.json", "Parcel.Desk.deps.json"):
    collect("demo/parcel", parcel / "Desk" / output / name)
for mod in ("Member", "Allowance"):
    collect("demo/parcel/mods", parcel / mod / output / f"Parcel.{mod}.dll")

roastery = root / "samples/Roastery"
for name in ("Roastery.App.dll", "Roastery.App.runtimeconfig.json", "Roastery.App.deps.json"):
    collect("demo/roastery", roastery / "App" / output / name)
for mod in ("Rates", "Labels"):
    collect("demo/roastery/mods", roastery / mod / output / f"Roastery.{mod}.dll")
collect("demo/roastery/extra", roastery / "Exact" / output / "Roastery.Exact.dll")

library = root / "samples/Library"
for name in ("Library.App.dll", "Library.App.runtimeconfig.json", "Library.App.deps.json", "Library.Core.dll"):
    collect("demo/library", library / "App" / output / name)
for mod in ("Fees", "Loans"):
    collect("demo/library/mods", library / mod / output / f"Library.{mod}.dll")

ledger = root / "samples/Ledger"
for name in ("Ledger.App.dll", "Ledger.App.runtimeconfig.json", "Ledger.App.deps.json"):
    collect("demo/ledger", ledger / "App" / output / name)
for mod in ("Bonus", "Pair"):
    collect("demo/ledger/mods", ledger / mod / output / f"Ledger.{mod}.dll")
for mod in ("Rewards", "Promo", "Rate"):
    collect("demo/rewards/mods", ledger / mod / output / f"Ledger.{mod}.dll")
collect("demo/rewards/lib", ledger / "Api" / output / "Ledger.Api.dll")

notebook = root / "samples/Notebook"
for name in ("Notebook.App.dll", "Notebook.App.runtimeconfig.json", "Notebook.App.deps.json"):
    collect("demo/notebook", notebook / "App" / output / name)
collect("demo/notebook/mods", notebook / "Journal" / output / "Notebook.Journal.dll")

printlab = root / "samples/PrintLab"
for variant in ("App", "Changed", "Partial"):
    for name in ("PrintLab.App.dll", "PrintLab.App.runtimeconfig.json", "PrintLab.App.deps.json"):
        collect("demo/printlab/" + variant.lower(), printlab / variant / output / name)
collect("demo/printlab/mods", printlab / "Offer" / output / "PrintLab.Offer.dll")

transit = root / "samples/Transit"
for variant in ("App", "Renamed", "Both", "Missing"):
    for name in ("Transit.App.dll", "Transit.App.runtimeconfig.json", "Transit.App.deps.json"):
        collect("demo/transit/" + variant.lower(), transit / variant / output / name)
collect("demo/transit/mods", transit / "Pass" / output / "Transit.Pass.dll")

market = root / "samples/Market"
for name in ("Market.App.dll", "Market.App.runtimeconfig.json", "Market.App.deps.json",
             "Market.Catalog.dll", "Market.Pricing.dll"):
    collect("demo/market", market / "App" / output / name)
collect("demo/market/mods", market / "Promo" / output / "Market.Promo.dll")
collect("demo/market/lib", market / "Rules" / output / "Market.Rules.dll")
for plugin in ("Standard", "Flash", "Fee", "Promo"):
    collect("demo/market/profiles", market / plugin / output / f"Market.{plugin}.dll")
for profile in sorted((market / "Profiles").glob("*.json")):
    collect("demo/market/profiles", profile)
    collect("samples/Market/Profiles", profile)

collect("samples/OrchardMods", root / "samples/OrchardMods/Play.cmd")
for filename in ("Directory.Build.props", "Oligopoly-Lab.slnx", "Play.cmd"):
    collect("samples/Oligopoly", root / "samples/Oligopoly" / filename)
for filename in SAMPLE_FILES:
    collect(Path("samples/OpenRA") / Path(filename).parent, root / "samples/OpenRA" / filename)
for filename in ("Directory.Build.props", "NuGet.Config", "UpgradeLab.slnx", "Rehearse.proj", "Start.cmd"):
    collect("samples/UpgradeLab", root / "samples/UpgradeLab" / filename)

manifest = []
with ZipFile(archive, "x", ZIP_DEFLATED, compresslevel=9) as bundle:
    for name, path in sorted(inputs.items()):
        data = path.read_bytes()
        manifest.append(f"{sha256(data).hexdigest()}  {name}\n")
        bundle.writestr(package_id + "/" + name, data)
    bundle.writestr(package_id + "/SHA256SUMS", "".join(manifest))

with sidecar.open("x", encoding="ascii", newline="\n") as stream:
    stream.write(f"{sha256(archive.read_bytes()).hexdigest()}  {archive.name}\n")
print(f"{archive} | {len(inputs)} files + hashes | {archive.stat().st_size:,} bytes")
