"""Verify closed generic dispatch, signature validation and transactional export."""
import argparse
from hashlib import sha256
from html import escape
import json
from pathlib import Path
import subprocess
import tempfile

from check_freeze import PLAN
from check_pulse import ROOT, VERSION, require


def check(opt, work):
    out = Path("bin") / opt.configuration / "net11.0"
    cli = (ROOT / "cli" if opt.bundle else ROOT / "src/Astra.Mixin.Cli" / out) / "Astra.Mixin.Cli.dll"
    root = ROOT / ("demo/generic" if opt.bundle else "samples/Generic")
    app = (root / "app" if opt.bundle else root / "App" / out) / "Generic.App.dll"
    broken = (root / "broken" if opt.bundle else root / "Broken" / out) / app.name
    rules = (root / "mods" if opt.bundle else root / "Rules" / out) / "Generic.Rules.dll"
    originals = {p: sha256(p.read_bytes()).digest() for p in (app, broken, rules)}

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, timeout=120, encoding="utf-8")
        require(p.returncode == code, f"{args} returned {p.returncode}\n{p.stdout}\n{p.stderr}")
        return p.stdout.strip()

    def command(task, host, *args, code=0):
        return run(cli, task, host, "--mod", rules, *args, code=code)

    def audit(label, host, *args, code=0):
        path = work / f"Audit-v{VERSION}-Generic{label}.html"
        data = json.loads(command("audit", host, *args, "--json", "--html", path, code=code))
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / path.name).open("xb") as output:
                output.write(path.read_bytes())
        return data, path.read_text(encoding="utf-8")

    original = "boxes=4,red tags=A,7,A cost=10,10 units=5"
    expected = "boxes=8,red tags=A!,7,A cost=8,10 units=6"
    require(run(app) == run(broken) == original, "unexpected original output")
    text = command("plan", app, "--json")
    plan = json.loads(text)
    hooks = plan["Hooks"]
    bindings = [h["GenericBinding"] for h in hooks if h["GenericBinding"]]
    require(plan["SchemaVersion"] == PLAN and len(hooks) == 4 and len(bindings) == 3, "generic bindings")
    require(len({b["Helper"] for b in bindings}) == 3 and
            sorted((len(b["TypeArguments"]), len(b["MethodArguments"])) for b in bindings) ==
            [(0, 1), (1, 0), (1, 1)], "wrong helper identity")
    require(any("Keep<System.Int32>(System.Int32)" in m for h in hooks for m in h["Members"]), "call view")
    baseline = work / "绑定 plan.json"
    baseline.write_text(text, encoding="utf-8")
    ready, page = audit("", app, "--baseline", baseline)
    plain = command("plan", app)
    require(ready["Status"] == "Ready" and "Box`1&lt;System.Int32&gt;" in page and
            all(b["Helper"] in plain and escape(b["Helper"]) in page for b in bindings), "missing closed identity")
    require(command("run", app, "--baseline", baseline) == expected, "wrong closed dispatch")
    print("PASS Generic class, method, shadow, call selector and fallback isolation")

    invalid, page = audit("Broken", broken, code=2)
    require(invalid["Status"] == "Blocked" and "AM332" in page and
            any(f["Code"] == "AM332" and f["Id"] == "inventory.packing" for f in invalid["Findings"]),
            "changed constraint did not block")
    altered = json.loads(text)
    next(h for h in altered["Hooks"] if h["GenericBinding"])["GenericBinding"]["Helper"] = "fake"
    bad = work / "tampered.json"
    bad.write_text(json.dumps(altered), encoding="utf-8")
    require("AM160" in command("audit", app, "--baseline", bad, "--json", code=2), "tampered helper")
    command("weave", broken, "--out", work / "bad", code=2)
    require(not (work / "bad").exists() and not list(work.glob("*.stage-*")), "partial output")
    verify = ("--verify-il", opt.verifier.resolve()) if opt.verifier else ()
    target = work / "standalone"
    command("weave", app, "--baseline", baseline, "--out", target, *verify)
    require(run(target / app.name) == expected and json.loads((target / "astra-plan.json").read_text(
        encoding="utf-8")) == plan, "standalone")
    require(all(sha256(p.read_bytes()).digest() == h for p, h in originals.items()), "originals modified")
    print("PASS Generic AM332 blocks changed constraints, no partial output, verified standalone")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-generic-") as tmp:
        check(parser.parse_args(), Path(tmp))
