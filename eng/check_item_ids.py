"""Use one compiled reward mod with reordered, removed, duplicated and dynamic game IDs."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

from check_pulse import ROOT, VERSION, require


def check(work, options):
    release = Path("bin/Release/net11.0")
    tools = ROOT / ("cli" if options.bundle else "src/Astra.Mixin.Cli" / release / "publish")
    packages = ROOT / ("packages" if options.bundle else "artifacts/packages")
    project = ROOT / "samples/Orchard"
    source = ROOT / "demo/orchard" if options.bundle else project / release
    kit = work / "果园 RC2"
    cli = Path("cli/Astra.Mixin.Cli.dll")
    host = Path("original/Orchard.dll")
    selector = "Orchard.Rewards::OpenCrate()"
    shutil.copytree(tools, kit / "cli")
    (kit / "packages").mkdir()
    shutil.copy2(packages / f"Astra.Mixin.{VERSION}.nupkg", kit / "packages")
    (kit / host.parent).mkdir()
    for ext in (".dll", ".runtimeconfig.json", ".deps.json"):
        shutil.copy2(source / ("Orchard" + ext), kit / host.parent)

    env = dict(os.environ, NUGET_PACKAGES=str(work / "fresh"), DOTNET_CLI_HOME=str(work / "home"),
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1", DOTNET_GENERATE_ASPNET_CERTIFICATE="false",
               DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1", MSBUILDDISABLENODEREUSE="1", UseSharedCompilation="false")

    def run(*args, code=0, cwd=kit, answers=""):
        proc = subprocess.run(["dotnet", *args], cwd=cwd, env=env, timeout=180, input=answers, capture_output=True,
                              encoding="utf-8")
        require(proc.returncode == code, f"{args} -> {proc.returncode}\n{proc.stdout[-1500:]}\n{proc.stderr[-1000:]}")
        return proc.stdout.strip() if code == 0 else proc.stdout + proc.stderr

    def digest(p):
        return hashlib.sha256((kit / p).read_bytes()).hexdigest()

    def show(game):
        return json.loads(run(cli, "targets", game, "--calls", selector, "--show-strings", "--json"))

    require("apple" not in run(cli, "targets", host, "--calls", selector, "--json"), "unexpected literal disclosure")
    rows = show(host)
    require([r["Literal"] for r in rows] == ["apple", "pear", "honey"] and all(r["UniqueLiteral"] for r in rows), rows)
    run(cli, "new", "--interactive", "--game", host, answers="OpenCrate\n1\n6\n1\n1\nfarm.apples\n")
    mod = kit / "farm.apples"
    code = mod / "Mixin.cs"
    body = code.read_text(encoding="utf-8")
    require("ModifyArg(" in body and 'StringArg = "apple"' in body and "Ordinal =" not in body, body)
    original = run(host, "rewards")
    require("苹果 +3" in original and run("run", "-c", "Release", "--", "rewards", cwd=mod) == original, original)
    code.write_text(body.replace("        return value;", "        return value * 2;"), encoding="utf-8")
    expected = original.replace("苹果 +3", "苹果 +6")
    require(run("run", "-c", "Release", "--", "rewards", cwd=mod) == expected, "wrong reward")
    plugin = mod / release / "AstraPlugin.farm.apples.dll"
    args = ("--mod", plugin)
    approved = kit / "approved.json"
    run(cli, "plan", host, *args, "--out", approved)
    doc = approved.read_text(encoding="utf-8")
    require('StringArg[*]=' in doc and '\"apple\"' not in doc and json.loads(doc)["Hooks"][0]["ArgumentIndex"] == 1,
            "wrong binding or literal in saved plan")
    originals = {p: digest(p) for p in (host, plugin, approved)}
    print("PASS normal generated mod, ID-specific quantity edit and redacted plan", flush=True)

    # Each variant has the same assembly and target name. Never rebuild the original mod.
    def variant(name, change=None):
        folder = work / name
        shutil.copytree(project, folder, ignore=shutil.ignore_patterns("bin", "obj"))
        file = folder / "Rewards.cs"
        if change:
            src = file.read_text(encoding="utf-8")
            updated = change(src)
            require(updated != src, name)
            file.write_text(updated, encoding="utf-8")
        flags = [] if change else ["-p:DefineConstants=REORDERED"]
        run("build", folder, "-c", "Release", "--source", kit / "packages", "--disable-build-servers",
            "-m:1", "-o", kit / name, *flags)
        return Path(name) / "Orchard.dll"

    moved = variant("moved")
    require([r["Literal"] for r in show(moved)] == ["pear", "honey", "apple"], "game order unchanged")
    require(run(cli, "run", moved, *args, "--", "rewards") == expected, "mod followed old position")
    audit = json.loads(run(cli, "audit", moved, *args, "--baseline", approved, "--json", code=3))
    require(audit["Status"] == "Review" and audit["ComparedToBaseline"], audit)
    run(cli, "weave", moved, *args, "--baseline", approved, "--out", "pending", code=3)
    require(not (kit / "pending").exists(), "review gate left output")
    proof = ["--verify-il", options.verifier.resolve()] if options.verifier else []
    run(cli, "weave", moved, *args, "--out", "standalone", *proof)
    require(run("standalone/Orchard.dll", "rewards") == expected, "bad standalone output")
    print("PASS same plugin after reordering, review gate and standalone export", flush=True)

    duplicate = variant("duplicate", lambda s: s.replace('Give("pear", 2)', 'Give("apple", 2)'))
    dynamic = variant("dynamic", lambda s: s.replace('Give("apple", 3)', 'Give(Id(), 3)').replace(
        "public void OpenCrate()", 'private static string Id() => "apple"; public void OpenCrate()'))
    missing = variant("missing", lambda s: s.replace('Give("apple", 3)', 'Give("orange", 3)'))
    for game in (duplicate, dynamic, missing):
        failed = run(cli, "weave", game, *args, "--out", "invalid", code=2)
        require("AM131" in failed and not list(kit.glob("invalid*")), failed)
    for game in (duplicate, dynamic):
        msg = run(cli, "new", "farm.bad", "--game", game, "--target", selector, "--call", "1", "--modify-arg",
                  "1", "--by-id", "--out", "bad", code=1)
        require("--by-id" in msg and not list(kit.glob("bad*")), msg)
    run(cli, "new", "farm.position", "--game", host, "--target", selector, "--call", "2",
        "--modify-arg", "1", "--out", "position")
    by_position = (kit / "position/Mixin.cs").read_text(encoding="utf-8")
    require("Require = 3, Ordinal = 1" in by_position and "StringArg" not in by_position, by_position)
    run(cli, "new", "farm.observe", "--game", host, "--target", selector, "--call", "1", "--call", "3",
        "--at", "after", "--by-id", "--out", "observer")
    by_id = (kit / "observer/Mixin.cs").read_text(encoding="utf-8")
    require('StringArg = "apple"' in by_id and 'StringArg = "honey"' in by_id and "AtOrdinal" not in by_id, by_id)
    require(run("run", "-c", "Release", "--", "rewards", cwd=kit / "observer") == original, by_id)
    for bad in [("--call", "1", "--modify-arg", "2"), ("--modify-arg", "1"),
                ("--call", "1", "--call", "2", "--modify-arg", "0"), ("--by-id",)]:
        run(cli, "new", "farm.bad", "--game", host, "--target", selector, "--out", "bad", *bad, code=1)
        require(not list(kit.glob("bad*")), "partial project")
    require(all(digest(p) == h for p, h in originals.items()), "game, plugin or approved plan was modified")
    print("PASS missing, dynamic and duplicate IDs, malformed options, atomic refusal and original inputs", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-ids-") as tmp:
        check(Path(tmp).resolve(), parser.parse_args())
