"""Run two profiles against real plugin DLLs, including drift, conflicts and standalone export."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

from check_freeze import PLAN
from check_pulse import ROOT, VERSION, MODS, expected, require


def check(opt, work):
    output = Path("bin") / opt.configuration / "net11.0"
    cli = (ROOT / "cli" if opt.bundle else ROOT / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll"
    pulse = ROOT / ("demo/pulse" if opt.bundle else "samples/Pulse")
    app = (pulse if opt.bundle else pulse / "App" / output) / "Pulse.App.dll"
    source = pulse / ("profile" if opt.bundle else "Profiles")
    folder = work / "带空格 profiles"
    shutil.copytree(source, folder)
    if not opt.bundle:
        for name in (*MODS, "Fixed"):
            shutil.copy2(pulse / name / output / f"Pulse.{name}.dll", folder)
    standard, lite = folder / "standard.json", folder / "lite.json"
    inputs = {p: sha256(p.read_bytes()).digest() for p in [app, *folder.glob("*.dll")]}

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, encoding="utf-8", timeout=120)
        require(p.returncode == code, f"Expected {code}, got {p.returncode} for {args}\n{p.stdout}\n{p.stderr}")
        return p

    def audit(name, path, code, *extra):
        report = work / f"Audit-v{VERSION}-{name}.html"
        result = json.loads(run(cli, "audit", app, "--profile", path, *extra, "--json", "--html", report, code=code).stdout)
        page = report.read_text(encoding="utf-8")
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / report.name).open("xb") as stream:
                stream.write(report.read_bytes())
        return result, page

    def read(path):
        return json.loads(path.read_text(encoding="utf-8"))

    def save(path, data):
        path.write_text(json.dumps(data), encoding="utf-8")

    resolved = json.loads(run(cli, "resolve", standard, "--json").stdout)
    order = ["pulse.guard", "pulse.scale", "pulse.stats", "pulse.tariff"]
    require(resolved["LoadOrder"] == order, "unexpected order")
    args = ("--profile", standard)
    require("Disabled" in run(cli, "resolve", standard).stdout, "disabled plugin absent")
    require("FeatureOff" in run(cli, "plan", app, "--profile", lite).stdout, "feature absent")
    require(run(cli, "run", app, *args).stdout.strip() == expected(MODS), "standard")
    require(run(cli, "run", app, "--profile", lite).stdout.strip() == expected(("Guard", "Scale")), "lite")
    baseline = work / "baseline.json"
    original = run(cli, "plan", app, *args, "--json").stdout
    baseline.write_text(original, encoding="utf-8")
    plan = read(baseline)
    require(plan["SchemaVersion"] == PLAN and plan["Profile"] == resolved and len(plan["Hooks"]) == 5, "plan")
    require(str(work) not in original, "plan includes path")
    report, page = audit("Profile", standard, 0, "--baseline", baseline)
    require(report["Profile"] == resolved and report["Status"] == "Ready" and "插件已禁用" in page, "report")
    copy = work / "relocated"
    shutil.copytree(folder, copy)
    config = read(standard)
    config["plugins"].reverse()
    save(copy / standard.name, config)
    require(run(cli, "plan", app, "--profile", copy / standard.name, "--json").stdout == original, "path/order drift")
    print("PASS profile order, full and lite execution, CLI reports, path-independent plan")

    report, page = audit("ProfileChange", lite, 3, "--baseline", baseline)
    require(report["Status"] == "Review" and "AM248" in page and "功能未开启" in page, "drift")
    blocked = work / "blocked"
    require(not run(cli, "run", app, "--profile", lite, "--baseline", baseline, code=3).stdout, "ran host")
    run(cli, "weave", app, "--profile", lite, "--baseline", baseline, "--out", blocked, code=3)
    empty = work / "empty"
    empty.mkdir()
    for extra in (("--mod", folder / "Pulse.Guard.dll"), ("--mods", empty), args):
        run(cli, "plan", app, *args, *extra, code=1)
    require(not blocked.exists(), "drift published a directory")
    print("PASS AM248 review gate, no host execution or partial output, no mixed modes")

    export = work / "standalone"
    verifier = ["--verify-il", opt.verifier.resolve()] if opt.verifier else []
    run(cli, "weave", app, *args, "--baseline", baseline, *verifier, "--out", export)
    require(read(export / "astra-plan.json") == plan and not (export / "Pulse.Fixed.dll").exists(), "export")
    require(run(export / app.name).stdout.strip() == expected(MODS), "standalone")
    require(all(sha256(p.read_bytes()).digest() == h for p, h in inputs.items()), "input mutation")

    config["disabled"] = ["pulse.guard", "pulse.fixed"]
    custom = folder / "custom.json"
    save(custom, config)
    require("PluginAbsent" in run(cli, "resolve", custom).stdout, "inactive optional")
    require(run(cli, "run", app, "--profile", custom).stdout.strip() == expected(("Scale", "Tariff")), "disabled guard")
    config["disabled"] = ["pulse.scale", "pulse.fixed"]
    save(custom, config)
    require("AM242" in run(cli, "resolve", custom, code=2).stderr, "required dependency")
    config["disabled"] = []
    save(custom, config)
    require("AM184" in run(cli, "audit", app, "--profile", custom, code=2).stdout, "exclusive ownership")
    scale = folder / "scale.json"
    data = read(scale)
    data["version"] = "2.0.0"
    save(scale, data)
    require("AM243" in run(cli, "resolve", standard, code=2).stderr, "exclusive upper bound")
    data["version"] = "1.2.0"
    data["before"] = ["pulse.guard"]
    save(scale, data)
    report, page = audit("ProfileCycle", standard, 2)
    require(report["Status"] == "Blocked" and "AM244" in page and
            "pulse.guard -> pulse.scale -> pulse.guard" in report["Findings"][0]["Message"], "cycle path")
    run(cli, "weave", app, *args, "--out", blocked, code=2)
    require(not blocked.exists() and not list(work.glob("*.stage-*")), "partial output")
    data.pop("before")
    data["name"] = "<script>alert(0)</script>"
    save(scale, data)
    escaped = work / "escaped.html"
    run(cli, "audit", app, *args, "--html", escaped)
    html = escaped.read_text(encoding="utf-8")
    require("&lt;script&gt;" in html and "<script>" not in html, "unescaped metadata")
    print("PASS export, disabled dependency, optional integration, conflict, versions, cycle and HTML escaping")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-profile-") as tmp:
        check(parser.parse_args(), Path(tmp))
