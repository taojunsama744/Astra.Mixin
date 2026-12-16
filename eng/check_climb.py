"""Exercise method, constructor and array composition using two independent plugin DLLs."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import tempfile
from xml.etree import ElementTree

from check_freeze import PLAN

ROOT = Path(__file__).resolve().parents[1]
VERSION = ElementTree.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/Version")


def require(ok, reason):
    if not ok:
        raise RuntimeError(reason)


def check(opt, work):
    output = Path("bin") / opt.configuration / "net11.0"
    cli = (ROOT / "cli" if opt.bundle else ROOT / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll"

    def sample(name):
        if opt.bundle:
            folder = ROOT / "demo/climb"
            if name != "App":
                folder /= "mods"
        else:
            folder = ROOT / "samples/Climb" / name / output
        return folder / f"Climb.{name}.dll"

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, encoding="utf-8", timeout=90)
        require(p.returncode == code, f"Expected {code} for {args}, got {p.returncode}\n{p.stdout}\n{p.stderr}")
        return p

    app, bonus, event = map(sample, ("App", "Bonus", "Event"))
    files = {p: sha256(p.read_bytes()).hexdigest() for p in (app, bonus, event)}
    both = ("--mod", bonus, "--mod", event)
    reverse = ("--mod", event, "--mod", bonus)
    baseline = work / "baseline.json"
    guard = ("--baseline", baseline)
    raw = run(cli, "plan", app, *both, "--json").stdout
    baseline.write_text(raw, encoding="utf-8")
    plan = json.loads(raw)
    require(plan == json.loads(run(cli, "plan", app, *reverse, "--json").stdout), "nondeterministic order")
    # Straight-line sample. Compare sites by original offset, retaining plan order at each site.
    hooks = sorted(plan["Hooks"], key=lambda h: h["Offsets"][0])
    require(plan["SchemaVersion"] == PLAN and [h["Point"] for h in hooks] ==
            ["WrapMethod", "WrapMethod", "ModifyArgs", "ModifyArray", "ModifyArray"], "wrong hook order")
    require([h["Id"] for h in hooks[:2]] == ["climb.event", "climb.bonus"], "wrong nesting")
    require([h["Operation"] for h in hooks[2:]] == ["NewObject", "ArrayWrite", "ArrayRead"], "wrong operation")
    require(hooks[3]["ArrayContext"] and not hooks[4]["ArrayContext"] and
            hooks[3]["ArrayType"].endswith("System.Int32[]"), "array type or context")
    view, = json.loads(run(cli, "locals", app, "Climb.ScoreCard::Record", "--json").stdout)
    require(len([s for s in view["Sites"] if (s["ArrayType"] or "").endswith("System.Int32[]")]) == 2,
            "local inspection lacks array types")
    instructions = {site["Offset"]: site["Instruction"] for site in view["Sites"]}
    for h, op in zip(hooks[2:], ("newobj", "stelem.i4", "ldelem.i4")):
        require(instructions[h["Offsets"][0]].startswith(op), f"wrong opcode for {op}")
    text = run(cli, "plan", app, *both).stdout
    require(all(s in text for s in ("NewObject", "ArrayWrite", "ArrayRead", "WrapMethod")), "plain text plan")

    def audit(label, mods, code):
        report = work / f"Audit-v{VERSION}-Climb{label}.html"
        p = run(cli, "audit", app, *mods, *guard, "--json", "--html", report, code=code)
        result = json.loads(p.stdout)
        require(result["Status"] == ("Ready" if code == 0 else "Review"), "status")
        html = report.read_text(encoding="utf-8")
        require("WrapMethod" in html and all(f["Code"] in html for f in result["Findings"]), "audit details")
        if code == 0:
            require(all(s in html for s in ("NewObject", "ArrayRead", "ArrayWrite", "array, index, value")),
                    "missing operations in HTML")
            require("System.Int32&amp;" in html, "unescaped signature")
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / report.name).open("xb") as dest:
                dest.write(report.read_bytes())
        return result

    ready = audit("", reverse, 0)
    require(len(ready["Sites"]) == 4 and not ready["Findings"], "audit site count")
    require([h["Id"] for h in ready["Sites"][0]["Chain"]] == ["climb.event", "climb.bonus"], "wrapper order")
    for options, saved, shown in (((), 15, 15), (("--mod", bonus), 24, 29), (("--mod", event), 16, 32),
                                  ((*both, *guard), 25, 55)):
        expected = f"gems=5 saved={saved} shown={shown} rounds=1"
        require(run(cli, "run", app, *options).stdout.strip() == expected, expected)
    skip = "gems=0 saved=0 shown=0 rounds=0"
    require(run(cli, "run", app, *both, *guard, "--", "0").stdout.strip() == skip, "outer guard")
    require(run(app).stdout.strip() == "gems=5 saved=15 shown=15 rounds=1", "clean run")
    print("PASS Climb clean/bonus/event/both, score 15/29/32/55 and short circuit")
    review = audit("Change", ("--mod", bonus), 3)
    require(any(f["Code"] == "AM163" for f in review["Findings"]), "missing method removal")
    require(not run(cli, "run", app, "--mod", bonus, *guard, code=3).stdout, "unguarded run")
    blocked = work / "blocked"
    run(cli, "weave", app, "--mod", bonus, *guard, "--out", blocked, code=3)
    require(not blocked.exists(), "partial output")
    invalid = work / "invalid.json"
    bad = json.loads(raw)
    next(h for h in bad["Hooks"] if h["Operation"] == "ArrayWrite")["Operation"] = "ArrayRead"
    invalid.write_text(json.dumps(bad), encoding="utf-8")
    require("AM160" in run(cli, "run", app, *both, "--baseline", invalid, code=2).stderr, "forged read")
    dest = work / "exported climb"
    run(cli, "weave", app, *reverse, *guard, "--out", dest)
    require(json.loads((dest / "astra-plan.json").read_text(encoding="utf-8")) == plan, "exported plan")
    require(run(dest / app.name).stdout.strip() == "gems=5 saved=25 shown=55 rounds=1", "standalone")
    require(run(dest / app.name, "0").stdout.strip() == skip, "standalone guard")
    require(all(sha256(p.read_bytes()).hexdigest() == digest for p, digest in files.items()), "modified inputs")
    if opt.verifier:
        line = next(s for s in reversed(run("--list-runtimes").stdout.splitlines())
                    if s.startswith("Microsoft.NETCore.App 11."))
        _, version, location = line.split(" ", 2)
        fx = Path(location.strip("[]")) / version
        subprocess.run([opt.verifier.resolve(), "-s", "System.Private.CoreLib", "-r", fx / "*.dll", "-r", dest / "*.dll",
                        dest / app.name, dest / bonus.name, dest / event.name, "-c", "--statistics"], check=True, timeout=90)
    print("PASS Climb reproducible plan, original offsets, removal review and independent export")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-climb-") as folder:
        check(parser.parse_args(), Path(folder))
