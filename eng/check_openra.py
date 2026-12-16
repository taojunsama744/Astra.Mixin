"""Reproduce the OpenRA offline economy checks with a user-supplied portable game."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile

from check_pulse import ROOT, VERSION, require


def exercise(game, bundle):
    sample = ROOT / "samples/OpenRA"
    binary = Path("bin/Release/net11.0")
    cli = ROOT / ("cli" if bundle else "src/Astra.Mixin.Cli" / binary / "publish") / "Astra.Mixin.Cli.dll"
    feed = ROOT / ("packages" if bundle else "artifacts/packages")
    common, cnc = [game / f"OpenRA.Mods.{name}.dll" for name in ("Common", "Cnc")]
    inputs = [common, cnc, game / "OpenRA.Game.dll", game / "mods/ra/maps/a-path-beyond.oramap"]

    def hashes():
        return {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in inputs}

    def assembly(name):
        return sample / name / binary / (name + ".dll")

    def dotnet(*args, events=None):
        result = subprocess.run(["dotnet", *args], cwd=sample, env=dict(os.environ, OPENRA_DIR=str(game)),
                                capture_output=True, timeout=180, encoding="utf-8", errors="replace")
        require(result.returncode == 0, f"{args} failed\n{result.stdout[-1500:]}\n{result.stderr[-1500:]}")
        if events is not None:
            events.extend(line for line in result.stderr.splitlines() if line.startswith("capacity="))
        return result.stdout

    before = hashes()
    dotnet("build", "OpenRA-Lab.slnx", "-c", "Release", "--source", feed, "--disable-build-servers", "-m:2")
    hits = json.loads(dotnet(cli, "targets", common, "--find", "PlayerResources::Give", "--json"))
    require([x["Selector"].split("::")[-1] for x in hits] == ["GiveCash(int)", "GiveResources(int)"], hits)
    host = [assembly("Offline"), "--module", common, "--module", cnc, "--mod", assembly("Headless")]
    ore, storage = ["--mod", assembly("DoubleOre")], ["--mod", assembly("Storage")]
    scenarios = {}
    for name, mods, expected in (
        ("control", [], (3000, 1000, 2000, 1500)),
        ("doubleOre", ore, (3000, 2000, 3000, 2500)),
        ("storage", storage, (4500, 1000, 2000, 1500)),
        ("combined", ore + storage, (4500, 2000, 4000, 3500)),
        ("reversed", storage + ore, (4500, 2000, 4000, 3500)),
        ("restored", [], (3000, 1000, 2000, 1500)),
    ):
        row = json.loads(dotnet(cli, "run", *host, *mods, "--", "--json"))
        require(row["version"] == "release-20250330" and row["uid"] == "7e767f4aef4530b9a79842a240db60a6bd8d9e6c"
                and row["rules"] == 307 and row["silo"] == "silo", row)
        actual = row["size"], row["ore"]["stored"], row["gems"]["stored"], row["spent"]["stored"]
        require(actual == expected and row["removed"]["capacity"] == row["removed"]["stored"] == 0, row)
        for tick, key in enumerate(("start", "ore", "gems", "spent", "removed"), 3):
            require(row[key]["tick"] == tick and row[key]["cash"] == 5000, row)
        require(row["spent"]["earned"] == row["gems"]["stored"], row)
        scenarios[name] = row
        print(f"PASS {name} {actual}", flush=True)
    require(scenarios["control"] == scenarios["restored"] and scenarios["combined"] == scenarios["reversed"],
            "Order or rollback mismatch")
    capacity, history = ["--mod", assembly("Capacity")], ["--mod", assembly("CapacityLog")]
    expressions = []
    for op, sign in (("Add", "+"), ("Remove", "-")):
        method = "PlayerResources::" + op + "StorageCapacity"
        sites = json.loads(dotnet(cli, "targets", common, "--expressions", method, "--json"))
        match = [s for s in sites if s["Pattern"] == f"this.ResourceCapacity {sign} capacity"]
        require(len(match) == 1 and match[0]["Result"] == "int", sites)
        expressions.append({"method": method, **match[0]})
    logs = {}
    stack = capacity + history + ore
    for name, mods, control in (
        ("historyOnly", history, "control"),
        ("expressionOnly", capacity, "storage"),
        ("stack", stack, "combined"),
        ("stackReversed", ore + history + capacity, "combined"),
        ("unloaded", [], "control"),
    ):
        events = []
        result = json.loads(dotnet(cli, "run", *host, *mods, "--", "--json", events=events))
        require(result == scenarios[control], f"{name} changed the economy: {result}")
        size = result["size"]
        expected = [f"capacity={size} peak={size}", f"capacity=0 peak={size}"] if assembly("CapacityLog") in mods else []
        require(events == expected, f"{name} missing, duplicate or leaked notifications: {events}")
        logs[name] = events
        print(f"PASS {name} {size} {events}", flush=True)
    with tempfile.TemporaryDirectory(prefix="astra OpenRA ") as folder:
        output = Path(folder).resolve() / "staged"
        dotnet(cli, "weave", *host, *ore, *storage, "--out", output)
        audit = json.loads(dotnet(cli, "audit", *host, *ore, *storage, "--baseline", output / "astra-plan.json", "--json"))
        require(audit["Status"] == "Ready" and audit["ComparedToBaseline"] and audit["HookCount"] == 6, audit)
        require(json.loads(dotnet(output / "Offline.dll", "--json")) == scenarios["combined"], "Export mismatch")
        merged = output.with_name("merged")
        dotnet(cli, "weave", *host, *stack, "--out", merged)
        baseline = merged / "astra-plan.json"
        plan = json.loads(baseline.read_bytes())
        require({"UniqueProperty", "UniqueEvent"} <= {m["Kind"] for m in plan["Members"]}, "Missing history")
        check = json.loads(dotnet(cli, "audit", *host, *ore, *history, *capacity, "--baseline", baseline, "--json"))
        require(check["Status"] == "Ready" and check["ComparedToBaseline"], check)
        events = []
        require(json.loads(dotnet(merged / "Offline.dll", "--json", events=events)) == scenarios["combined"]
                and events == logs["stack"], "Standalone event history did not match")
    require(hashes() == before, "Changed an OpenRA input")
    print("PASS baseline audit, standalone run and original files")
    return dict(version=VERSION, inputs=before, audit=audit["Status"], standalone=True, scenarios=scenarios,
                expressions=expressions, events=logs, historyAudit=check["Status"], inputsUnchanged=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, required=True, help="trusted release-20250330 x64 portable folder")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--report", type=Path)
    opts = parser.parse_args()
    if opts.report and opts.report.exists():
        parser.error("Choose a new report file.")
    result = exercise(opts.game.resolve(), opts.bundle)
    if opts.report:
        with opts.report.open("x", encoding="utf-8", newline="\n") as stream:
            stream.write(json.dumps(result, indent=2) + "\n")
