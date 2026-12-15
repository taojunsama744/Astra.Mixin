"""Rehearse a Market upgrade, from two blocked redirects to a verified, standalone checkout."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

from check_market import BIN, digest
from check_pulse import ROOT, VERSION, require


def read(path):
    return json.loads(path.read_text(encoding="utf-8"))


def save(path, data):
    path.write_text(json.dumps(data), encoding="utf-8")


def run(*args, code=0):
    proc = subprocess.run(["dotnet", *args], capture_output=True, encoding="utf-8", timeout=120)
    require(proc.returncode == code, f"expected {code} for {args}, got {proc.returncode}\n{proc.stdout}\n{proc.stderr}")
    return proc.stdout.strip()


def rehearsal(cli, work, options):
    source = ROOT / ("demo/market" if options.bundle else "samples/Market")
    folder = work / "商店 checkout"
    profiles = folder / "profiles"
    libs = folder / "lib"
    libs.mkdir(parents=True)
    app = source if options.bundle else source / "App" / BIN
    for name in ("App.dll", "App.runtimeconfig.json", "App.deps.json", "Pricing.dll", "Catalog.dll"):
        shutil.copy2(app / ("Market." + name), folder)
    shutil.copy2((source / "lib" if options.bundle else source / "Rules" / BIN) / "Market.Rules.dll", libs)
    shutil.copytree(source / ("profiles" if options.bundle else "Profiles"), profiles)
    if not options.bundle:
        for plugin in ("Standard", "Fee", "Promo", "Flash"):
            shutil.copy2(source / plugin / BIN / f"Market.{plugin}.dll", profiles)

    host = folder / "Market.App.dll"
    ready, conflict = profiles / "ready.json", profiles / "conflict.json"
    baseline = work / "baseline.json"
    args = (host, "--lib", libs, "--profile")
    expected = ["store.rates", "sale.weekend", "store.fees", "store.promo"]
    require(run(host) == "units=4 total=20", "clean checkout changed")
    run(cli, "plan", *args, ready, "--out", baseline)
    plan = read(baseline)
    require(plan["Profile"]["LoadOrder"] == expected and len(plan["Hooks"]) == 6, "unexpected baseline")
    originals = {p: digest(p) for p in [baseline, *folder.rglob("*")] if p.is_file()}
    guard = ("--baseline", baseline)

    def audit(name, config, code):
        page = work / f"Audit-v{VERSION}-{name}.html"
        result = json.loads(run(cli, "audit", *args, config, *guard, "--json", "--html", page, code=code))
        html = page.read_text(encoding="utf-8")
        require(str(work) not in html and str(work) not in json.dumps(result, ensure_ascii=False), "temporary path")
        if options.reports:
            options.reports.mkdir(parents=True, exist_ok=True)
            with (options.reports / page.name).open("xb") as stream:
                stream.write(page.read_bytes())
        return result, html

    graph, page = audit("MarketGraph", profiles / "graph.json", 2)
    require(graph["Status"] == "Blocked" and graph.get("Profile") is None and not graph["Sites"] and
            not graph["ComparedToBaseline"] and not graph["HookCount"] and
            [f["Code"] for f in graph["Findings"]] == ["AM243", "AM242", "AM244"], "wrong graph failures")
    require(all(label in page for label in ("fee-broken.json", "standard.json", "store.vat", "before", "optional")),
            "missing manifest location")
    print("PASS three independent configuration errors, no partial profile or baseline comparison")

    bad, html = audit("MarketConflict", conflict, 2)
    require(bad["Status"] == "Blocked" and not bad["ComparedToBaseline"] and
            bad["Profile"]["LoadOrder"] == expected and bad["HookCount"] == 8, "wrong conflict state")
    def claims(report):
        return [(f["Severity"], f["Code"], f["Assembly"], [c["Id"] for c in f["Participants"]])
                for f in report["Findings"]]
    # The shared price chain survives the repair. It is advisory and must never
    # be counted as an exclusive owner or a reason to block the baseline.
    price_chain = ("Info", "AM187", "Market.App", ["flash.bulk", "market.shipping"])
    require(claims(bad) == [("Error", "AM134", "Market.App", ["standard.checkout", "flash.checkout"]),
                            ("Error", "AM134", "Market.Pricing", ["standard.unit", "flash.unit"]),
                            price_chain], claims(bad))
    shared = [link["Id"] for site in bad["Sites"] if site["Conflict"] for link in site["Chain"]]
    require("fee.service" in shared, "compatible wrapper missing from the execution chain")
    section = html.split("冲突涉及的插件")[-1].split("<h2>规划环境")[0]
    require(section.count("<article>") == 2 and section.count("依赖此插件的启用项") == 1 and
            "store.fees, store.promo" in section and "fee.service" not in section and "flash.bulk" not in section and
            "feature=flash" in section and "whenPlugin=store.rates" in section, "incorrect dependency impact")
    text = run(cli, "audit", *args, conflict, code=2)
    require(text.count("[Conflict owner]") == 2 and "sale.weekend 2.1.0 / Market.Flash" in text and
            text.count("Required by (direct or transitive): store.fees, store.promo") == 1, "incorrect owner summary")
    print("PASS two independent AM134s, compatible wrapper, active required consumers and feature conditions")

    rejected = work / "rejected"
    require(not run(cli, "run", *args, conflict, *guard, code=2), "blocked checkout ran")
    run(cli, "weave", *args, conflict, *guard, "--out", rejected, code=2)
    run(cli, "plan", *args, conflict, "--out", rejected, code=2)
    require(not rejected.exists() and not list(work.glob("*.stage-*")), "partial output for blocked profile")

    # Change exactly one feature in a copy. Preserve the third rule of the same plugin.
    fixed = profiles / "fixed.json"
    config = read(conflict)
    config["features"].remove("flash")
    require(config == read(ready), "repair requires more than a feature change")
    save(fixed, config)
    good, page = audit("MarketReady", fixed, 0)
    require(good["Status"] == "Ready" and good["ComparedToBaseline"] and claims(good) == [price_chain] and
            good["Profile"] == plan["Profile"] and "冲突涉及的插件" not in page, "recovery changed the baseline")
    for n, total in ((4, 25), (10, 53)):
        require(run(cli, "run", *args, fixed, *guard, "--", str(n)) == f"units={n} total={total}", "wrong rebate")

    output = work / "export"
    verify = ("--verify-il", options.verifier.resolve()) if options.verifier else ()
    log = run(cli, "weave", *args, fixed, *guard, "--out", output, *verify)
    if verify:
        dlls = sorted(output.glob("*.dll"))
        require(len(dlls) == 9 and all(dll.name in log for dll in dlls), "missing IL verification")
        print("PASS ILVerify on all 9 exported assemblies")
    require(read(output / "astra-plan.json") == plan and all(digest(p) == h for p, h in originals.items()),
            "changed baseline or input files")
    folder.rename(work / "offline")
    require(run(output / host.name, "10") == "units=10 total=53", "standalone checkout lost bulk rebate")
    print("PASS blocked run, plan and export, feature-only recovery, original hashes, saved plan and standalone result")


def large_graph(cli, work):
    # Two tiny cycles leave thousands of downstream vertices in Kahn's residue.
    # No DLL is present. Selecting every residual vertex as "cyclic" fails here.
    size = 4096
    names = [f"p{i:04}" for i in range(size)]
    files = [name + ".json" for name in names]
    mid = size // 2
    for i, name in enumerate(names):
        entry = dict(schema=1, id=name, version="1.0.0", assembly=f"P{i:04}.dll", mixins=[dict(id=name)],
                     before=names[i + 1:i + 2])
        if i in (1, mid + 1):
            entry["before"].append(names[i - 1])
            entry["optional"] = {names[i - 1]: {}}
        if i == size - 1:
            entry["requires"] = {"missing": {}, names[0]: {"min": "2.0.0"}}
        save(work / files[i], entry)
    profile = work / "chain.json"
    problems = []
    for order in (files, files[::-1]):
        save(profile, dict(schema=1, plugins=order))
        problems.append(run(cli, "audit", work / "missing.dll", "--profile", profile, "--json", code=2))
    result = json.loads(problems[0])
    findings = result["Findings"]
    require(problems[0] == problems[1] and result["Status"] == "Blocked" and result.get("Profile") is None and
            not result["Sites"] and not result["ComparedToBaseline"], "non-deterministic or partial graph")
    require([f["Code"] for f in findings] == ["AM242", "AM243", "AM244", "AM244"], "lost independent errors")
    for idx, finding in zip((0, mid), findings[2:]):
        a, b = names[idx:idx + 2]
        require(f"{a} -> {b} -> {a}." in finding["Message"] and
                f"{b}.json optional '{a}'" in finding["Message"], "wrong cycle or missing edge source")

    for i in (1, mid + 1):
        path = work / files[i]
        entry = read(path)
        entry["before"].remove(names[i - 1])
        save(path, entry)
    last = work / files[-1]
    data = read(last)
    data["requires"] = {names[0]: {"min": "1.0.0"}}
    save(last, data)
    require(json.loads(run(cli, "resolve", profile, "--json"))["LoadOrder"] == names, "chain recovery failed")
    print(f"PASS {size} manifests, reversed inputs, two independent cycles, missing dependency, version and recovery")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    parser.add_argument("--scale", action="store_true", help="also test a synthetic 4096-manifest graph without DLLs")
    args = parser.parse_args()
    cli = (ROOT / "cli" if args.bundle else ROOT / "src/Astra.Mixin.Cli" / BIN) / "Astra.Mixin.Cli.dll"
    with tempfile.TemporaryDirectory(prefix="astra-market-conflict-") as tmp:
        rehearsal(cli, Path(tmp), args)
        if args.scale:
            large_graph(cli, Path(tmp))
