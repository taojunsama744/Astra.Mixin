"""Run one Transit.Pass binary against all four Transit.App variants."""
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
            return ROOT / "demo/transit" / ("mods" if name == "Pass" else name.lower())
        return ROOT / "samples/Transit" / name / output

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, encoding="utf-8", timeout=90)
        require(p.returncode == code, f"Expected {code} for {args}, got {p.returncode}\n{p.stdout}\n{p.stderr}")
        return p

    mod = sample("Pass") / "Transit.Pass.dll"
    hosts = {name: sample(name) / "Transit.App.dll" for name in ("App", "Renamed", "Both", "Missing")}
    originals = {f: sha256(f.read_bytes()).hexdigest() for f in (mod, *hosts.values())}
    options = ("--mod", mod)

    def audit(name, label, code=0, baseline=()):
        report = work / f"Audit-v{VERSION}-{label}.html"
        p = run(cli, "audit", hosts[name], *options, *baseline, "--json", "--html", report, code=code)
        data = json.loads(p.stdout)
        require(data["Status"] == {0: "Ready", 2: "Blocked", 3: "Review"}[code], "wrong audit status")
        page = report.read_text(encoding="utf-8")
        require("注入组" in page and "目标选择" in page and "transit.pass" in page, "missing selection HTML")
        require(all(f["Code"] in page for f in data["Findings"]), "lost diagnostic")
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / report.name).open("xb") as dest:
                dest.write(report.read_bytes())
        return data

    for name, active, raw, total, count in (("App", "Quote", 25, 18, 2), ("Renamed", "Fare", 30, 22, 3)):
        host = hosts[name]
        require(run(host).stdout.strip() == f"total={raw}", "unmodified Transit")
        text = run(cli, "plan", host, *options).stdout
        require("[Group]" in text and "[skipped]" in text and "1/2" in text, "plain-text plan")
        source = run(cli, "plan", host, *options, "--json").stdout
        path = work / f"{name}.json"
        path.write_text(source, encoding="utf-8")
        baseline = ("--baseline", path)
        plan = json.loads(source)
        require(plan["SchemaVersion"] == PLAN and len(plan["Hooks"]) == 2 and len(plan["Selections"]) == 3,
                "grouped plan")
        group, = plan["Groups"]
        require(group["Min"] == group["Max"] == group["Matched"] == 1 and group["Total"] == 2, "group bounds")
        rows = [r for r in plan["Selections"] if r["Group"] == "price"]
        require([r["Method"] for r in rows if r["Selected"]] == [active] and
                sum(r["Target"] is None for r in rows) == 1, "overload filters or active target")
        site, = [r for r in plan["Selections"] if r["Method"] == "Batch"]
        require(site["Candidates"] == count and site["Selected"] == 1 and site["Ordinal"] == 1, "count vs ordinal")
        reply = audit(name, "Transit" + name, baseline=baseline)
        require(reply["Selections"] == plan["Selections"] and reply["Groups"] == plan["Groups"], "plan vs audit")
        require([f["Code"] for f in reply["Findings"]] == (["AM197"] if count == 3 else []), "Expect behavior")
        p = run(cli, "run", host, *options, *baseline)
        require(p.stdout.strip() == f"total={total}" and ("AM197" in p.stderr) == (count == 3), "guarded launch")
        dest = work / ("export " + name)
        run(cli, "weave", host, *options, *baseline, "--out", dest)
        require(json.loads((dest / "astra-plan.json").read_text(encoding="utf-8")) == plan, "exported plan")
        require(run(dest / host.name).stdout.strip() == f"total={total}", "standalone result")
        if opt.verifier:
            line = next(s for s in reversed(run("--list-runtimes").stdout.splitlines())
                        if s.startswith("Microsoft.NETCore.App 11."))
            _, version, location = line.split(" ", 2)
            fx = Path(location.strip("[]")) / version
            subprocess.run([opt.verifier.resolve(), "-s", "System.Private.CoreLib", "-r", fx / "*.dll", "-r", dest / "*.dll",
                            dest / host.name, dest / mod.name, "-c", "--statistics"], check=True, timeout=90)
        print(f"PASS {name}: {active}(int), {count} candidates, one selected site, result {total}")

    baseline = ("--baseline", work / "App.json")
    review = audit("Renamed", "TransitChange", 3, baseline)
    require(any(d["Code"] == "AM198" and "Quote" in d["Before"] for d in review["Findings"]), "missed fallback")
    for name, hits in (("Both", 2), ("Missing", 0)):
        report = audit(name, "Transit" + name, 2)
        require(report["Groups"][0]["Matched"] == hits and any(d["Code"] == "AM196" for d in report["Findings"]),
                "invalid group was not blocked")
        run(cli, "plan", hosts[name], *options, code=2)
    for name, code, guard, error in (("Renamed", 3, baseline, "AM198"), ("Both", 2, (), "AM196"),
                                     ("Missing", 2, (), "AM196")):
        stopped = run(cli, "run", hosts[name], *options, *guard, code=code)
        require(not stopped.stdout and error in stopped.stderr, "host executed despite block")
        dest = work / ("blocked " + name)
        run(cli, "weave", hosts[name], *options, *guard, "--out", dest, code=code)
        require(not dest.exists(), "blocked export created output")
    invalid = json.loads((work / "App.json").read_text(encoding="utf-8"))
    invalid["Groups"][0]["Matched"] = 0
    forged = work / "invalid.json"
    forged.write_text(json.dumps(invalid), encoding="utf-8")
    check_plan = run(cli, "audit", hosts["App"], *options, "--baseline", forged, "--json", code=2)
    require(json.loads(check_plan.stdout)["Findings"][0]["Code"] == "AM160", "inconsistent group accepted")
    require(all(sha256(f.read_bytes()).hexdigest() == digest for f, digest in originals.items()), "changed input")
    print("PASS changed candidate review, group underflow and overflow, invalid plan and atomic failure")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-transit-") as folder:
        check(parser.parse_args(), Path(folder))
