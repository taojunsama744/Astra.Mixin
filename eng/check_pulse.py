"""Verify 16 Pulse configurations, exclusive ownership and pre-publication IL verification."""
import argparse
from hashlib import sha256
from itertools import combinations
import json
from pathlib import Path
import subprocess
import tempfile
from xml.etree import ElementTree

from check_freeze import PLAN

ROOT = Path(__file__).resolve().parents[1]
VERSION = ElementTree.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/Version")
MODS = ("Guard", "Scale", "Tariff", "Stats")


def require(ok, reason):
    if not ok:
        raise RuntimeError(reason)


def expected(selection):
    units = [0, 0]
    quotes = []
    accepted = 0
    for channel, ticks in ((0, 3), (1, 12), (0, -2), (1, 5)):
        if "Guard" in selection:
            if ticks < 0:
                quotes.append(-1)
                continue
            ticks = min(10, ticks)
        units[channel] += ticks * (2 if "Scale" in selection else 1)
        accepted += 1
        price = (2, 3)[channel] if "Tariff" in selection else 1
        quotes.append(units[channel] * price)
    line = f"readings={','.join(map(str, quotes))} units={units[0]},{units[1]} accepted={accepted}"
    if "Stats" in selection:
        line += f" attempts=4 skipped={4 - accepted}"
    return line


