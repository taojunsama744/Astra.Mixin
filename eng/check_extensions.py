"""End-to-end checks for interface dispatch and exclusive replacements in the current release."""
import argparse
from hashlib import sha256
import itertools
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
from xml.etree import ElementTree
from xml.sax.saxutils import quoteattr

from check_freeze import PLAN

ROOT = Path(__file__).resolve().parents[1]
VERSION = ElementTree.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/Version")


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def check(opt, work):
    output = Path("bin") / opt.configuration / "net11.0"
    cli = (ROOT / "cli" if opt.bundle else ROOT / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll"

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, encoding="utf-8", timeout=100)
        require(p.returncode == code, f"Expected {code} for {args}, got {p.returncode}\n{p.stdout}\n{p.stderr}")
        return p.stdout.strip()

    def sample(name):
        root = ROOT / "samples/Ledger" / name / output
        if opt.bundle:
            root = ROOT / "demo" / {"App": "ledger", "Api": "rewards/lib"}.get(name, "rewards/mods")
        return root / f"Ledger.{name}.dll"

    def report(label, *args, code=0):
        path = work / f"Audit-v{VERSION}-{label}.html"
        data = json.loads(run(cli, "audit", host, *args, "--json", "--html", path, code=code))
        page = path.read_text(encoding="utf-8")
        require("Ledger.Api.IRewards" in page and "&lt;&gt;Astra_" in page and "<script" not in page, "interface HTML")
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / path.name).open("xb") as destination:
                destination.write(path.read_bytes())
        return data, page

    host = sample("App")
    api = sample("Api")
    mods = work / "separate mods"
    mods.mkdir()
    paths = {}
    for name in ("Rewards", "Promo", "Rate"):
        paths[name] = Path(shutil.copy2(sample(name), mods))
    inputs = {f: sha256(f.read_bytes()).digest() for f in (host, api, *paths.values())}
    library = ("--lib", api.parent)
    all_mods = ("--mods", mods, *library)
    normal = "A=10,20 B=10 balances=20,10"
    double = "A=12,26 B=12 balances=26,12"
    triple = "A=13,29 B=13 balances=29,13"
    for count in range(4):
        for combo in itertools.combinations(paths, count):
            options = [arg for name in combo for arg in ("--mod", paths[name])]
            expected = normal
            if "Rewards" in combo and "Promo" in combo:
                expected = triple if "Rate" in combo else double
            require(run(cli, "run", host, *options, *library) == expected, f"bad result for {combo}")
    print("PASS all eight provider, consumer and overwrite combinations with two independent accounts")

    require("AM150" in run(cli, "audit", host, "--mods", mods, "--json", code=2), "missing API accepted")
    plan_text = run(cli, "plan", host, *all_mods, "--json")
    plan = json.loads(plan_text)
    require(plan["SchemaVersion"] == PLAN and len(plan["Interfaces"]) == 1 and len(plan["Hooks"]) == 1, "plan counts")
    contract = plan["Interfaces"][0]
    require(contract["ContractAssembly"] == "Ledger.Api" and len(contract["Slots"]) == 2, "wrong dispatch map")
    require([m["Name"] for m in plan["Members"] if m["Kind"] == "Overwrite"] == ["Bonus"], "wrong overwrite")
    require({d["Name"] for d in plan["Dependencies"]} == {"Ledger.Api"}, "wrong dependency list")
    baseline = work / "plan.json"
    baseline.write_text(plan_text, encoding="utf-8")
    guard = ("--baseline", baseline)
    ready, page = report("Rewards", *all_mods, *guard)
    require(ready["Status"] == "Ready" and ready["ComparedToBaseline"] and ready["Interfaces"] == plan["Interfaces"] and
            "Overwrite" in page and "get_Visits" in page, "saved plan mismatch")
    disabled = ("--mod", paths["Promo"], "--mod", paths["Rate"], *library)
    review = json.loads(run(cli, "audit", host, *disabled, *guard, "--json", code=3))
    require(any(f["Code"] == "AM185" for f in review["Findings"]), "lost interface not reported")
    require(run(cli, "run", host, *disabled, *guard, code=3) == "", "host executed during review")
    stale = work / "stale.json"
    stale.write_text(json.dumps({**plan, "SchemaVersion": 2}), encoding="utf-8")
    require("AM160" in run(cli, "audit", host, *all_mods, "--baseline", stale, "--json", code=2), "invalid schema")
    print("PASS missing contract, current schema, saved plan comparison and guarded interface removal")

    # A second provider and a second replacement should both be visible in a single audit.
    rival = work / "rival"
    rival.mkdir()
    references = "".join(f'<Reference Include="{f.stem}" HintPath={quoteattr(str(f))} Private="false" />'
                         for f in (api, host, cli.with_name("Astra.Mixin.dll")))
    (rival / "Rival.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
        <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
        <ItemGroup>{references}</ItemGroup></Project>""", encoding="utf-8")
    (rival / "Rival.cs").write_text("""using Astra.Mixin;
        using Ledger.Api;
        [Mixin(typeof(Ledger.Account), Id="other<rule>", Priority=999), MixinInterface]
        public sealed class Rival : IRewards
        {
            public int Visits => 0;
            public int Claim() => 7;
            [Overwrite("Bonus")] private int Rate(int visit) => 10;
        }
        """, encoding="utf-8")
    run("build", rival, "-c", opt.configuration, "--disable-build-servers", "-m:1", "--source", work)
    competing = (*all_mods, "--mod", rival / output / "Rival.dll")
    blocked, page = report("Ownership", *competing, code=2)
    require({f["Code"] for f in blocked["Findings"]} == {"AM182", "AM184"} and
            "other&lt;rule&gt;" in page and "other<rule>" not in page, "conflict report or escaping")
    conflicts = {f["Code"]: f for f in blocked["Findings"]}
    for code, role in (("AM182", "MixinInterface"), ("AM184", "Overwrite")):
        claims = conflicts[code]["Participants"]
        require(len(claims) == 2 and all(c["Role"] == role for c in claims)
                and len({c["Assembly"] for c in claims}) == 2 and conflicts[code]["Resolution"], "wrong owners")
    require(page.count("冲突参与方") == 2 and page.count("处理建议") == 2, "missing ownership guidance")
    require(run(cli, "run", host, *competing, code=2) == "", "host executed on conflict")
    run(cli, "weave", host, *competing, "--out", "blocked", code=2)
    require(not (work / "blocked").exists(), "failed export left a directory")
    print("PASS simultaneous interface and overwrite conflicts, escaped HTML, no execution or partial export")

    dest = work / "standalone"
    run(cli, "weave", host, *all_mods, *guard, "--out", dest)
    require(json.loads((dest / "astra-plan.json").read_text(encoding="utf-8")) == plan, "different export plan")
    require(run(dest / host.name) == triple, "exported interface dispatch failed")
    require(all(sha256(f.read_bytes()).digest() == digest for f, digest in inputs.items()), "modified input")
    if opt.verifier:
        line = next(s for s in reversed(run("--list-runtimes").splitlines()) if s.startswith("Microsoft.NETCore.App 11."))
        _, version, location = line.split(" ", 2)
        fx = Path(location.strip("[]")) / version
        subprocess.run([opt.verifier.resolve(), "-s", "System.Private.CoreLib", "-r", fx / "*.dll", "-r", dest / "*.dll",
                        *sorted(dest.glob("Ledger.*.dll")), "-c", "--statistics"], check=True, timeout=100)
    print("PASS guarded export and independent execution of all three mods")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-interfaces-") as folder:
        check(parser.parse_args(), Path(folder))
