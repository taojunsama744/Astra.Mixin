"""Exercise per-selector ranges, overlap, scope-only review and atomic export in Studio."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import tempfile

from check_freeze import PLAN
from check_pulse import ROOT, VERSION, require


def check(opt, work):
    out = Path("bin") / opt.configuration / "net11.0"
    cli = (ROOT / "cli" if opt.bundle else ROOT / "src/Astra.Mixin.Cli" / out) / "Astra.Mixin.Cli.dll"
    sample = ROOT / ("demo/studio" if opt.bundle else "samples/Studio")
    app = (sample if opt.bundle else sample / "App" / out) / "Studio.App.dll"

    def plugin(name):
        folder = ("mods" if name == "Markers" else name.lower()) if opt.bundle else Path(name) / out
        return sample / folder / "Studio.Markers.dll"

    markers, overlap, review, reversed_mod = map(plugin, ("Markers", "Overlap", "Review", "Reversed"))
    originals = {p: sha256(p.read_bytes()).digest() for p in (app, markers, overlap, review, reversed_mod)}

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, timeout=120, encoding="utf-8")
        require(p.returncode == code, f"{args} returned {p.returncode}\n{p.stdout}\n{p.stderr}")
        return p.stdout.strip()

    def command(task, mod, *args, code=0):
        return run(cli, task, app, "--mod", mod, *args, code=code)

    def audit(name, mod, *args, code=0):
        path = work / f"Audit-v{VERSION}-Studio{name}.html"
        data = json.loads(command("audit", mod, *args, "--json", "--html", path, code=code))
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / path.name).open("xb") as output:
                output.write(path.read_bytes())
        return data, path.read_text(encoding="utf-8")

    def plan_for(mod, count):
        text = command("plan", mod, "--json")
        plan = json.loads(text)
        hook, = plan["Hooks"]
        row, = plan["Selections"]
        require(plan["SchemaVersion"] == PLAN and hook["Point"] == "Multi" and hook["Slice"] is None, "multi")
        parts = row["Slices"]
        require([s["Id"] for s in parts] == ["encore", "opening"] and len(row["SliceSha256"]) == 64, "slice IDs")
        offsets = []
        for s in parts:
            require(all(s["Range"]["StartOffset"] <= o <= s["Range"]["EndOffset"]
                        for o in s["CandidateOffsets"]), "candidate outside range")
            offsets.extend(s["CandidateOffsets"])
        require(len(offsets) == count and sorted(set(offsets)) == hook["Offsets"] and
                row["Candidates"] == row["Selected"] == 3, "ordered union")
        return plan, text

    require(run(app) == "played=6 marked=0", "unchanged host")
    expected = "played=6 marked=235"
    base, text = plan_for(markers, 3)
    plan_file = work / "录音室 plan.json"
    plan_file.write_text(text, encoding="utf-8")
    baseline = ("--baseline", plan_file)
    ready, html = audit("", markers, *baseline)
    plain = command("plan", markers)
    require(ready["Status"] == "Ready" and ready["Selections"] == base["Selections"] and
            all(s in html and s in plain for s in ("Slice opening", "Slice encore", "IL_")), "slice diagnostics")
    require(command("run", markers, *baseline) == expected, "disjoint ranges")
    other, _ = plan_for(overlap, 4)
    shared, _ = audit("Overlap", overlap)
    require(shared["Status"] == "Ready" and len(shared["Sites"]) == 3 and
            all(len(s["Chain"]) == 1 for s in shared["Sites"]), "one handler per physical site")
    require(command("run", overlap) == "played=6 marked=234" and
            base["Hooks"][0]["Offsets"] != other["Hooks"][0]["Offsets"], "overlap executes once")
    print("PASS Studio disjoint and overlapping slices, three unique calls, plan, text, HTML and audit")

    revised, _ = plan_for(review, 3)
    require(base["Hooks"][0]["Offsets"] == revised["Hooks"][0]["Offsets"], "same selected calls")
    changed, html = audit("Review", review, *baseline, code=3)
    drift, = [f for f in changed["Findings"] if f["Code"] == "AM303"]
    require(changed["Status"] == "Review" and "AM303" in html and
            "ordinal=-1" in drift["Before"] and "ordinal=0" in drift["After"], "boundary-only change")
    require(not command("run", review, *baseline, code=3), "unexpected launch")
    command("weave", review, *baseline, "--out", work / "review", code=3)
    invalid, page = audit("Reversed", reversed_mod, code=2)
    require(invalid["Status"] == "Blocked" and "AM137" in page and "encore" in page, "reversed range")
    command("weave", reversed_mod, "--out", work / "bad", code=2)
    base["Selections"][0]["Slices"][0]["CandidateOffsets"][0] += 1
    damaged = work / "altered.json"
    damaged.write_text(json.dumps(base), encoding="utf-8")
    require("AM160" in command("audit", markers, "--baseline", damaged, "--json", code=2), "altered slice")
    require(not (work / "review").exists() and not (work / "bad").exists() and
            not list(work.glob("*.stage-*")), "unexpected partial output")
    verify = ("--verify-il", opt.verifier.resolve()) if opt.verifier else ()
    target = work / "standalone"
    command("weave", markers, *baseline, "--out", target, *verify)
    require(run(target / app.name) == expected and json.loads((target / "astra-plan.json").read_text(
        encoding="utf-8")) == json.loads(text), "standalone")
    require(all(sha256(p.read_bytes()).digest() == h for p, h in originals.items()), "originals modified")
    print("PASS Studio AM303 on identical sites, AM137 on reversed bounds, AM160, guarded launch and export")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-studio-") as tmp:
        check(parser.parse_args(), Path(tmp))
