"""Verify per-class planning, callback cancellation and transactional export in Twin."""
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
    root = ROOT / ("demo/twin" if opt.bundle else "samples/Twin")
    app = (root / "app" if opt.bundle else root / "App" / out) / "Twin.App.dll"
    broken = (root / "broken" if opt.bundle else root / "Broken" / out) / app.name
    rules = (root / "mods" if opt.bundle else root / "Rules" / out) / "Twin.Rules.dll"
    originals = {p: sha256(p.read_bytes()).digest() for p in (app, broken, rules)}

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, timeout=120, encoding="utf-8")
        require(p.returncode == code, f"{args} returned {p.returncode}\n{p.stdout}\n{p.stderr}")
        return p.stdout.strip()

    def command(task, host, *args, code=0):
        return run(cli, task, host, "--mod", rules, *args, code=code)

    def audit(label, host, *args, code=0):
        path = work / f"Audit-v{VERSION}-Twin{label}.html"
        data = json.loads(command("audit", host, *args, "--json", "--html", path, code=code))
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / path.name).open("xb") as output:
                output.write(path.read_bytes())
        return data, path.read_text(encoding="utf-8")

    require(run(app) == run(broken) == "north=12 south=18", "unexpected original prices")
    expected = "north=10 south=19"
    text = command("plan", app, "--json")
    plan = json.loads(text)
    names = ["Twin.North", "Twin.South"]
    require(plan["SchemaVersion"] == PLAN and [m["TargetType"] for m in plan["MixinTargets"]] == names, "owners")
    require([(g["TargetType"], g["Matched"]) for g in plan["Groups"]] == [(s, 1) for s in names], "group bounds")
    require(len(plan["Hooks"]) == 4 and sum(h["CallbackId"] == "voucher" and h["CancelOnSet"]
                                          for h in plan["Hooks"]) == 2, "callback dispatch")
    baseline = work / "双店 plan.json"
    baseline.write_text(text, encoding="utf-8")
    ready, page = audit("", app, "--baseline", baseline)
    plain = command("plan", app)
    require(ready["Status"] == "Ready" and ready["MixinTargets"] == plan["MixinTargets"] and
            all(s in page and s in plain for s in names + ["voucher", "CancelOnSet"]), "missing diagnostic")
    require(command("run", app, "--baseline", baseline) == expected, "independent branches")
    print("PASS Twin shared ID, interface receiver, static bridges, cancellation and two group bounds")

    invalid, page = audit("Broken", broken, code=2)
    finding, = [f for f in invalid["Findings"] if f["Code"] == "AM196"]
    require(finding["Target"] == "Twin.South" and invalid["Status"] == "Blocked" and
            "AM196" in page and [g["Matched"] for g in invalid["Groups"]] == [1, 0], "wrong failed class")
    command("weave", broken, "--out", work / "bad", code=2)
    require(not (work / "bad").exists() and not list(work.glob("*.stage-*")), "partial output")
    verify = ("--verify-il", opt.verifier.resolve()) if opt.verifier else ()
    target = work / "standalone"
    command("weave", app, "--baseline", baseline, "--out", target, *verify)
    require(run(target / app.name) == expected and json.loads((target / "astra-plan.json").read_text(
        encoding="utf-8")) == plan, "standalone")
    require(all(sha256(p.read_bytes()).digest() == h for p, h in originals.items()), "originals modified")
    print("PASS Twin AM196 isolates the missing second method, no partial output, verified standalone")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-twin-") as tmp:
        check(parser.parse_args(), Path(tmp))
