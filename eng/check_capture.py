"""Check PrintLab local inspection, batch edits, control flow and upgrade guards."""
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
            return ROOT / "demo/printlab" / ("mods" if name == "Offer" else name.lower())
        return ROOT / "samples/PrintLab" / name / output

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, encoding="utf-8", timeout=90)
        require(p.returncode == code, f"Expected {code} for {args}, got {p.returncode}\n{p.stdout}\n{p.stderr}")
        return p

    mod = sample("Offer") / "PrintLab.Offer.dll"
    hosts = {name: sample(name) / "PrintLab.App.dll" for name in ("App", "Changed", "Partial")}
    originals = {f: sha256(f.read_bytes()).hexdigest() for f in (mod, *hosts.values())}
    options = ("--mod", mod)
    selector = "PrintLab.PrintDesk::Quote"

    def audit(name, code=0, guard=()):
        page = work / f"Audit-v{VERSION}-PrintLab{name}.html"
        p = run(cli, "audit", hosts[name], *options, *guard, "--json", "--html", page, code=code)
        data = json.loads(p.stdout)
        require(data["Status"] == {0: "Ready", 2: "Blocked", 3: "Review"}[code], "wrong audit status")
        html = page.read_text(encoding="utf-8")
        require(all(f["Code"] in html for f in data["Findings"]), "missing diagnostic")
        if code != 2:
            require(all(key in html for key in ("LocalCapture V_0", "ref arg 1", "ModifyArgs")), "missing bindings")
            require("System.Int32&amp;" in html and "System.Int32&," not in html, "unescaped ref signature")
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / page.name).open("xb") as dest:
                dest.write(page.read_bytes())
        return data

    for name, host in hosts.items():
        require(run(host).stdout.strip() == "copies=8 rate=6 total=48 calls=1", "clean price")
        view, = json.loads(run(cli, "locals", host, selector, "--json").stdout)
        credit = view["Locals"][0]
        require(credit["Index"] == 0 and credit["Type"].endswith("System.Int32") and
                credit["Stores"] and credit["Supported"], "credit slot")
        call, = [s for s in view["Sites"] if "::Charge(" in s["Instruction"]]
        require((0 in call["Assigned"]) == (name != "Partial"), "definite assignment at Charge")
        require(f"IL_{call['Offset']:04X}" in run(cli, "locals", host, selector).stdout, "text slot view")
        if name == "Partial":
            continue
        text = run(cli, "plan", host, *options).stdout
        require("LocalCapture V_0" in text and "ref arg 1" in text, "text bindings")
        plan = json.loads(run(cli, "plan", host, *options, "--json").stdout)
        require(plan["SchemaVersion"] == PLAN, "wrong schema")
        batch, end = plan["Hooks"]
        require(batch["Point"] == "ModifyArgs" and batch["Offsets"] == [call["Offset"]] and
                batch["ModifiedArguments"] == [credit["Type"]] * 2, "batch signature")
        require(end["Point"] == "Return" and batch["CapturedLocals"] == end["CapturedLocals"] ==
                [{"Index": 0, "Type": credit["Type"]}], "captures")
        path = work / f"{name}.json"
        path.write_text(json.dumps(plan), encoding="utf-8")
        guard = ("--baseline", path)
        if name == "App":
            ready = audit(name, guard=guard)
            require(ready["Sites"][0]["Chain"][0]["ModifiedArguments"] == batch["ModifiedArguments"], "audit vs plan")
        credits = 2 if name == "App" else 4
        total = (8 - credits) * 5
        expected = [f"requested=8 credits={credits} due={total}", f"copies={8-credits} rate=5 total={total} calls=1"]
        require(run(cli, "run", host, *options, *guard).stdout.splitlines() == expected, "guarded result")
        dest = work / ("export " + name)
        run(cli, "weave", host, *options, *guard, "--out", dest)
        require(json.loads((dest / "astra-plan.json").read_text(encoding="utf-8")) == plan, "exported plan")
        require(run(dest / host.name).stdout.splitlines() == expected, "standalone result")
        require("AM105" in run(cli, "locals", dest / host.name, selector, code=2).stderr, "woven input")
        if opt.verifier:
            line = next(s for s in reversed(run("--list-runtimes").stdout.splitlines())
                        if s.startswith("Microsoft.NETCore.App 11."))
            _, version, location = line.split(" ", 2)
            fx = Path(location.strip("[]")) / version
            subprocess.run([opt.verifier.resolve(), "-s", "System.Private.CoreLib", "-r", fx / "*.dll", "-r", dest / "*.dll",
                            dest / host.name, dest / mod.name, "-c", "--statistics"], check=True, timeout=90)
        print(f"PASS {name} captured V_0={credits}, batch edited both inputs, charged once for {total}")

    baseline = ("--baseline", work / "App.json")
    for name, code, guard, error in (("Changed", 3, baseline, "AM165"), ("Partial", 2, (), "AM213")):
        report = audit(name, code, guard)
        require(any(f["Code"] == error for f in report["Findings"]), "missing " + error)
        if name == "Changed":
            require(any(f["Code"] == "AM165" and "ldc.i4.4" in f["Before"] and "ldc.i4.2" in f["After"]
                        for f in report["Findings"]), "missing actual credit expressions")
        stopped = run(cli, "run", hosts[name], *options, *guard, code=code)
        require(not stopped.stdout and error in stopped.stderr, "host executed despite block")
        dest = work / ("blocked " + name)
        run(cli, "weave", hosts[name], *options, *guard, "--out", dest, code=code)
        require(not dest.exists(), "blocked export created output")
    invalid = json.loads((work / "App.json").read_text(encoding="utf-8"))
    invalid["Hooks"][0]["CapturedLocals"][0]["Index"] = 999
    forged = work / "invalid.json"
    forged.write_text(json.dumps(invalid), encoding="utf-8")
    check_plan = run(cli, "audit", hosts["App"], *options, "--baseline", forged, "--json", code=2)
    require(json.loads(check_plan.stdout)["Findings"][0]["Code"] == "AM160", "invalid capture was accepted")
    require(all(sha256(f.read_bytes()).hexdigest() == h for f, h in originals.items()), "changed input")
    print("PASS producer review, unassigned path, invalid capture plan, original inputs and atomic failure")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-printlab-") as folder:
        check(parser.parse_args(), Path(folder))
