"""Check per-request planning, rule lifetimes, review gates and policy-free export."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

from check_freeze import PLAN
from check_pulse import ROOT, VERSION, require


def check(opt, work):
    out = Path("bin") / opt.configuration / "net11.0"
    cli = (ROOT / "cli" if opt.bundle else ROOT / "src/Astra.Mixin.Cli" / out) / "Astra.Mixin.Cli.dll"
    root = ROOT / ("demo/beacon" if opt.bundle else "samples/Beacon")
    app = (root if opt.bundle else root / "App" / out) / "Beacon.App.dll"
    rules = (root / "mods" if opt.bundle else root / "Rules" / out) / "Beacon.Rules.dll"
    source = (root / "policy" if opt.bundle else root / "Policy" / out) / "Beacon.Policy.dll"
    originals = {p: sha256(p.read_bytes()).digest() for p in (app, rules, source)}
    policy = work / "策略" / source.name
    policy.parent.mkdir()
    shutil.copy2(source, policy)
    service = ("--service", str(policy) + "::Beacon.DisplayService")
    maintenance = ("--config-plugin", str(policy) + "::Beacon.Maintenance")
    client = ("--side", "client", *service)

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=work, capture_output=True, text=True, timeout=120, encoding="utf-8")
        require(p.returncode == code, f"{args} returned {p.returncode}\n{p.stdout}\n{p.stderr}")
        return p.stdout.strip()

    def command(task, *args, code=0):
        return run(cli, task, app, "--mod", rules, *args, code=code)

    def audit(label, *args, code=0):
        path = work / f"Audit-v{VERSION}-Beacon{label}.html"
        data = json.loads(command("audit", *args, "--json", "--html", path, code=code))
        if opt.reports:
            opt.reports.mkdir(parents=True, exist_ok=True)
            with (opt.reports / path.name).open("xb") as output:
                output.write(path.read_bytes())
        return data, path.read_text(encoding="utf-8")

    require(run(app) == command("run") == "board=30 kiosk=30", "neutral side")
    require(command("run", "--side", "server") == "board=31 kiosk=31", "server dispatch")
    require(command("run", *client) == "board=25 kiosk=30", "partial display rollout")
    require(command("run", *client, "--flag", "kiosk", "--flag", "evening") == "board=20 kiosk=20", "evening")
    require(command("run", *client, "--flag", "kiosk", *maintenance) == "board=30 kiosk=25", "first veto")
    print("PASS Beacon neutral, server and client sides, gated rollout, service points and explicit config plugin")

    text = command("plan", *client, "--json")
    require(text == command("plan", "--side", "client", "--service", str(source) + "::Beacon.DisplayService",
                            "--json"), "policy path leaked into plan")
    base = json.loads(text)
    env = base["Environment"]
    require(base["SchemaVersion"] == PLAN and env["Side"] == "Client" and env["Flags"] == [], "side")
    require(env["Services"][0]["Id"] == env["ConfigPlugins"][0]["Service"] ==
            env["ServicePoints"][0]["Service"] == "beacon.service", "extension origin")
    require([d["Apply"] for d in env["Decisions"]] == [True, False, False, False] and
            [len(d["Votes"]) for d in env["Decisions"]] == [1, 1, 0, 0], "decision trace")
    require(len(base["Groups"]) == 1 and base["Groups"][0]["TargetType"] == "Beacon.Board", "class scope")
    plan = work / "规划.json"
    plan.write_text(text, encoding="utf-8")
    baseline = ("--baseline", plan)
    ready, page = audit("", *client, *baseline)
    plain = command("plan", *client)
    require(ready["Status"] == "Ready" and ready["Environment"] == env and
            all(value in plain and value in page for value in ("beacon.service", "beacon.line", "Kiosk rollout is closed")),
            "audit identity")
    changed, page = audit("Review", *client, *maintenance, "--flag", "kiosk", *baseline, code=3)
    require({"AM326", "AM327"} <= {f["Code"] for f in changed["Findings"]} and
            "Board &lt;maintenance&gt;" in page and "<maintenance>" not in page, "decision review and escaping")
    require(not command("run", *client, "--flag", "unused", *baseline, code=3), "unexpected launch")
    command("weave", *client, "--flag", "kiosk", *baseline, "--out", work / "review", code=3)
    invalid, _ = audit("Blocked", *client, "--flag", "require-both", code=2)
    require(invalid["Status"] == "Blocked" and invalid["Findings"][0]["Code"] == "AM323" and
            "OnPlanReady" in invalid["Findings"][0]["Message"], "failed final approval")
    command("weave", *client, "--flag", "require-both", "--out", work / "bad", code=2)
    require(not (work / "bad").exists() and not (work / "review").exists() and
            not list(work.glob("*.stage-*")), "partial output")
    print("PASS Beacon deterministic context, review, escaped decision reasons, rejection and no partial output")

    for error, args in [("AM320", ("--side", "unknown")), ("AM320", ("--flag", "bad!")),
                        ("AM324", ("--config-plugin", service[1])), ("AM324", ("--service", maintenance[1])),
                        ("AM321", (*client, *service)), ("AM251", ("--side", "client"))]:
        report = json.loads(command("audit", *args, "--json", code=2))
        require(any(f["Code"] == error for f in report["Findings"]), f"expected {error} for {args}")
    base["Environment"]["Decisions"][1]["Apply"] = True
    altered = work / "altered.json"
    altered.write_text(json.dumps(base), encoding="utf-8")
    require("AM160" in command("audit", *client, "--baseline", altered, "--json", code=2), "tampered veto")
    verify = ("--verify-il", opt.verifier.resolve()) if opt.verifier else ()
    target = work / "standalone"
    command("weave", *client, *baseline, "--out", target, *verify)
    policy.rename(work / "unavailable")
    require(not (target / source.name).exists() and run(target / app.name) == "board=25 kiosk=30" and
            json.loads((target / "astra-plan.json").read_text(encoding="utf-8")) == json.loads(text), "standalone")
    require(all(sha256(p.read_bytes()).digest() == h for p, h in originals.items()), "originals modified")
    print("PASS Beacon provider validation, snapshot integrity and independent export without planning extensions")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=["Release", "Debug"], default="Release")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-beacon-") as tmp:
        check(parser.parse_args(), Path(tmp))
