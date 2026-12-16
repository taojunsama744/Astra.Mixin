"""Run the Notebook constructor demo and check upgrades, exports and the saved plan."""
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
    sample = ROOT / "samples/Notebook"
    demo = ROOT / "demo/notebook"
    cli = (ROOT / "cli" if opt.bundle else ROOT / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll"
    host = (demo if opt.bundle else sample / "App" / output) / "Notebook.App.dll"
    journal = (demo / "mods" if opt.bundle else sample / "Journal" / output) / "Notebook.Journal.dll"
    originals = {path: sha256(path.read_bytes()).hexdigest() for path in (host, journal)}

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, encoding="utf-8", timeout=90)
        require(p.returncode == code, f"Expected {code} for {args}, got {p.returncode}\n{p.stdout}\n{p.stderr}")
        return p.stdout.strip()

    mod = ("--mod", journal)
    expected = "Journal ready at 100\nA=draft(moon)#101[draft>auto>sky>moon] B=travel(river)#102[travel>river]"
    require(run(host) == "A=draft(moon) B=travel(river)", "clean notebook")
    text = run(cli, "plan", host, *mod)
    require("[Delegating]" in text and "clears BeforeFieldInit" in text and text.count("[Initializer]") == 3,
            "incomplete text plan")
    source = run(cli, "plan", host, *mod, "--json")
    plan = json.loads(source)
    require(plan["SchemaVersion"] == PLAN and len(plan["Hooks"]) == 5, "schema or hooks")
    ctors = {c["Kind"]: c for c in plan["Constructors"]}
    require(len(plan["Constructors"]) == 3 and ctors["Static"]["Synthesized"] and ctors["Static"]["BeforeFieldInit"],
            "missing static constructor")
    require(ctors["Delegating"]["Calls"] == ctors["Root"]["Method"] and not ctors["Delegating"]["Initializers"],
            "wrong chain")
    require([item["Field"].split("::")[-1] for item in ctors["Root"]["Initializers"]] == ["number", "history"],
            "instance field order")
    require(sum(m["IsReadOnly"] and m["HasInitializer"] for m in plan["Members"]) == 2, "readonly field flags")
    saved = work / "saved.json"
    saved.write_text(source, encoding="utf-8")
    baseline = ("--baseline", saved)
    require(run(cli, "run", host, *mod, *baseline) == expected, "constructor execution")
    print("PASS Notebook type initialization, delegated and direct creation, isolated history and sequential IDs")

    def audit(target, suffix, code):
        report = work / f"Audit-v{VERSION}-{suffix}.html"
        reply = json.loads(run(cli, "audit", target, *mod, *baseline, "--json", "--html", report, code=code))
        page = report.read_text(encoding="utf-8")
        require("构造链与字段初始化" in page and "新建静态构造器" in page and "BeforeFieldInit" in page and
                "List&lt;System.String&gt;" in page.replace(chr(96) + "1", ""), "HTML constructor plan")
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / report.name).open("xb") as dest:
                dest.write(report.read_bytes())
        return reply

    clean = audit(host, "Notebook", 0)
    require(clean["Status"] == "Ready" and clean["Constructors"] == plan["Constructors"], "plan vs audit")
    stale = work / "stale.json"
    stale.write_text(json.dumps({**plan, "SchemaVersion": 3}), encoding="utf-8")
    blocked = json.loads(run(cli, "audit", host, *mod, "--baseline", stale, "--json", code=2))
    require(blocked["Findings"][0]["Code"] == "AM160", "stale schema accepted")

    # Keep the same public constructors. Remove only the delegation to Note(string).
    revised = work / "changed"
    revised.mkdir()
    original = (sample / "App/Program.cs").read_text(encoding="utf-8")
    (revised / "Program.cs").write_text(original.replace('Note() : this("draft") { }',
                                                         'Note() => Title = "draft";'), encoding="utf-8")
    (revised / "Notebook.App.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
      <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework>
        <Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings>
        <AssemblyVersion>{PROPS.findtext("PropertyGroup/AssemblyVersion")}</AssemblyVersion>
      </PropertyGroup></Project>""", encoding="utf-8")
    run("build", revised, "--disable-build-servers", "-m:1", "--source", work, "-c", opt.configuration)
    changed = revised / output / host.name
    review = audit(changed, "ConstructorChange", 3)
    require(review["Status"] == "Review" and any(f["Code"] == "AM193" and "Delegating" in f["Before"] and
            "Root" in f["After"] for f in review["Findings"]), "missing chain drift")
    require(run(cli, "run", changed, *mod, *baseline, code=3) == "", "executed despite review")
    run(cli, "weave", changed, *mod, *baseline, "--out", "blocked", code=3)
    require(not (work / "blocked").exists(), "export despite review")
    require(run(cli, "run", changed, *mod) == expected.replace("[draft>auto", "[auto"), "updated chain semantics")
    print("PASS schema guard, HTML report and AM193 review when Note() stops delegating to Note(string)")

    dest = work / "woven"
    run(cli, "weave", host, *mod, *baseline, "--out", dest)
    require(json.loads((dest / "astra-plan.json").read_text(encoding="utf-8")) == plan, "export vs plan")
    require(run(dest / host.name) == expected, "exported application")
    if opt.verifier:
        line = next(s for s in reversed(run("--list-runtimes").splitlines()) if s.startswith("Microsoft.NETCore.App 11."))
        _, version, location = line.split(" ", 2)
        fx = Path(location.strip("[]")) / version
        subprocess.run([opt.verifier.resolve(), "-s", "System.Private.CoreLib", "-r", fx / "*.dll", "-r", dest / "*.dll",
                        dest / host.name, dest / journal.name, "-c", "--statistics"], check=True, timeout=90)
    standalone = work / "no journal dll"
    standalone.mkdir()
    for name in (host.name, host.stem + ".runtimeconfig.json", "Astra.Mixin.dll"):
        shutil.copyfile(dest / name, standalone / name)
    require(run(standalone / host.name) == expected, "retained reference to the template")
    require(all(sha256(f.read_bytes()).hexdigest() == digest for f, digest in originals.items()), "changed input")
    print("PASS standalone Notebook runs without template DLL, original inputs unchanged")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-notebook-") as folder:
        check(parser.parse_args(), Path(folder))
