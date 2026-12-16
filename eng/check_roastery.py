"""Exercise typed local capture, literal changes and exclusive operation redirects in the CLI."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import tempfile

from check_freeze import PLAN
from check_pulse import ROOT, VERSION, require


def check(opt, work):
    out = Path("bin") / opt.configuration / "net11.0"
    cli = (ROOT / "cli" if opt.bundle else ROOT / "src/Astra.Mixin.Cli" / out) / "Astra.Mixin.Cli.dll"
    sample = ROOT / ("demo/roastery" if opt.bundle else "samples/Roastery")

    def image(name, folder="mods"):
        parent = sample / folder if opt.bundle else sample / name / out
        return parent / f"Roastery.{name}.dll"

    app, rates, labels, exact = image("App", ""), image("Rates"), image("Labels"), image("Exact", "extra")
    inputs = {p: sha256(p.read_bytes()).digest() for p in (app, rates, labels, exact)}
    mods = ("--mod", rates, "--mod", labels)

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, timeout=120, encoding="utf-8")
        require(p.returncode == code, f"{args} returned {p.returncode}\\n{p.stdout}\\n{p.stderr}")
        return p.stdout.strip()

    def audit(name, *args, code=0):
        path = work / f"Audit-v{VERSION}-Roastery{name}.html"
        audit = json.loads(run(cli, "audit", app, *mods, *args, "--json", "--html", path, code=code))
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / path.name).open("xb") as output:
                output.write(path.read_bytes())
        return audit, path.read_text(encoding="utf-8")

    require(run(app) == "retail total=9", "original order")
    require(run(cli, "run", app, "--mod", rates) == "retail total=13", "special price and wrap")
    require(run(cli, "run", app, "--mod", labels).splitlines() ==
            ["beans=8 packing=1", "retail-gift total=10"], "label only")
    expected = ["beans=10 packing=3", "retail-gift total=15"]
    text = run(cli, "plan", app, *mods, "--json")
    require(text == run(cli, "plan", app, "--mod", labels, "--mod", rates, "--json"), "plugin order")
    plan = json.loads(text)
    require(plan["SchemaVersion"] == PLAN and len(plan["Hooks"]) == 5, "schema and hook count")
    typed, = [h for h in plan["Hooks"] if h["Point"] == "ModifyVariable"]
    capture, = [h for h in plan["Hooks"] if h["Point"] == "InvokeAssign"]
    require(typed["LocalTypeOrdinal"] == 1 and typed["LocalIndex"] == 1 and
            typed["Offsets"] == capture["Offsets"] and
            [c["TypeOrdinal"] for c in capture["CapturedLocals"]] == [0, 1], "slot and assignment")
    view, = json.loads(run(cli, "locals", app, "Roastery.Order::Prepare", "--json"))
    store, = [s for s in view["Sites"] if s["Offset"] == typed["Offsets"][0]]
    require(store["Live"] == [0] and store["LiveAfter"] == [0, 1] and
            any(s["LoadedLocal"] == 1 for s in view["Sites"]), "live before and after")
    require("retail" not in text and "ldstr sha256=" in text, "literal privacy")
    baseline = work / "original.json"
    baseline.write_text(text, encoding="utf-8")
    compare = ("--baseline", baseline)
    ready, page = audit("", *compare)
    require(ready["Status"] == "Ready" and all(s in page for s in
            ("Field Read", "ArrayWrite", "TypeOrdinal=1", "ldstr sha256=")), "audit labels")
    require(run(cli, "run", app, *mods, *compare).splitlines() == expected, "joint behavior")
    print("PASS Roastery exact types, post-store liveness and four plugin combinations")

    dest = work / "export"
    verify = ("--verify-il", opt.verifier.resolve()) if opt.verifier else ()
    run(cli, "weave", app, *mods, *compare, "--out", dest, *verify)
    require(run(dest / app.name).splitlines() == expected and
            json.loads((dest / "astra-plan.json").read_text(encoding="utf-8")) == plan, "standalone result")
    blocked, page = audit("Conflict", "--mod", exact, code=2)
    conflict, = [x for x in blocked["Findings"] if x["Code"] == "AM134"]
    require(blocked["Status"] == "Blocked" and {p["Id"] for p in conflict["Participants"]} ==
            {"roastery.labels", "roastery.exact"} and "ModifyArray" in page, "array claims")
    run(cli, "weave", app, *mods, "--mod", exact, "--out", work / "blocked", code=2)
    require(not (work / "blocked").exists() and not list(work.glob("*.stage-*")), "partial output")

    typed["LocalTypeOrdinal"] = None
    baseline.write_text(json.dumps(plan), encoding="utf-8")
    changed = json.loads(run(cli, "audit", app, *mods, *compare, "--json", code=3))
    require(changed["Status"] == "Review" and any(f["Code"] == "AM163" for f in changed["Findings"]), "rank drift")
    require(not run(cli, "run", app, *mods, *compare, code=3), "ran after selector change")
    require(all(sha256(p.read_bytes()).digest() == digest for p, digest in inputs.items()), "modified inputs")
    print("PASS verified export, AM134 array write conflict and AM163 on changed policy at the same slot")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-roastery-") as folder:
        check(parser.parse_args(), Path(folder))
