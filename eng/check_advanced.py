"""Validate built-in instruction selectors and their assignment anchors in the standalone CLI."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import tempfile

from check_freeze import PLAN
from check_pulse import ROOT, VERSION, require


def check(opt, work):
    output = Path("bin") / opt.configuration / "net11.0"
    cli = (ROOT / "cli" if opt.bundle else ROOT / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll"
    sample = ROOT / ("demo/signal" if opt.bundle else "samples/Signal")
    app = (sample if opt.bundle else sample / "App" / output) / "Signal.App.dll"
    rule = (sample / "mods" if opt.bundle else sample / "Rules" / output) / "Signal.Rules.dll"
    files = {p: sha256(p.read_bytes()).digest() for p in (app, rule)}
    mods = ("--mod", rule)

    def run(*args, code=0):
        result = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, timeout=120, encoding="utf-8")
        require(result.returncode == code, f"{args} returned {result.returncode}\n{result.stdout}\n{result.stderr}")
        return result.stdout

    expected = ["·scaled=4·check", "·scaled=10·check", "low=0 high=11"]
    require(run(app).strip() == "low=0 high=10", "original")
    text = run(cli, "plan", app, *mods, "--json")
    plan = json.loads(text)
    hooks = {h["Point"]: h for h in plan["Hooks"]}
    require(plan["SchemaVersion"] == PLAN and len(hooks) == len(plan["Hooks"]) == 4, "schema and hooks")
    require(hooks["Tail"]["Sites"] == hooks["Jump"]["Sites"] == 1, "tail and conditional branch")
    require(hooks["Multi"]["Sites"] == 2, "constant and invoke union")
    assigned = hooks["InvokeAssign"]
    store = assigned["Offsets"][0]
    require(assigned["Assignments"] == [{"CallOffset": store - 5, "LocalIndex": 0}] and
            assigned["CapturedLocals"][0]["Index"] == 0, "store after call")
    view, = json.loads(run(cli, "locals", app, "Signal.Sensor::Read", "--json"))
    sites = {row["Offset"]: row for row in view["Sites"]}
    require(sites[store]["StoredLocal"] == 0 and sites[hooks["Jump"]["Offsets"][0]]["Jump"] and
            all(offset in sites for hook in hooks.values() for offset in hook["Offsets"]), "locals lookup")
    require("Constant(int 7)" in run(cli, "plan", app, *mods), "selector omitted from text")
    require(run(cli, "run", app, *mods).splitlines() == expected, "runtime")
    print("PASS Signal selects Tail, Jump, Constant, InvokeAssign and de-duplicated sites")

    baseline = work / "signal.json"
    baseline.write_text(text, encoding="utf-8")
    compare = ("--baseline", baseline)
    page = work / f"Audit-v{VERSION}-Signal.html"
    audit = json.loads(run(cli, "audit", app, *mods, *compare, "--html", page, "--json"))
    require(audit["Status"] == "Ready" and len(audit["Sites"]) == 5, "audit")
    chain = next(row["Chain"] for row in audit["Sites"] if row["Offset"] == store)
    require(chain[0]["Assignment"] == assigned["Assignments"][0], "assignment metadata")
    html = page.read_text(encoding="utf-8")
    require(all(label in html for label in ("Jump(Conditional)", "Constant(int 7)", "call IL_", "Tail")), "audit labels")
    if opt.reports:
        opt.reports.mkdir(parents=True, exist_ok=True)
        with (opt.reports / page.name).open("xb") as out:
            out.write(page.read_bytes())
    export = work / "standalone"
    verifier = ("--verify-il", opt.verifier.resolve()) if opt.verifier else ()
    run(cli, "weave", app, *mods, *compare, "--out", export, *verifier)
    require(json.loads((export / "astra-plan.json").read_text(encoding="utf-8")) == plan, "export plan")
    require(run(export / app.name).splitlines() == expected, "export behavior")

    baseline.write_text(text.replace("Jump(Conditional)", "Jump(Any)"), encoding="utf-8")
    review = json.loads(run(cli, "audit", app, *mods, *compare, "--json", code=3))
    require([f["Code"] for f in review["Findings"]] == ["AM198"], "selector-only change")
    require(not run(cli, "run", app, *mods, *compare, code=3), "ran despite changed selector")
    require(all(sha256(p.read_bytes()).digest() == digest for p, digest in files.items()), "mutated input")
    print("PASS assignment audit, standalone export and AM198 for selector drift at identical offsets")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-signal-") as tmp:
        check(parser.parse_args(), Path(tmp))
