"""Verify independent member mixins, upgrade guards and the standalone Ledger export."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
from xml.etree import ElementTree

from check_freeze import PLAN

ROOT = Path(__file__).resolve().parents[1]
PROPS = ElementTree.parse(ROOT / "Directory.Build.props")
VERSION = PROPS.findtext("PropertyGroup/Version")


def require(ok, reason):
    if not ok:
        raise RuntimeError(reason)


def check(opt, work):
    output = Path("bin") / opt.configuration / "net11.0"
    cli = (ROOT / "cli" if opt.bundle else ROOT / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll"

    def sample(name):
        path = ROOT / "samples/Ledger" / name / output
        if opt.bundle:
            path = ROOT / "demo/ledger" / ("" if name == "App" else "mods")
        return path / f"Ledger.{name}.dll"

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, encoding="utf-8", timeout=90)
        require(p.returncode == code, f"Expected {code} for {args}, got {p.returncode}\n{p.stdout}\n{p.stderr}")
        return p.stdout.strip()

    host, bonus, pair = map(sample, ("App", "Bonus", "Pair"))
    original = {f: sha256(f.read_bytes()).hexdigest() for f in (host, bonus, pair)}
    mods = ("--mod", bonus, "--mod", pair)
    expected = "A=12,31 B=12 balances=31,12"
    require(run(host) == "A=10,20 B=10 balances=20,10", "clean host")
    require(run(cli, "run", host, *mods[:2]) == "A=12,26 B=12 balances=26,12", "bonus in isolation")
    require(run(cli, "run", host, *mods[2:]) == "A=10,25 B=10 balances=25,10", "pair in isolation")
    initial = run(cli, "plan", host, *mods, "--json")
    require(initial == run(cli, "plan", host, "--mod", pair, "--mod", bonus, "--json"), "different input order")
    saved = work / "saved.json"
    saved.write_text(initial, encoding="utf-8")
    baseline = ("--baseline", saved)
    plan = json.loads(initial)
    members = plan["Members"]
    require(plan["SchemaVersion"] == PLAN and len(plan["Hooks"]) == 2 and len(members) == 8, "member plan")
    for kind in ("UniqueField", "UniqueMethod"):
        names = [m["Name"] for m in members if m["Kind"] == kind]
        require(len(names) == len(set(names)) == 2, f"{kind} collision")
    require(run(cli, "run", host, *mods, *baseline) == expected, "guarded launch")
    report = work / f"Audit-v{VERSION}-Members.html"
    reply = json.loads(run(cli, "audit", host, *mods, *baseline, "--json", "--html", report))
    page = report.read_text(encoding="utf-8")
    require(reply["Status"] == "Ready" and reply["Members"] == members and "ShadowMethod" in page and
            "&lt;&gt;Astra_" in page and "<>Astra_" not in page, "audit lost bindings or escaped them incorrectly")
    if opt.reports:
        opt.reports.mkdir(parents=True, exist_ok=True)
        with (opt.reports / report.name).open("xb") as dest:
            dest.write(report.read_bytes())
    print("PASS two isolated plugins, two accounts, reversed plan order, guarded launch and member reports")

    # Change only the private calculation used through Shadow. Earn itself is unchanged.
    revised = work / "revised"
    revised.mkdir()
    cs = (ROOT / "samples/Ledger/App/Program.cs").read_text(encoding="utf-8")
    (revised / "Program.cs").write_text(cs.replace("2 * visit", "3 * visit"), encoding="utf-8")
    (revised / "Ledger.App.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
      <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework>
        <ImplicitUsings>enable</ImplicitUsings>
        <AssemblyVersion>{PROPS.findtext("PropertyGroup/AssemblyVersion")}</AssemblyVersion>
      </PropertyGroup></Project>""", encoding="utf-8")
    run("build", revised, "--disable-build-servers", "-m:1", "--source", work, "-c", opt.configuration)
    changed = revised / output / host.name
    drift = json.loads(run(cli, "audit", changed, *mods, *baseline, "--json", code=3))
    require(drift["Status"] == "Review" and any(d["Code"] == "AM176" and d["Id"] == "ledger.bonus"
            for d in drift["Findings"]), "missed private calculation change")
    require(run(cli, "run", changed, *mods, *baseline, code=3) == "", "host ran despite review")
    run(cli, "weave", changed, *mods, *baseline, "--out", "blocked", code=3)
    require(not (work / "blocked").exists(), "failed export left a directory")
    print("PASS private implementation drift stops run and weave with AM176")

    dest = work / "export"
    run(cli, "weave", host, *mods, *baseline, "--out", dest)
    require(json.loads((dest / "astra-plan.json").read_text(encoding="utf-8")) == plan, "different export plan")
    if opt.verifier:
        line = next(s for s in reversed(run("--list-runtimes").splitlines()) if s.startswith("Microsoft.NETCore.App 11."))
        _, version, location = line.split(" ", 2)
        fx = Path(location.strip("[]")) / version
        subprocess.run([opt.verifier.resolve(), "-s", "System.Private.CoreLib", "-r", fx / "*.dll", "-r", dest / "*.dll",
                        dest / host.name, dest / bonus.name, dest / pair.name, "-c", "--statistics"], check=True, timeout=90)
    standalone = work / "without templates"
    standalone.mkdir()
    for name in (host.name, host.stem + ".runtimeconfig.json", "Astra.Mixin.dll"):
        shutil.copyfile(dest / name, standalone / name)
    require(run(dest / host.name) == expected and run(standalone / host.name) == expected, "template DLL still required")
    require(all(sha256(f.read_bytes()).hexdigest() == digest for f, digest in original.items()), "input modified")
    print("PASS Ledger export works with just the woven host, runtimeconfig and contract")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-members-") as folder:
        check(parser.parse_args(), Path(folder))
