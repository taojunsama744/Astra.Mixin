"""Exercise the split Market app with a Release build, or with --bundle after extraction."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
BIN = Path("bin/Release/net11.0")


def require(ok, detail):
    if not ok:
        raise RuntimeError(detail)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()


def check(folder, bundle, verifier):
    inputs = folder / "输入 文件"
    app = inputs / "商店 A"
    mods = inputs / "插件 B"
    libs = inputs / "折扣 规则"
    out = folder / "已导出 C"
    for path in (app, mods, libs):
        path.mkdir(parents=True)
    if bundle:
        cli = ROOT / "cli/Astra.Mixin.Cli.dll"
        source = ROOT / "demo/market"
        promo = source / "mods"
        rules = source / "lib"
    else:
        cli = ROOT / "src/Astra.Mixin.Cli" / BIN / "Astra.Mixin.Cli.dll"
        source = ROOT / "samples/Market/App" / BIN
        promo = ROOT / "samples/Market/Promo" / BIN
        rules = ROOT / "samples/Market/Rules" / BIN
    for name in ("Market.App.dll", "Market.App.runtimeconfig.json", "Market.App.deps.json",
                 "Market.Catalog.dll", "Market.Pricing.dll"):
        shutil.copy2(source / name, app / name)
    shutil.copy2(promo / "Market.Promo.dll", mods / "Market.Promo.DLL")
    shutil.copy2(rules / "Market.Rules.dll", libs / "Market.Rules.dll")
    (libs / "Unrelated.dll").write_bytes(b"unused")
    originals = {p: digest(p) for p in inputs.rglob("*") if p.is_file()}

    def run(*args, code=0):
        cmd = ["dotnet", *args]
        result = subprocess.run(cmd, cwd=folder, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                encoding="utf-8", errors="replace", timeout=45)
        require(result.returncode == code, f"{cmd} returned {result.returncode}\n{result.stdout}")
        return result.stdout.strip()

    host = app / "Market.App.dll"
    args = (host, "--mods", mods, "--lib", libs)
    require(run(host) == "units=4 total=20", "wrong clean baseline")
    require(run(cli, "run", host) == "units=4 total=20", "wrong no-mod baseline")
    plan = json.loads(run(cli, "plan", *args, "--json"))
    changes = [(d["Name"], d["IsHostLibrary"], d["Woven"]) for d in plan["Dependencies"]]
    require(changes == [("Market.Catalog", True, False), ("Market.Pricing", True, True),
                        ("Market.Rules", False, False)], str(changes))
    require([h["TargetAssembly"] for h in plan["Hooks"]] == ["Market.App", "Market.Pricing"], "wrong targets")
    require(run(cli, "run", *args) == "units=4 total=18", "wrong modded total")
    require(run(cli, "run", *args, "--", "7") == "units=7 total=30", "wrong arguments")
    print("PASS paths with spaces and Unicode, uppercase DLL, two targets, separate helper, arguments")

    bad = folder / "rejected"
    failure = run(cli, "weave", host, "--mods", mods, "--out", bad, code=2)
    require("AM150" in failure and "Market.Rules" in failure and not bad.exists(), failure)
    require(not list(folder.glob("rejected.stage-*")), "staging directory leaked")
    print("PASS missing dependency diagnosed before export, no partial output")

    proof = ("--verify-il", verifier.resolve()) if verifier else ()
    report = run(cli, "weave", *args, "--out", out, *proof)
    if verifier:
        require(all(name in report for name in ("Market.App.dll", "Market.Pricing.dll", "Market.Rules.dll",
                                                 "Market.Promo.dll", "Market.Catalog.dll", "Astra.Mixin.dll")),
                "incomplete export verification")
        print(report)
    require(json.loads((out / "astra-plan.json").read_text(encoding="utf-8")) == plan, "plan changed")
    require(digest(out / host.name) == plan["OutputSha256"], "exported entry hash differs")
    for d in plan["Dependencies"]:
        name = d["Name"] + ".dll"
        original = (app if d["IsHostLibrary"] else libs) / name
        require(digest(original) == d["OriginalSha256"] and digest(out / name) == d["OutputSha256"], name)
        require((digest(original) != digest(out / name)) == d["Woven"], name)
    require(not (out / "Unrelated.dll").exists(), "copied unrelated files")
    require(all(digest(p) == sha for p, sha in originals.items()), "modified inputs")
    inputs.rename(folder / "offline")
    require(run(out / host.name) == "units=4 total=18", "standalone app lost a dependency")
    print("PASS deterministic manifest, input hashes and standalone export with originals moved")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true", help="use the prebuilt CLI and demos in the release ZIP")
    parser.add_argument("--verifier", type=Path)
    options = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="astra-market-") as tmp:
        check(Path(tmp), options.bundle, options.verifier)
