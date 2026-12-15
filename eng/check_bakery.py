"""Check the instruction-level example with a Release build, or pass --bundle for an extracted ZIP."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
BIN = Path("bin/Release/net11.0")


def check(bundle, directory):
    if bundle:
        cli = ROOT / "cli/Astra.Mixin.Cli.dll"
        host = ROOT / "demo/bakery/Bakery.dll"
        mod = ROOT / "demo/bakery/mods/BakeryPromo.dll"
    else:
        cli = ROOT / "src/Astra.Mixin.Cli" / BIN / "Astra.Mixin.Cli.dll"
        host = ROOT / "samples/Bakery" / BIN / "Bakery.dll"
        mod = ROOT / "samples/BakeryPromo" / BIN / "BakeryPromo.dll"

    def run(*args):
        return subprocess.run(["dotnet", *args], cwd=directory, check=True, timeout=45,
                              stdout=subprocess.PIPE, encoding="utf-8").stdout.strip()

    def require(condition, detail):
        if not condition:
            raise RuntimeError(detail)

    args = host, "--mod", mod
    plan = json.loads(run(cli, "plan", *args, "--json"))
    hooks = plan["Hooks"]
    require([h["Point"] for h in hooks] == ["Invoke", "ModifyArg", "Redirect", "Invoke", "Field"], hooks)
    before, change, redirect, after, posted = hooks
    require(before["Shift"] == "Before" and after["Shift"] == "After", hooks)
    require(all(h["Offsets"] == before["Offsets"] and h["Sites"] == 1 for h in hooks[:4]), hooks)
    require(posted["Access"] == "Write" and posted["Shift"] == "After", posted)
    require(change["Slice"] == redirect["Slice"] and change["ArgumentIndex"] == 0, change)
    require(change["Slice"]["StartOffset"] <= change["Offsets"][0] <= change["Slice"]["EndOffset"], change)
    require("::Charge(" in before["Members"][0] and "::Offer" in posted["Members"][0], hooks)
    print("PASS five hooks, two physical sites, before/after, field write and slice range")
    require(run(host) == "regular=5 offer=20 total=25", "Wrong baseline")
    out = directory / "bakery-export"
    run(cli, "weave", *args, "--out", out)
    require(plan == json.loads((out / "astra-plan.json").read_text(encoding="utf-8")), "Plan drift")
    for n, price in [(2, 8), (4, 12), (7, 24)]:
        lines = ["before-offer", "after-offer", f"posted={price}", f"regular=5 offer={price} total={5 + price}"]
        require(run(cli, "run", *args, "--", str(n)).splitlines() == lines, f"In-memory checkout {n}")
        require(run(out / "Bakery.dll", str(n)).splitlines() == lines, f"Exported checkout {n}")
    require(plan["OriginalSha256"] == hashlib.sha256(host.read_bytes()).hexdigest().upper(), "Input modified")
    require(plan["OutputSha256"] == hashlib.sha256((out / "Bakery.dll").read_bytes()).hexdigest().upper(), "Bad output")
    print("PASS real checkout at 2, 4 and 7 units, stable original, matching export")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true")
    with tempfile.TemporaryDirectory(prefix="astra-bakery-") as work:
        check(parser.parse_args().bundle, Path(work))
