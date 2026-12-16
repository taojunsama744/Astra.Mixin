"""Check the offline diagnostic catalogue, overload fix and packaged runtime behavior."""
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
    root = ROOT / ("demo/workshop" if opt.bundle else "samples/Workshop")
    app = (root if opt.bundle else root / "App" / out) / "Workshop.App.dll"
    rules = (root / "mods" if opt.bundle else root / "Rules" / out) / "Workshop.Rules.dll"
    originals = {p: sha256(p.read_bytes()).digest() for p in (app, rules)}

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, timeout=120, encoding="utf-8")
        require(p.returncode == code, f"{args} returned {p.returncode}\n{p.stdout}\n{p.stderr}")
        return p.stdout.strip()

    def command(task, host, *args, code=0):
        return run(cli, task, host, "--mod", rules, *args, code=code)

    def audit(label, host, *args, code=0):
        path = work / f"Audit-v{VERSION}-Workshop{label}.html"
        data = json.loads(command("audit", host, *args, "--json", "--html", path, code=code))
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / path.name).open("xb") as output:
                output.write(path.read_bytes())
        return data, path.read_text(encoding="utf-8")

    catalog = json.loads(run(cli, "explain", "--json"))
    entries = {e["Code"]: e for e in catalog}
    require(len(entries) == len(catalog) == 56 and all(e["Advice"] for e in catalog), "missing diagnostic")
    require(set(entries) == {f"ASA{i:03}" for i in range(1, 48)} | {f"ASG{i:03}" for i in range(1, 9)} | {"ASB001"},
            "incomplete catalog")
    require({k for k, e in entries.items() if e["EditorFix"]} == {"ASA002", "ASA003", "ASA018", "ASA043"}, "wrong fix list")
    require("ParameterTypes" in run(cli, "explain", "asa003") and
            {e["Code"] for e in json.loads(run(cli, "explain", "AM120", "--json"))} == {"ASA003", "ASA034"},
            "missing overload advice")
    require("AM313" in run(cli, "explain", "ASG007"), "bridge link")
    require("net11.0" in run(cli, "explain", "ASB001"), "mod target guidance")
    run(cli, "explain", "ASA999", code=1)
    run(cli, "explain", "ASA003", "ASA002", code=1)
    print("PASS Workshop compiler catalog, reverse lookup and invalid codes")

    expected = "total=13 label=A fee=3"
    require(run(app) == "total=15 label=A fee=4" and command("run", app) == expected, "bad totals")
    text = command("plan", app, "--json")
    plan = json.loads(text)
    require(plan["SchemaVersion"] == PLAN and len(plan["Hooks"]) == 3 and
            sum("::Quote(System.Int32)" in hook["Target"] for hook in plan["Hooks"]) == 1 and
            all("::Quote(System.String)" not in hook["Target"] for hook in plan["Hooks"]), "wrong overload")
    baseline = work / "plan.json"
    baseline.write_text(text, encoding="utf-8")
    ready, page = audit("", app, "--baseline", baseline)
    require(ready["Status"] == "Ready" and "workshop.offers" in page, "audit")
    verify = ("--verify-il", opt.verifier.resolve()) if opt.verifier else ()
    target = work / "standalone"
    command("weave", app, "--baseline", baseline, "--out", target, *verify)
    require(run(target / app.name) == expected, "standalone")
    require(all(sha256(p.read_bytes()).digest() == h for p, h in originals.items()), "originals modified")
    print("PASS Workshop int overload, unchanged label, stack callback, private static invoker and export")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-workshop-") as tmp:
        check(parser.parse_args(), Path(tmp))
