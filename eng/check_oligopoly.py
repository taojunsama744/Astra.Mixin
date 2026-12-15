"""Run two trades through an external, unmodified Oligopoly game with independent C# mods."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import subprocess
import tempfile

from check_pulse import ROOT, require


def exercise(game, bundle=False, verifier=None, feed=None):
    sample = ROOT / "samples/Oligopoly"
    release = Path("bin/Release/net11.0")
    cli = ROOT / ("cli" if bundle else "src/Astra.Mixin.Cli" / release) / "Astra.Mixin.Cli.dll"
    packages = feed or ROOT / ("packages" if bundle else "artifacts/packages")
    require(game.is_file() and game.name == "Oligopoly.dll", "Specify your original Oligopoly.dll")
    environment = dict(os.environ, OligopolyDll=str(game), DOTNET_NOLOGO="1")

    def dotnet(*args):
        result = subprocess.run(["dotnet", *args], cwd=sample, env=environment, stdin=subprocess.DEVNULL,
                                capture_output=True, encoding="utf-8", errors="replace", timeout=150)
        require(result.returncode == 0, f"{args} failed\n{result.stdout[-1800:]}\n{result.stderr[-1200:]}")
        return result.stdout

    def receipts(log):
        require("ASTRA_TRADE_OK" in log, "Game did not exit normally")
        return [json.loads(row.removeprefix("ASTRA_TRADE ")) for row in log.splitlines() if row.startswith("ASTRA_TRADE ")]

    def flags(mods):
        return [arg for name in ["Scenario", *mods] for arg in ("--mod", sample / name / release / (name + ".dll"))]

    original = sha256(game.read_bytes()).hexdigest()
    identity = json.loads(dotnet(cli, "--version", "--json"))
    dotnet("build", "Oligopoly-Lab.slnx", "-c", "Release", "--source", packages, "--disable-build-servers", "-m:2")
    cases = {}
    for label, mods in [("original", []), ("starter", ["Starter"]), ("sale", ["Sale"]),
                        ("both", ["Starter", "Sale"]), ("reversed", ["Sale", "Starter"]), ("restored", [])]:
        initial = 12000 if "Starter" in mods else 10000
        unit = 750 if "Sale" in mods else 1500
        buy = initial - 2 * unit - 2000
        expected = [
            dict(buying=True, before=initial, after=buy, worth=initial, first=2, second=1, firstPrice=unit, secondPrice=2000),
            dict(buying=False, before=buy, after=buy + unit, worth=initial, first=1, second=1, firstPrice=unit, secondPrice=2000)
        ]
        cases[label] = receipts(dotnet(cli, "run", game, *flags(mods)))
        require(cases[label] == expected, f"{label} unexpected transactions: {cases[label]}")
        print(f"PASS {label} cash {initial} -> {buy} -> {buy + unit}", flush=True)

    with tempfile.TemporaryDirectory(prefix="astra trade ") as tmp:
        output = Path(tmp).resolve() / "staged"
        verify = ["--verify-il", verifier.resolve()] if verifier else []
        inputs = [game, *flags(["Starter", "Sale"])]
        log = dotnet(cli, "weave", *inputs, "--out", output, *verify)
        config = game.with_suffix(".runtimeconfig.json")
        if config.is_file():
            require((output / config.name).read_bytes() == config.read_bytes(), "Runtime configuration changed")
            framework = json.loads(config.read_text(encoding="utf-8-sig"))["runtimeOptions"].get("framework", {})
            if framework.get("version", "").startswith("8."):
                require(f"dotnet --fx-version {identity['Runtime']} Oligopoly.dll" in log, "Missing runtime guidance")
        report = json.loads(dotnet(cli, "audit", *inputs, "--json", "--baseline", output / "astra-plan.json"))
        require(report["ComparedToBaseline"] and report["Status"] == "Ready", report)
        # The game was built for .NET 8. Its standalone runtimeconfig still selects 8.
        result = dotnet("--fx-version", identity["Runtime"], output / game.name)
        require(receipts(result) == cases["both"], "Export produced a different receipt")
    require(sha256(game.read_bytes()).hexdigest() == original, "Changed original game")
    print("PASS original hash, Ready baseline and independent execution")
    return dict(game="Oligopoly", originalSha256=original, runtime=identity["Runtime"], version=identity["Version"],
                audit="Ready", originalUnchanged=True, standalone=True, verifiedIL=verifier is not None, cases=cases)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", required=True, type=Path, help="path to a trusted Oligopoly.dll")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--verifier", type=Path)
    parser.add_argument("--report", type=Path)
    args = parser.parse_args()
    if args.report and args.report.exists():
        parser.error("Choose a new report path.")
    results = exercise(args.game.resolve(), args.bundle, args.verifier)
    if args.report:
        with args.report.open("x", encoding="utf-8", newline="\n") as stream:
            stream.write(json.dumps(results, indent=2) + "\n")
