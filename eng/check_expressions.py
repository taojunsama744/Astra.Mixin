"""Build the FarmStand mod offline, then replay the same DLL against a changed game."""
import argparse
from hashlib import sha256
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
    feed = ROOT / ("packages" if options.bundle else "artifacts/packages")
    src = ROOT / "samples/FarmStand"
    built = ROOT / "demo/farmstand" if options.bundle else src / release
    cli = work / "cli/Astra.Mixin.Cli.dll"
    shutil.copytree(tools, cli.parent)
    packages = work / "packages"
    packages.mkdir()
    shutil.copy2(feed / f"Astra.Mixin.{VERSION}.nupkg", packages)
    game = work / "FarmStand.dll"
    for suffix in (".dll", ".runtimeconfig.json", ".deps.json"):
        shutil.copy2(built / ("FarmStand" + suffix), work)
    env = dict(os.environ, NUGET_PACKAGES=str(work / "cache"), DOTNET_CLI_HOME=str(work / "home"),
               DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1",
               DOTNET_GENERATE_ASPNET_CERTIFICATE="false", UseSharedCompilation="false", MSBUILDDISABLENODEREUSE="1")

    def run(*args, code=0, answers=""):
        p = subprocess.run(["dotnet", *args], cwd=work, env=env, input=answers, capture_output=True,
                           encoding="utf-8", timeout=180)
        require(p.returncode == code, f"{args} -> {p.returncode}\n{p.stdout[-1300:]}\n{p.stderr[-900:]}")
        return (p.stdout + (p.stderr if code else "")).strip()

    def expressions(method):
        return json.loads(run(cli, "targets", game, "--expressions", "Stand::" + method, "--json"))

    original = sha256(game.read_bytes()).digest()
    require(run(game) == "apple=360 pear=360 affordable=False", "unexpected original game")
    product, total = expressions("Quote")
    require(product["Pattern"] == "price * units" and product["Result"] == "int" and
            total["Pattern"] == "(price * units) + fee", (product, total))
    condition, = expressions("CanBuy")
    require(condition["Result"] == "bool" and condition["Pattern"] == "coins >= total", condition)
    project = work / "MyMod"
    new = (cli, "new", "farm.half", "--game", game, "--target", "Stand::Quote", "--out", project)
    for args, word in [(("price *",), "AM340"), (("units * price",), "AM131"),
                       (("price * units", "--at", "value"), "--expression")]:
        message = run(*new, "--expression", *args, code=1)
        require(word in message and not project.exists(), message)
    run(*new, "--expression", product["Pattern"])
    file = project / "Mixin.cs"
    source = file.read_text(encoding="utf8")
    require('Expression("price * units")' in source and "int current, string item" in source, source)
    file.write_text(source.replace("return current;", 'return item == "apple" ? current / 2 : current;'), encoding="utf8")
    expected = "apple=210 pear=360 affordable=True"
    require(expected in run("run", "--project", project, "-c", "Release"), "discount affected the fee or pears")
    mod = project / release / "AstraPlugin.farm.half.dll"
    args = ("--mod", mod)
    saved = work / "plan.json"
    run(cli, "plan", game, *args, "--out", saved)
    plan = json.loads(saved.read_bytes())
    require(plan["Selections"][0]["PointSpec"] == "Expression price * units" and
            plan["Hooks"][0]["Offsets"] == [product["Offset"]], "preview and plan disagree")
    hashes = {p: sha256(p.read_bytes()).digest() for p in (mod, saved)}
    verify = ("--verify-il", options.verifier.resolve()) if options.verifier else ()
    run(cli, "weave", game, *args, "--baseline", saved, *verify, "--out", "standalone")
    require(run("standalone/FarmStand.dll") == expected, "export")
    print("PASS expression preview, type inference, generated mod and standalone subtotal", flush=True)

    run(cli, "new", "--interactive", "--game", game, "--out", "Check", answers="CanBuy\n1\n9\n1\nfarm.check\n")
    generated = work / "Check/Mixin.cs"
    text = generated.read_text(encoding="utf8")
    require('Expression("coins >= total")' in text and "bool current" in text, text)
    generated.write_text(text.replace("return current;", "return !current;"), encoding="utf8")
    require("apple=360 pear=360 affordable=True" in run("run", "--project", "Check", "-c", "Release"), "bool")
    print("PASS guided comparison, no original DLL replacement", flush=True)

    def variant(name, rule):
        folder = work / name
        folder.mkdir()
        shutil.copy2(src / "FarmStand.csproj", folder)
        code = (src / "Program.cs").read_text(encoding="utf8")
        changed = code.replace("price * units + fee", rule)
        require(changed != code, "game fixture changed")
        (folder / "Program.cs").write_text(changed, encoding="utf8")
        run("build", folder, "-c", "Release", "--source", packages, "--disable-build-servers", "-m:1",
            "-p:Version=" + VERSION)
        return folder / release / game.name

    moved = variant("Moved", "fee + price * units")
    require(run(cli, "run", moved, *args) == expected, "moved subtotal")
    review = json.loads(run(cli, "audit", moved, *args, "--baseline", saved, "--json", code=3))
    require(review["Status"] == "Review" and review["ComparedToBaseline"] and
            "AM164" in {f["Code"] for f in review["Findings"]}, review)
    duplicate = variant("Repeated", "price * units + fee + price * units")
    refused = run(cli, "new", "farm.bad", "--game", duplicate, "--target", "Stand::Quote",
                  "--expression", product["Pattern"], "--out", "invalid", code=1)
    require("AM131" in refused and refused.count("IL_") >= 2, refused)
    for update in (duplicate, variant("Removed", "price + fee")):
        message = run(cli, "weave", update, *args, "--out", "invalid", code=2)
        require("AM131" in message and not list(work.glob("invalid*")), message)
    require(original == sha256(game.read_bytes()).digest() and
            all(sha256(p.read_bytes()).digest() == digest for p, digest in hashes.items()), "modified inputs")
    print("PASS same mod after reordering, baseline review and atomic refusal of ambiguous or removed operations")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra-expressions-") as tmp:
        check(Path(tmp).resolve(), parser.parse_args())
