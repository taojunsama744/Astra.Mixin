"""Build FarmStand mods offline, compose them, then replay the discount DLL against a changed game."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

from check_freeze import PLAN
from check_pulse import ROOT, VERSION, require


def check_members(work, run, cli, game, discount, release, bundle, verify):
    sample = ROOT / "samples/FarmStandMods"
    demo = ROOT / "demo/farmstand"
    mods = work / "mods"
    mods.mkdir()
    for name in ("Contracts", "Ledger", "Receipt"):
        folder = demo if name == "Contracts" else demo / "mods"
        source = folder if bundle else sample / name / release
        shutil.copy2(source / f"FarmStand.{name}.dll", work if name == "Contracts" else mods)
    ledger, receipt = (mods / f"FarmStand.{name}.dll" for name in ("Ledger", "Receipt"))
    solo = "apple=360 pear=360 affordable=False"
    for plugin in (ledger, receipt):
        require(run(cli, "run", game, "--mod", plugin) == solo, f"{plugin.name} requires the other mod")
    both = ("--mods", mods)
    plain = f"apple=360\nunits=3 highest=360\npear=360\nunits=6 highest=360\n{solo}"
    require(run(cli, "run", game, *both) == plain, "incorrect state or duplicate event subscription")
    combined = (*both, "--mod", discount)
    reverse = ("--mod", discount, "--mod", receipt, "--mod", ledger)
    saved = work / "members.json"
    run(cli, "plan", game, *combined, "--out", saved)
    plan = json.loads(saved.read_bytes())
    kinds = [m["Kind"] for m in plan["Members"]]
    require(plan["SchemaVersion"] == PLAN and kinds.count("UniqueProperty") == 2 and
            kinds.count("UniqueEvent") == 1 and len(plan["Interfaces"][0]["Slots"]) == 4 and
            sum(m["HasInitializer"] for m in plan["Members"]) == 1, "missing member metadata")
    require(plan == json.loads(run(cli, "plan", game, *reverse, "--json")), "mod order changed the plan")
    expected = "apple=210\nunits=3 highest=210\npear=360\nunits=6 highest=360\napple=210 pear=360 affordable=True"
    require(run(cli, "run", game, *reverse, "--baseline", saved) == expected, "incorrect combined result")
    run(cli, "weave", game, *combined, "--baseline", saved, *verify, "--out", "combined")
    require(run("combined/FarmStand.dll") == expected, "standalone game lost a dependency or binding")
    print("PASS separate mods, two load orders, private setter, event lifetime and generic helper", flush=True)

    # Compile the actual author code against the packaged analyzer in a clean consumer.
    project = work / "Author"
    project.mkdir()
    (project / "Author.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Astra.Mixin" Version="[{VERSION}]" />
    <Reference Include="FarmStand" HintPath="../FarmStand.dll" Private="false" />
    <Reference Include="FarmStand.Contracts" HintPath="../FarmStand.Contracts.dll" Private="false" />
  </ItemGroup>
</Project>""", encoding="utf8")
    for name in ("Ledger", "Receipt"):
        shutil.copy2(sample / name / f"{name}.cs", project)
    build = ("build", project, "-c", "Release", "--disable-build-servers", "-m:1", "-v:q")
    run(*build, "--source", work / "packages")
    require(run(cli, "run", game, "--mod", project / release / "Author.dll", "--mod", discount) == expected,
            "NuGet consumer differs from the two sample assemblies")
    (project / "Invalid.cs").write_text("""using Astra.Mixin;
[Mixin(typeof(FarmStand.Stand), Id="farm.bad")]
sealed class Invalid {
    [Unique] int Count { get; init; }
    [Unique] static T Borrow<T>(ref T value) => value;
}
""", encoding="utf8")
    errors = run(*build, "--no-restore", code=1)
    require("ASA046" in errors and "ASA047" in errors, errors)
    print("PASS offline NuGet author build and compiler diagnostics ASA046 / ASA047", flush=True)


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
    check_members(work, run, cli, game, mod, release, options.bundle, verify)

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
        # Preserve the game's assembly identity from Directory.Build.props when
        # compiling outside the repository. Only the method body should vary.
        run("build", folder, "-c", "Release", "--source", packages, "--disable-build-servers", "-m:1",
            "-p:Version=" + VERSION, "-p:AssemblyVersion=1.0.0.0")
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
    choices = json.loads(run(cli, "targets", duplicate, "--expressions", "Stand::Quote", "--json"))
    first, second = [i for i, c in enumerate(choices, 1) if c["Pattern"] == product["Pattern"]]
    wizard = (cli, "new", "--interactive", "--game", duplicate, "--out", "Second")
    prompt = f"Quote\n1\n9\n{second}\n"
    declined = run(*wizard, answers=prompt + "\n:q\n")
    require("AM131" in declined and not (work / "Second").exists(), "ambiguous selection was not confirmed")
    choice = run(*wizard, answers=prompt + "y\nfarm.second\n")
    selected = work / "Second/Mixin.cs"
    code = selected.read_text(encoding="utf8")
    offset = choices[second - 1]["Offset"]
    require(first < second and f"IL_{offset:04X}" in choice and "Require = 2, Ordinal = 1" in code, choice)
    selected.write_text(code.replace("return current;", 'return item == "apple" ? current / 2 : current;'), encoding="utf8")
    require("apple=510 pear=660 affordable=False" in run("run", "--project", "Second", "-c", "Release"),
            "selected occurrence changed more than one subtotal")
    precise = work / "Second" / release / "AstraPlugin.farm.second.dll"
    chosen = json.loads(run(cli, "plan", duplicate, "--mod", precise, "--json"))
    require(chosen["Hooks"][0]["Offsets"] == [offset] and chosen["Selections"][0]["Candidates"] == 2, chosen)
    changed_count = run(cli, "plan", game, "--mod", precise, code=2)
    require("AM131" in changed_count, changed_count)
    print("PASS guided disambiguation, cancellation, exact offset and rejection after a count change", flush=True)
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
