"""Exercise trusted InjectionPoint providers in real CLI processes and an exported application."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

from check_freeze import PLAN
from check_pulse import ROOT, VERSION, require


def check(opt, work):
    output = Path("bin") / opt.configuration / "net11.0"
    cli = (ROOT / "cli" if opt.bundle else ROOT / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll"
    receipt = ROOT / ("demo/receipt" if opt.bundle else "samples/Receipt")
    app = (receipt if opt.bundle else receipt / "App" / output) / "Receipt.App.dll"
    rule = (receipt / "mods" if opt.bundle else receipt / "Rules" / output) / "Receipt.Rules.dll"
    extension = (receipt / "points" if opt.bundle else receipt / "Points" / output) / "Receipt.Points.dll"
    originals = {p: sha256(p.read_bytes()).digest() for p in [app, rule, extension]}
    points = work / "扩展 tools"
    points.mkdir()
    provider = points / extension.name
    shutil.copy2(extension, provider)
    use = ("--point", str(provider) + "::Receipt.Points.NamedLine")
    other = ("--point", str(provider) + "::Receipt.Points.RevisedLine")
    mods = ("--mod", rule)

    def run(*args, code=0):
        proc = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, encoding="utf-8", timeout=120)
        require(proc.returncode == code, f"Expected {code}, got {proc.returncode} for {args}\n{proc.stdout}\n{proc.stderr}")
        return proc

    def audit(title, code, *args):
        path = work / f"Audit-v{VERSION}-{title}.html"
        report = json.loads(run(cli, "audit", app, *mods, *args, "--html", path, "--json", code=code).stdout)
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / path.name).open("xb") as out:
                out.write(path.read_bytes())
        return report, path.read_text(encoding="utf-8")

    require(run(app).stdout.strip() == "total=45 observed=0", "original")
    blocked, page = audit("PointMissing", 2)
    require(blocked["Status"] == "Blocked" and "AM251" in page, "implicit executable discovery")
    run(cli, "plan", app, *mods, "--point", str(provider), code=1)
    invalid = json.loads(run(cli, "audit", app, *mods, "--point", str(provider) + "::Missing", "--json", code=2).stdout)
    require(invalid["Findings"][0]["Code"] == "AM255", "provider loader")
    require("AM250" in run(cli, "plan", app, *mods, *use, *other, code=2).stderr, "duplicate provider")
    print("PASS missing, malformed, nonexistent and duplicate point registrations")

    require(run(cli, "run", app, *mods, *use).stdout.strip() == "total=60 observed=1", "runtime")
    text = run(cli, "plan", app, *mods, *use, "--json").stdout
    plan = json.loads(text)
    require(plan["SchemaVersion"] == PLAN and len(plan["Hooks"]) == 2, "hook count")
    require([h["Point"] for h in plan["Hooks"]] == ["ModifyArg", "Custom"], "point order")
    require(plan["Hooks"][0]["Offsets"] == plan["Hooks"][1]["Offsets"], "different site")
    for h in plan["Hooks"] + plan["Selections"]:
        p = h["CustomPoint"]
        require(p["Id"] == "receipt.named" and p["Argument"] == "ink" and p["Revision"] == "1" and
                p["Provider"] == "Receipt.Points/Receipt.Points.NamedLine", "missing point details")
    require("paper" not in text and str(work) not in text, "nonselected literal or temporary path in plan")
    require("receipt.named" in run(cli, "plan", app, *mods, *use).stdout, "text plan")
    local = ("--point", str(extension) + "::Receipt.Points.NamedLine")
    require(run(cli, "plan", app, *mods, *local, "--json").stdout == text, "relocation")
    baseline = work / "known.json"
    baseline.write_text(text, encoding="utf-8")
    compare = ("--baseline", baseline)
    ready, page = audit("Point", 0, *use, *compare)
    require(ready["Status"] == "Ready" and "自定义注入点" in page and "receipt.named" in page, "ready report")
    require(all(h["CustomPoint"]["Id"] == "receipt.named" for h in ready["Sites"][0]["Chain"]), "site metadata")
    print("PASS custom point, literal match, typed argument filter, stable offsets and path-independent plan")

    drift, page = audit("PointChange", 3, *other, *compare)
    require(drift["Status"] == "Review" and {f["Code"] for f in drift["Findings"]} == {"AM254"} and
            "RevisedLine" in page, "review")
    stop = work / "blocked"
    require(not run(cli, "run", app, *mods, *other, *compare, code=3).stdout, "executed after review")
    run(cli, "weave", app, *mods, *other, *compare, "--out", stop, code=3)
    run(cli, "weave", app, *mods, "--out", stop, code=2)
    require(not stop.exists() and not list(work.glob("*.stage-*")), "partial export")

    shutil.copy2(rule, work)
    (work / "rules.json").write_text(json.dumps({
        "schema": 1, "id": "receipt", "version": "1.0.0", "assembly": rule.name,
        "mixins": [{"id": "receipt.ink", "feature": "ink"}]
    }), encoding="utf-8")
    profile = work / "profile.json"
    for flags in ([], ["ink"]):
        profile.write_text(json.dumps({"schema": 1, "plugins": ["rules.json"], "features": flags}), encoding="utf-8")
        expected = "total=60 observed=1" if flags else "total=45 observed=0"
        require(run(cli, "run", app, "--profile", profile, *(use if flags else ())).stdout.strip() == expected,
                "profile selection")
    require("AM251" in run(cli, "audit", app, "--profile", profile, code=2).stdout, "implicit registration in profile")
    print("PASS AM254 review despite identical host bytes, no partial output and per-profile activation")

    export = work / "standalone"
    verifier = ("--verify-il", opt.verifier.resolve()) if opt.verifier else ()
    run(cli, "weave", app, *mods, *use, *compare, "--out", export, *verifier)
    require(json.loads((export / "astra-plan.json").read_text(encoding="utf-8")) == plan, "exported plan")
    require(not (export / provider.name).exists(), "unexpected planning dependency")
    provider.rename(points / "offline")
    require(run(export / app.name).stdout.strip() == "total=60 observed=1", "standalone after provider removal")
    require(all(sha256(p.read_bytes()).digest() == h for p, h in originals.items()), "changed input")
    print("PASS exported application runs with the registered provider removed and original inputs intact")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-points-") as tmp:
        check(parser.parse_args(), Path(tmp))
