"""Make an editable, offline orchard kit from the release CLI and the contract package."""
import argparse
from hashlib import sha256
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
from zipfile import ZIP_DEFLATED, ZipFile

from check_pulse import ROOT, VERSION, require


def prepare(kit, bundle):
    release = Path("bin/Release/net11.0")
    cli = ROOT / "cli" if bundle else ROOT / "src/Astra.Mixin.Cli" / release / "publish"
    game = ROOT / "demo/orchard" if bundle else ROOT / "samples/Orchard" / release
    packages = ROOT / ("packages" if bundle else "artifacts/packages")
    examples = ROOT / "samples/OrchardMods"
    for folder in ("cli", "demo/orchard", "packages", "docs"):
        (kit / folder).mkdir(parents=True)
    for p in cli.iterdir():
        if p.suffix in (".dll", ".json"):
            shutil.copy2(p, kit / "cli")
    for suffix in (".dll", ".runtimeconfig.json", ".deps.json"):
        shutil.copy2(game / ("Orchard" + suffix), kit / "demo/orchard")
    shutil.copy2(packages / f"Astra.Mixin.{VERSION}.nupkg", kit / "packages")
    for name in ("New-Mod.cmd", "LICENSE", "THIRD-PARTY-NOTICES.md", "docs/GameMods.md"):
        shutil.copy2(ROOT / name, kit / name)
    # Keep references to full-release examples readable in the smaller orchard kit.
    guide = kit / "docs/GameMods.md"
    text = re.sub(r"\[([^\]]+)\]\((?:\.\./samples/OpenRA/|API\.md|Tutorial)[^)]*\)", r"\1（见完整发行包）",
                  guide.read_text(encoding="utf-8"))
    guide.write_text(text, encoding="utf-8", newline="\n")
    shutil.copy2(examples / "Play.cmd", kit)
    readme = (examples / "README.md").read_text(encoding="utf-8").replace("../../docs/", "docs/")
    for folder, plugin, selector, source, mode, options in [
        ("Apples", "farm.apples", "Orchard.Rewards::OpenCrate()", "AppleRewards.cs", "rewards",
         ["--call", "1", "--modify-arg", "1", "--by-id"]),
        ("Basket", "farm.route", "Orchard.Basket::Collect(int)", "BasketRules.cs", "round", ["--call", "3"]),
        ("Festival", "farm.gift", "Orchard.Festival::Reward()", "FestivalGift.cs", "round", ["--optional"])
    ]:
        subprocess.run(["dotnet", "cli/Astra.Mixin.Cli.dll", "new", plugin, "--game", "demo/orchard/Orchard.dll",
                        "--target", selector, "--out", folder, *options], cwd=kit, check=True, timeout=60)
        project = kit / folder
        shutil.copy2(examples / source, project / "Mixin.cs")
        text = (project / "Mod.csproj").read_text(encoding="utf-8")
        require(f"[{VERSION}]" in text and " --</RunArguments>" in text, "unexpected generated project")
        (project / "Mod.csproj").write_text(text.replace(" --</RunArguments>", f" -- {mode}</RunArguments>"),
                                            encoding="utf-8", newline="\n")
        (project / "README.md").write_text(
            f"# {plugin}\n\n修改 [Mixin.cs](Mixin.cs)，双击 Start.cmd 或运行 `dotnet run -c Release`。"
            "三个 Mod 一起运行请用上级目录的 Play.cmd。\n",
            encoding="utf-8", newline="\n")
        readme = readme.replace(f"]({source})", f"]({folder}/Mixin.cs)")
    (kit / "README.md").write_text(readme, encoding="utf-8", newline="\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true", help="use the extracted release")
    parser.add_argument("--output-dir", type=Path, default=ROOT / "artifacts")
    args = parser.parse_args()
    args.output_dir.mkdir(parents=True, exist_ok=True)
    target = args.output_dir / f"Astra-ModKit-{VERSION}.zip"
    checksum = target.with_suffix(".zip.sha256")
    if target.exists() or checksum.exists():
        parser.error("Use an empty output directory. Existing archives are preserved.")
    with tempfile.TemporaryDirectory(prefix="astra-orchard-") as scratch:
        kit = Path(scratch) / target.stem
        prepare(kit, args.bundle)
        with ZipFile(target, "x", ZIP_DEFLATED, compresslevel=9) as archive:
            for file in sorted(kit.rglob("*")):
                if file.is_file():
                    archive.write(file, file.relative_to(kit.parent).as_posix())
    with checksum.open("x", encoding="ascii", newline="\n") as f:
        f.write(sha256(target.read_bytes()).hexdigest() + "  " + target.name + "\n")
    print(target)
