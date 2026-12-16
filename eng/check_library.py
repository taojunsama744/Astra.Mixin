"""Exercise member aliases, cross-assembly inheritance, Unique ownership and prefixed contracts."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
from xml.sax.saxutils import escape

from check_freeze import PLAN
from check_members import ROOT, PROPS, VERSION, require


def check(opt, work):
    cfg = opt.configuration
    out = Path("bin") / cfg / "net11.0"
    cli = (ROOT / "cli" if opt.bundle else ROOT / "src/Astra.Mixin.Cli" / out) / "Astra.Mixin.Cli.dll"
    project = ROOT / "samples/Library"
    sample = ROOT / "demo/library" if opt.bundle else project / "App" / out
    host = sample / "Library.App.dll"
    base = sample / "Library.Core.dll"
    fees, loans = [(sample / "mods" if opt.bundle else project / name / out) / f"Library.{name}.dll"
                   for name in ("Fees", "Loans")]
    inputs = {p: sha256(p.read_bytes()).digest() for p in (host, base, fees, loans)}
    mods = ("--mod", fees, "--mod", loans)

    def run(*args, code=0):
        result = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, timeout=120, encoding="utf-8")
        require(result.returncode == code, f"{args} returned {result.returncode}\n{result.stdout}\n{result.stderr}")
        return result.stdout.strip()

    def audit(title, app, *args, code=0):
        path = work / f"Audit-v{VERSION}-{title}.html"
        report = json.loads(run(cli, "audit", app, *args, "--json", "--html", path, code=code))
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / path.name).open("xb") as output:
                output.write(path.read_bytes())
        return report, path.read_text(encoding="utf-8")

    def build(name, source, refs=()):
        folder = work / name
        folder.mkdir()
        items = "".join(f'<Reference Include="{p.stem}" HintPath="{escape(str(p))}" Private="false" />' for p in refs)
        csproj = folder / (name + ".csproj")
        csproj.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>
            <AssemblyVersion>{PROPS.findtext("PropertyGroup/AssemblyVersion")}</AssemblyVersion>
          </PropertyGroup>
          <ItemGroup>{items}</ItemGroup>
        </Project>""", encoding="utf-8")
        (folder / "Source.cs").write_text(source, encoding="utf-8")
        run("build", csproj, "-c", cfg, "--source", folder, "--disable-build-servers", "-m:1")
        return folder / out / (name + ".dll")

    require(run(host) == "remaining=1 fees=0 loans=0 doubled=0", "original")
    for path, count, read in [(fees, 6, 0), (loans, 0, 2)]:
        require(run(cli, "run", host, "--mod", path) ==
                f"remaining=1 fees={count} loans={read} doubled={2*read}", "single plugin")
        alone = json.loads(run(cli, "plan", host, "--mod", path, "--json"))
        require({m["Name"] for m in alone["Members"] if m["Unique"]} == {"visits", "Count"}, "unnecessary rename")

    expected = "remaining=1 fees=6 loans=2 doubled=4"
    text = run(cli, "plan", host, *mods, "--json")
    require(text == run(cli, "plan", host, "--mod", loans, "--mod", fees, "--json"), "unstable plan")
    plan = json.loads(text)
    require(plan["SchemaVersion"] == PLAN and len(plan["Hooks"]) == 2, "schema or hook count")
    require({c["Prefix"] for c in plan["Interfaces"]} == {"Fees_", "Loans_"}, "prefix mapping")
    original = [m for m in plan["Members"] if m["Shadow"]]
    require({m["Name"] for m in original} == {"Copies", "Charge"} and
            all(m["Shadow"]["Depth"] == 1 and m["Shadow"]["DeclaringAssembly"] == "Library.Core" and
                m["Shadow"]["Visibility"] == "Protected" for m in original), "inherited aliases")
    added = [m for m in plan["Members"] if m["Unique"]]
    require(len(added) == len({m["Name"] for m in added}) == 4 and
            all(m["Unique"]["MixinConflict"] for m in added), "private collision")
    saved = work / "library.json"
    saved.write_text(text, encoding="utf-8")
    compare = ("--baseline", saved)
    ready, page = audit("Library", host, *mods, *compare)
    require(ready["Status"] == "Ready" and all(label in page for label in (
        "Unique.Rename", "prefix=Loans_", "alias=Charge", "Library.Inventory", "Protected")), "ready audit")
    require(run(cli, "run", host, *mods, *compare) == expected, "runtime result")
    print("PASS Library single and combined plugins, private helper and counter names, inherited aliases and indexer")

    export = work / "standalone"
    verify = ("--verify-il", opt.verifier.resolve()) if opt.verifier else ()
    run(cli, "weave", host, *mods, *compare, "--out", export, *verify)
    require(run(export / host.name) == expected, "standalone")
    require(json.loads((export / "astra-plan.json").read_text(encoding="utf-8")) == plan, "exported plan")
    require((export / base.name).read_bytes() == base.read_bytes(), "base library rewritten")

    # The application calls TryTake, so the base library can rename its protected implementation details.
    code = (project / "Core/Inventory.cs").read_text(encoding="utf-8")
    updated = build("Library.Core", code.replace("Copies", "Available").replace("Charge", "Fee"))
    entry = updated.parent / host.name
    shutil.copy2(host, entry)
    if not opt.bundle and (fees.parent / base.name).exists():
        conflict = json.loads(run(cli, "audit", entry, *mods, "--json", code=2))
        require(any(f["Code"] == "AM152" for f in conflict["Findings"]), "stale dependency must block")
    # Deploy only the two plugin DLLs. The original build directories may also contain an old CopyLocal base.
    clean = work / "plugins"
    clean.mkdir()
    for source in (fees, loans):
        shutil.copy2(source, clean / source.name)
    clean_mods = ("--mod", clean / fees.name, "--mod", clean / loans.name)
    require(run(cli, "run", entry, *clean_mods) == expected, "same plugin binaries after upgrade")
    changed, page = audit("LibraryAlias", entry, *clean_mods, *compare, code=3)
    require(changed["Status"] == "Review" and sum(f["Code"] == "AM176" for f in changed["Findings"]) == 2 and
            "Available" in page and "Charge" in page, "missed binding change")
    require(not run(cli, "run", entry, *clean_mods, *compare, code=3), "executed with stale bindings")
    print("PASS Library guarded IL export, unchanged base assembly and two AM176 findings after alias migration")

    strict = build("Library.Strict", (project / "Loans/LoanTracker.cs").read_text(encoding="utf-8")
                   .replace("UniqueConflict.Rename", "UniqueConflict.Error"),
                   (host, base, cli.parent / "Astra.Mixin.dll"))
    conflicting = ("--mod", fees, "--mod", strict)
    report, page = audit("LibraryConflict", host, *conflicting, code=2)
    blocked = [x for x in report["Findings"] if x["Code"] == "AM273"]
    require(report["Status"] == "Blocked" and len(blocked) == 2 and "AM273" in page and
            all({p["Id"] for p in x["Participants"]} == {"library.loans", "library.fees"} for x in blocked),
            "missing conflict participants")
    dest = work / "blocked"
    run(cli, "weave", host, *conflicting, "--out", dest, code=2)
    require(not dest.exists() and not list(work.glob("*.stage-*")), "partial output")
    require(all(sha256(path.read_bytes()).digest() == digest for path, digest in inputs.items()), "input modified")
    print("PASS Unique.Error rejects both conflicts before writing output, with both participants in the audit")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-library-") as tmp:
        check(parser.parse_args(), Path(tmp))
