"""Validate compile-time refmaps, named profiles, upgrade diagnostics and mapped CLI exports."""
import argparse
import copy
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

from check_freeze import PLAN
from check_pulse import ROOT, VERSION, require


def check(opt, work):
    output = Path("bin") / opt.configuration / "net11.0"
    cli = (ROOT / "cli" if opt.bundle else ROOT / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll"
    sample = ROOT / ("demo/station" if opt.bundle else "samples/Station")
    dev, ship, upgrade = [(sample / name.lower() if opt.bundle else sample / name / output) / "Station.App.dll"
                          for name in ("Dev", "Ship", "Upgrade")]
    mod = (sample / "mods" if opt.bundle else sample / "Promo" / output) / "Station.Promo.dll"
    files = {p: sha256(p.read_bytes()).hexdigest().upper() for p in (mod, dev, ship, upgrade)}
    mods = ("--mod", mod)
    named = (*mods, "--environment", "ship")

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, timeout=120, encoding="utf-8")
        require(p.returncode == code, f"{args} returned {p.returncode}\n{p.stdout}\n{p.stderr}")
        return p.stdout.strip()

    def audit(name, host, *args, code=0):
        page = work / f"Audit-v{VERSION}-Station{name}.html"
        data = json.loads(run(cli, "audit", host, *args, "--html", page, "--json", code=code))
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / page.name).open("xb") as out:
                out.write(page.read_bytes())
        return data, page.read_text(encoding="utf-8")

    expected = "fare=16 code=102"
    require(all(run(host) == "fare=12 code=102" for host in (dev, ship, upgrade)), "clean versions")
    require(run(cli, "run", dev, *mods) == expected, "unmapped development host")
    missing = json.loads(run(cli, "audit", ship, *mods, "--json", code=2))
    require(any(f["Code"] == "AM112" for f in missing["Findings"]), "implicit mapping")
    path = work / "车站 ship.refmap.json"
    run(cli, "refmap", mod, "--out", path)
    refmap = json.loads(path.read_text(encoding="utf-8"))
    require(json.loads(run(cli, "refmap", mod, "--environment", "ship")) == refmap, "refmap export")
    run(cli, "refmap", mod, "--out", path, code=1)
    run(cli, "refmap", mod, "--environment", "missing", code=2)
    method, = [m for m in refmap["types"][0]["methods"] if m["source"] == "Discount"]
    require(method["parameters"] == ["[Station.App]Station.TicketDesk"] and method["static"] and
            method["returns"] == "System.Int32", "inferred CLR shape")
    text = run(cli, "plan", ship, *named, "--json")
    plan = json.loads(text)
    require(plan["SchemaVersion"] == PLAN and len(plan["Hooks"]) == 2 and all(
        "Shipping.K::b(System.Int32)" in h["Target"] for h in plan["Hooks"]), "integer overload")
    report, = plan["Refmaps"]
    require(report["OriginalSha256"] == files[mod] and report["OutputSha256"] != files[mod] and
            report["OutputSha256"] == plan["Mods"][0]["Sha256"] and len(report["Entries"]) == 5, "mod images")
    require(text == run(cli, "plan", ship, *mods, "--refmap", path, "--json"), "external equivalence")
    baseline = work / "plan.json"
    baseline.write_text(text, encoding="utf-8")
    compare = ("--baseline", baseline)
    ready, page = audit("", ship, *named, *compare)
    require(ready["Status"] == "Ready" and all(s in page for s in
            ("Refmap", "Station.TicketDesk", "Shipping.K", report["MappingSha256"])), "audit mapping")
    require(run(cli, "run", ship, *named, *compare) == expected, "named deployment")

    shutil.copy2(mod, work / mod.name)
    (work / "plugin.json").write_text(json.dumps(dict(schema=1, id="station.promo", version="1.0.0",
        assembly=mod.name, mixins=[dict(id="station.promo")])), encoding="utf-8")
    profile = work / "station.json"
    profile.write_text(json.dumps(dict(schema=1, plugins=["plugin.json"])), encoding="utf-8")
    require(run(cli, "run", ship, "--profile", profile, "--environment", "ship") == expected, "profile")
    print("PASS Station dev and ship share one plugin, typed overloads, direct calls and an explicit profile")

    verify = ("--verify-il", opt.verifier.resolve()) if opt.verifier else ()
    dest = work / "export"
    run(cli, "weave", ship, *named, *compare, "--out", dest, *verify)
    require(run(dest / ship.name) == expected and sha256((dest / mod.name).read_bytes()).hexdigest().upper() ==
            report["OutputSha256"] and json.loads((dest / "astra-plan.json").read_text(encoding="utf-8")) == plan,
            "remapped export")
    failed, page = audit("Stale", upgrade, *named, code=2)
    require(failed["Status"] == "Blocked" and "AM293" in page and "Quote" in page, "broken contract")
    run(cli, "weave", upgrade, *named, "--out", work / "blocked", code=2)
    require(not (work / "blocked").exists() and not list(work.glob("*.stage-*")), "partial output")

    modified = copy.deepcopy(refmap)
    modified["environment"] = "staging"
    path.write_text(json.dumps(modified), encoding="utf-8")
    external = (*mods, "--refmap", path)
    change = json.loads(run(cli, "audit", ship, *external, *compare, "--json", code=3))
    require([f["Code"] for f in change["Findings"]] == ["AM296"], "environment-only review")
    require(not run(cli, "run", ship, *external, *compare, code=3), "ran before review")
    replacement, = [m for m in refmap["types"][0]["methods"] if m["target"] == "b"]
    replacement["target"] = "q"
    path.write_text(json.dumps(refmap), encoding="utf-8")
    changed, page = audit("Upgrade", upgrade, *external, *compare, code=3)
    require(changed["Status"] == "Review" and "AM296" in page and "Shipping.K::q" in page, "upgrade review")
    require(not run(cli, "run", upgrade, *external, *compare, code=3), "stale plan ran")
    require(run(cli, "run", upgrade, *external) == expected, "updated map without recompilation")
    run(cli, "weave", upgrade, *external, "--out", work / "migrated", *verify)
    require(run(work / "migrated" / ship.name) == expected, "upgraded standalone export")
    require(all(sha256(p.read_bytes()).hexdigest().upper() == h for p, h in files.items()), "changed original input")
    print("PASS Station AM293 drift, AM296 review and corrected external refmap with unchanged plugin bytes")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-station-") as folder:
        check(parser.parse_args(), Path(folder))