def check(opt, work):
    output = Path("bin") / opt.configuration / "net11.0"
    cli = (ROOT / "cli" if opt.bundle else ROOT / "src/Astra.Mixin.Cli" / output) / "Astra.Mixin.Cli.dll"

    def sample(project):
        if opt.bundle:
            part = {"App": "", "Fixed": "conflict"}.get(project, "mods")
            folder = ROOT / "demo/pulse" / part
        else:
            folder = ROOT / "samples/Pulse" / project / output
        return folder / f"Pulse.{project}.dll"

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, encoding="utf-8", timeout=120)
        require(p.returncode == code, f"Expected {code}, got {p.returncode} for {args}\n{p.stdout}\n{p.stderr}")
        return p

    def selection(names):
        return [arg for name in names for arg in ("--mod", sample(name))]

    def unchanged(destination):
        require(not destination.exists() and not list(work.glob(destination.name + ".stage-*")), "partial output")

    def audit(name, plugins, code, *extra):
        report = work / f"Audit-v{VERSION}-{name}.html"
        result = json.loads(run(cli, "audit", app, *plugins, *extra, "--json", "--html", report, code=code).stdout)
        page = report.read_text(encoding="utf-8")
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / report.name).open("xb") as stream:
                stream.write(report.read_bytes())
        return result, page

    app = sample("App")
    originals = {file: sha256(file.read_bytes()).digest() for file in map(sample, ("App", *MODS, "Fixed"))}
    require(run(app).stdout.strip() == expected(()), "unmodified input")
    for count in range(len(MODS) + 1):
        for names in combinations(MODS, count):
            actual = run(cli, "run", app, *selection(names)).stdout.strip()
            require(actual == expected(names), f"Unexpected reading for {names}: {actual}")
    print("PASS Pulse all 16 independent combinations including invalid readings and two channels")

    mods, reverse = selection(MODS), selection(reversed(MODS))
    text = run(cli, "plan", app, *mods, "--json").stdout
    require(text == run(cli, "plan", app, *reverse, "--json").stdout, "input order changed plan")
    plan = json.loads(text)
    require(plan["SchemaVersion"] == PLAN and len(plan["Hooks"]) == 5, "unexpected plan")
    require(sum("Astra.Mixin.CallbackRef" in h["Handler"] for h in plan["Hooks"]) == 2, "callback type erased")
    baseline = work / "pulse.json"
    baseline.write_text(text, encoding="utf-8")
    guard = ("--baseline", baseline)
    ready, page = audit("Pulse", reverse, 0, *guard)
    require(ready["Status"] == "Ready" and ready["ComparedToBaseline"] and not ready["Findings"] and
            all(s in page for s in ("CallbackRef", "CallbackInfo", "WrapMethod", "WrapOperation")), "ready audit")
    blocked = selection((*MODS, "Fixed"))
    conflict, page = audit("PulseConflict", blocked, 2, *guard)
    finding, = conflict["Findings"]
    require(finding["Code"] == "AM184" and "WrapMethod" in finding["Resolution"] and
            {p["Role"] for p in finding["Participants"]} == {"Overwrite", "WrapMethod", "Head", "WrapOperation", "Return"} and
            len(finding["Participants"]) == 5 and "冲突参与方" in page and "处理建议" in page,
            "missing method owners or compatible hooks incorrectly listed")
    again = run(cli, "audit", app, *selection(reversed((*MODS, "Fixed"))), *guard, "--json", code=2)
    require(conflict == json.loads(again.stdout), "input order changed conflict report")
    plain = run(cli, "audit", app, *blocked, code=2)
    require("Fix: " in plain.stdout and "[Overwrite] Pulse.Fixed" in plain.stdout, "repair hint missing")
    require(not run(cli, "run", app, *blocked, code=2).stdout, "host ran despite conflict")
    bad = work / "blocked"
    run(cli, "weave", app, *blocked, "--out", bad, "--verify-il", "missing-tool", code=2)
    unchanged(bad)
    run(cli, "weave", app, *selection(("Guard", "Scale")), *guard, "--out", bad, "--verify-il", "missing-tool", code=3)
    unchanged(bad)
    print("PASS Pulse stable five-party conflict and baseline review before verification or execution")

    require("ILVerify" in run(cli, "weave", app, *mods, "--out", bad,
                              "--verify-il", "missing-tool", code=1).stderr, "missing tool not diagnosed")
    unchanged(bad)
    run(cli, "plan", app, "--verify-il", "missing-tool", code=1)
    verifier = ("--verify-il", opt.verifier.resolve()) if opt.verifier else ()
    export = work / "仪表 独立副本"
    success = run(cli, "weave", app, *reverse, *guard, "--out", export, *verifier)
    if verifier:
        require(all(str(name.name) in success.stdout for name in (app, *map(sample, MODS))) and
                "Astra.Mixin.dll" in success.stdout, "not every staged DLL was verified")
        print("PASS ILVerify checked every staged DLL in the Unicode output directory")
        # A legitimate C# stack allocation uses localloc, rejected by .NET 11 ILVerify.
        # This tests the actual verifier failure path without loading the example assembly.
        fixture = work / "scratch"
        fixture.mkdir()
        project = fixture / "Scratch.csproj"
        project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0'
                           '</TargetFramework></PropertyGroup></Project>', encoding="utf-8")
        (fixture / "Scratch.cs").write_text("""
            public class Scratch {
                public static int Length(int n) {
                    System.Span<int> buffer = stackalloc int[n & 15];
                    return buffer.Length;
                }
            }
        """, encoding="utf-8")
        run("build", project, "-c", "Release", "--source", fixture, "--disable-build-servers", "-m:1")
        scratch = fixture / "bin/Release/net11.0/Scratch.dll"
        rejected = run(cli, "weave", scratch, *verifier, "--out", bad, code=2)
        require("AM230" in rejected.stderr and "Scratch::Length" in rejected.stdout + rejected.stderr,
                "expected a verifier error and a nonzero exit code")
        unchanged(bad)
        print("PASS actual ILVerify rejection reports AM230, retaining no staging or destination folder")

    require(json.loads((export / "astra-plan.json").read_text(encoding="utf-8")) == plan, "unexpected export plan")
    require(run(export / app.name).stdout.strip() == expected(MODS), "standalone behavior")
    saved = {p: sha256(p.read_bytes()).digest() for p in export.iterdir()}
    run(cli, "weave", app, *mods, "--out", export, "--verify-il", "missing-tool", code=1)
    require(all(sha256(p.read_bytes()).digest() == digest for p, digest in (saved | originals).items()),
            "modified published output or original")
    print("PASS missing verifier, independent launch, manifest and no overwrite")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-pulse-") as temp:
        check(parser.parse_args(), Path(temp))
