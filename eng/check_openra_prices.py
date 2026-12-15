"""Inspect the OpenRA price mods without opening the game. Keep the audits for mod authors."""
import argparse
import json
import os
from pathlib import Path
import subprocess
from check_pulse import require


def exercise(kit, out):
    game = kit / "Game"
    tool = kit / "cli/Astra.Mixin.Cli.dll"
    require(tool.is_file() and (game / "RedAlert.dll").is_file(), "Use the extracted kit with its Game folder.")
    out.mkdir(parents=True, exist_ok=False)
    environment = dict(os.environ, OPENRA_DIR=str(game))
    subprocess.run(["dotnet", "build", kit / "OpenRA-Lab.slnx", "-c", "Release", "--source", kit / "packages",
                    "--disable-build-servers", "-m:2", "-v:q"], env=environment, cwd=kit, timeout=150, check=True)

    def command(action, mods, *options, code=0):
        args = ["dotnet", tool, action, game / "RedAlert.dll"]
        for name in ["OpenRA.Mods.Common", "OpenRA.Mods.Cnc", "OpenRA.Platforms.Default"]:
            args += ["--module", game / (name + ".dll")]
        for name in mods:
            args += ["--mod", kit / name / "bin/Release/net11.0" / (name + ".dll")]
        result = subprocess.run([*args, *options], capture_output=True, text=True, encoding="utf-8", errors="replace",
                                cwd=kit, env=environment, timeout=120)
        require(result.returncode == code, f"{action} returned {result.returncode}\n{result.stderr[-1000:]}")
        return result.stderr if code and action != "audit" else result.stdout

    def audit(name, mods, *options, code=0):
        trace = command("audit", mods, *options, "--json", "--html", out / f"{name}.html", code=code)
        record = json.loads(trace)
        (out / f"{name}.json").write_text(trace, encoding="utf-8", newline="\n")
        return record

    regular = ["PowerPlant", "GridFee"]
    early = ["PowerPlant", "EarlyFee"]
    conflict = ["PowerPlant", "FixedPrice"]
    baseline = out / "stack-plan.json"
    command("plan", regular, "--out", baseline)
    require(json.loads(command("plan", regular[::-1], "--json")) == json.loads(baseline.read_bytes()),
            "The order of DLL arguments changed the plan.")
    expected = ["lab.power", "lab.grid-fee"]
    for name, mods, owners in [("stack", regular, expected), ("fee-first", early, expected[::-1])]:
        result = audit(name, mods)
        require(result["Status"] == "Ready" and len(result["Findings"]) == 2, name)
        for row in result["Findings"]:
            require(row["Code"] == "AM187" and row["Severity"] == "Info" and
                    [p["Id"] for p in row["Participants"]] == owners and "GetProductionCost" in row["Target"], row)
        require(not any(s["Conflict"] for s in result["Sites"]), name)
        require(result == json.loads(command("audit", mods[::-1], "--json")), "Audit changed with DLL order.")
    reviewed = audit("order-change", early, "--baseline", baseline, code=3)
    require(reviewed["Status"] == "Review" and reviewed["ComparedToBaseline"], "Lost the saved plan guard.")
    require(not json.loads(command("audit", ["PowerPlant", "ClientTest"], "--strict-returns", "--json"))["Findings"],
            "The read-only price probes were flagged as writers.")
    print("PASS ordered price chains, stable reversed inputs, baseline and passive probes", flush=True)

    for name, mods, flags, diagnostic in [("strict", regular, ["--strict-returns"], "AM187"),
                                          ("exclusive", conflict, [], "AM184")]:
        denied = audit(name, mods, *flags, code=2)
        require(denied["Status"] == "Blocked" and len(denied["Findings"]) == (2 if name == "strict" else 1), name)
        for row in denied["Findings"]:
            require(row["Code"] == diagnostic and row["Severity"] == "Error" and row["Resolution"] and
                    {p["Assembly"] for p in row["Participants"]} == set(mods), row)
        if name == "strict":
            require({s["Offset"] for s in denied["Sites"] if s["Conflict"]} ==
                    {f["Offset"] for f in denied["Findings"]}, name)
        for action, options in [("plan", ["--out", out / "rejected.json"]),
                                ("weave", ["--out", out / "rejected"])]:
            message = command(action, mods, *flags, *options, code=2)
            require(all(x in message for x in [diagnostic, "GetProductionCost", *[m + ".dll" for m in mods]]), message)
        require(not list(out.glob("rejected*")), "A blocked operation published a file.")
    print("PASS strict and exclusive errors name both parties and prevent publication")
    if os.name == "nt":
        for mode, status, diagnostic in [("--preview", 0, "AM187"), ("--strict", 2, "AM187"), ("--conflict", 2, "AM184")]:
            result = subprocess.run([os.environ["COMSPEC"], "/d", "/c", "Client.cmd", mode, "--no-pause"],
                                    cwd=kit, env=environment, capture_output=True, encoding="utf-8", errors="replace",
                                    timeout=150)
            log = result.stdout + result.stderr
            require(result.returncode == status and diagnostic in log and "PowerPlant/Mixin.cs:" in log and
                    "Starting a local OpenRA game" not in log, f"{mode} exited {result.returncode}\n{log[-1600:]}")
        print("PASS Windows price scripts, expected exit codes, source locations and no client startup")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--kit", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path, help="new directory for HTML and JSON reports")
    args = parser.parse_args()
    exercise(args.kit.resolve(), args.out.resolve())
