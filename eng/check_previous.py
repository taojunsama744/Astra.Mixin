"""Replay pinned historical releases through 1.1 against the candidate CLI."""
import argparse
from difflib import SequenceMatcher
from hashlib import sha256
import json
import os
from pathlib import Path
import subprocess
import tempfile
from zipfile import ZipFile

from check_pulse import ROOT, VERSION, require
import check_freeze
from compare_scale import BASELINE, DIGEST


def compare_packages(work, old, version, bundle):
    # Use the same backward-compatibility task as .NET SDK package validation.
    # Assembly versions can advance. Public signatures are also checked exactly below.
    project = work / "Compare.proj"
    project.write_text("""<Project>
  <UsingTask TaskName="Microsoft.DotNet.ApiCompat.Task.ValidatePackageTask"
      AssemblyFile="$(MSBuildSDKsPath)/Microsoft.NET.Sdk/tools/net11.0/Microsoft.DotNet.ApiCompat.Task.dll" />
  <Target Name="Check">
    <Microsoft.DotNet.ApiCompat.Task.ValidatePackageTask
        PackageTargetPath="$(Package)"
        BaselinePackageTargetPath="$(Previous)"
        RunApiCompat="true"
        EnableRuleCannotChangeParameterName="true"
        RuntimeGraph="$(MSBuildToolsPath)/PortableRuntimeIdentifierGraph.json"
        RoslynAssembliesPath="$(MSBuildToolsPath)/Roslyn/bincore" />
  </Target>
</Project>""", encoding="utf-8")
    packages = ROOT / ("packages" if bundle else "artifacts/packages")
    for name in ("Astra.Mixin", "Astra.Mixin.Weaver", "Astra.Mixin.Runtime"):
        before = old / "packages" / f"{name}.{version}.nupkg"
        after = packages / f"{name}.{VERSION}.nupkg"
        require(before.is_file() and after.is_file(), f"Missing package for {name}. Pack the release first.")
        subprocess.run(["dotnet", "msbuild", project, "-nologo", "-t:Check", "-v:minimal",
                        f"-p:Package={after}", f"-p:Previous={before}"], cwd=ROOT,
                       env=dict(os.environ, DOTNET_CLI_USE_MSBUILD_SERVER="0"), check=True, timeout=90)
        print(f"PASS SDK ApiCompat {name} {version} -> {VERSION}")


def pinned_version(archive):
    releases = {
        "d5e38d9a76017ba6de5b8582ea2e546007fe6b0b1dac45b459581c89180ef2a1": "1.1.0-preview.1",
        check_freeze.BASELINE["archiveSha256"]: check_freeze.BASELINE["reference"],
        "9d1e65625c5840be4e0728180d9d3a9fa57ac5411ff24f970bda3d996a9a6a77": "1.0.0-rc.2.local.4",
        "c8a028ffd80e998dc62083e2c127283bb7deb3682f624b496aa806900e2d5ba6": "1.0.0-rc.2.local.3",
        "7436743c0fef9674f56ba65e709f82a7e1961c4a609afb5e1a62a5b497bd6b57": "1.0.0-rc.2.local.2",
        "71cd0014758fdae3170eaa32c85a998c0ac86e5c6ec56a87662256855dc29a7f": "1.0.0-rc.2.local.1",
        "f847d215ab162219f2108995ab31510fe89fda2a1355dd19f718945474a40433": "1.0.0-rc.2",
        "7aa8b52ac00d0a2c9cb69098f86978e60ced46d53c41d7dcc08219cd74ec6f71": "1.0.0-rc.1.local.4",
        "1ec0d5bca7439f8f98baff026b0164a8103ce8bf808d7b9c0d74e177eb0357b6": "1.0.0-rc.1.local.3",
        "0883b7d88ccf9e9e4c6eab923d3e2094dfecaad76408280e699e61f3be983dac": "1.0.0-preview.3",
        "eafb0035575c61d4561a8acaac276bee99c4bab77265cf00c2391342e0316474": "1.0.0-preview.2",
        "f72927f9e88f65ad497df8b4132121c9e9e32836da6612c7f61a7f3d84025eb4": "1.0.0-preview.1",
        "ad40422d8c413329d4d592867ce8983afa4dadce29f912b302540f59958c29bb": "0.20.1",
        DIGEST: BASELINE,
        "9349718528ddd0704acd9720452e883e9f86d9920b31aa58073b8d9a836219c7": "0.20.0",
    }
    version = releases.get(sha256(archive.read_bytes()).hexdigest())
    require(version is not None, "Expected a pinned release from 0.19.0 through RC3")
    return version


def plan_schema(version):
    return 18 if version in (check_freeze.BASELINE["reference"], "1.1.0-preview.1") else 17


def check_rc3_api(previous, current):
    # Preserve every declaration and enum value in order, apart from the plan writer's format.
    previous = previous.replace("public const int CurrentSchema = 17", "public const int CurrentSchema = 18")
    lines = current.splitlines()
    changes = SequenceMatcher(None, previous.splitlines(), lines, autojunk=False)
    additions = []
    for action, i, j, k, end in changes.get_opcodes():
        require(action in ("equal", "insert"), f"Old signature changed at API lines {i+1}..{j}")
        if action == "insert":
            additions.append((i, lines[k:end]))
    digest = sha256(json.dumps(additions).encode()).hexdigest()
    require(digest == "9695a063f56336d02df41dcc62b05de76e144c91b0767fdc59c38b942b2288d2",
            f"Review RC3 additive API delta {digest}: {additions}")


def check_schema(name, previous, current):
    if name in ("plan", "audit"):
        old = previous["properties"]
        new = current["properties"]
        new["Selections"]["items"]["properties"].pop("PrimaryHandler")
        if name == "plan":
            require(old["SchemaVersion"]["const"] == 17 and new["SchemaVersion"]["const"] == 18, "Plan version")
            new["SchemaVersion"]["const"] = 17
            fields = new["Hooks"]["items"]["properties"]
            assignment = fields["Assignments"]["items"]
        else:
            fields = new["Sites"]["items"]["properties"]["Chain"]["items"]["properties"]
            assignment = fields["Assignment"]
        enum = fields["Point"]["enum"]
        require(enum[-2:] == ["WrapWithCondition", "ModifyReceiver"], "Unexpected hook kinds")
        del enum[-2:]
        for key in ("LocalSymbol", "Shares"):
            fields.pop(key)
        for key in ("Symbol", "Writable"):
            fields["CapturedLocals"]["items"]["properties"].pop(key)
        assignment["properties"].pop("Through")
    # Old required fields, nesting, constraints and all other schemas stay byte-for-value equivalent.
    require(previous == current, f"Review JSON contract change in {name}")


def replay(work, options):
    version = pinned_version(options.previous)
    print(f"Checking {version} binaries with the candidate CLI")
    with ZipFile(options.previous) as bundle:
        bundle.extractall(work)
    old = work / f"Astra.Mixin-{version}"
    if options.packages:
        compare_packages(work, old, version, options.bundle)
    previous = old / "cli/Astra.Mixin.Cli.dll"
    current = (ROOT / "cli" if options.bundle else ROOT / "src/Astra.Mixin.Cli/bin/Release/net11.0") / previous.name

    def command(cli, *args, status=0):
        result = subprocess.run(["dotnet", cli, *args], cwd=work, capture_output=True, text=True,
                                encoding="utf-8", timeout=120)
        require(result.returncode == status, f"{args} -> {result.returncode} {result.stdout} {result.stderr}")
        return result.stdout.strip()

    if version in (check_freeze.BASELINE["reference"], "1.1.0-preview.1"):
        check_freeze.verify(old, previous)
        check_freeze.verify(ROOT, current)
    else:
        legacy_contracts(old, version, previous, current, command)
    replay_plugins(work, old, version, previous, current, command)
    if version == "1.1.0-preview.1":
        replay_expression(work, old, previous, current, command, options.bundle)


def replay_expression(work, old, previous, current, command, bundle):
    """Compile once with the previous author kit. Upgrade the loader and then roll back."""
    game = old / "demo/farmstand/FarmStand.dll"
    project = work / "Discount"
    command(previous, "new", "farm.half", "--game", game, "--target", "Stand::Quote",
            "--expression", "price * units", "--out", project)
    path = project / "Mixin.cs"
    source = path.read_text(encoding="utf8").replace("return current;", 'return item == "apple" ? current / 2 : current;')
    path.write_text(source, encoding="utf8")
    command("build", project, "-c", "Release", "--disable-build-servers", "-m:1",
            "--source", old / "packages", "--packages", work / "cache")
    release = Path("bin/Release/net11.0")
    mod = project / release / "AstraPlugin.farm.half.dll"
    saved = work / "discount.json"
    command(previous, "plan", game, "--mod", mod, "--out", saved)
    originals = {p: sha256(p.read_bytes()).digest() for p in (game, mod, saved)}
    for cli in (previous, current, previous):
        require(command(cli, "run", game, "--mod", mod, "--baseline", saved) ==
                "apple=210 pear=360 affordable=True", "1.1 expression or rollback drift")
    require(all(sha256(p.read_bytes()).digest() == digest for p, digest in originals.items()), "Changed a 1.1 input")
    folder = ROOT / "demo/farmstand" if bundle else ROOT / "samples/FarmStand" / release
    mods = folder / "mods" if bundle else ROOT / "samples/FarmStandMods/Ledger" / release
    blocked = json.loads(command(previous, "audit", folder / "FarmStand.dll", "--mod",
                                 mods / "FarmStand.Ledger.dll", "--json", status=2))
    require(blocked["Status"] == "Blocked" and any(f["Code"] == "AM151" and "Astra.Mixin" in f["Message"]
            for f in blocked["Findings"]), "old loader accepted a newer member contract")
    print("PASS 1.1 expression plugin and plan across upgrade and rollback, older loader rejects 1.2 with AM151")


def legacy_contracts(old, version, previous, current, command):
    def api(root):
        text = (root / "docs/PublicAPI.md").read_text(encoding="utf-8")
        return text[text.index("## Astra.Mixin"):]

    # All old signatures must still match. Permit only the reviewed Local.4 additions.
    expected = api(old)
    rc2 = version.startswith("1.0.0-rc.2")
    if not rc2 and version != "1.0.0-rc.1.local.4":
        for attr in ("AlsoAt", "Inject"):
            start = expected.index(f"public sealed class Astra.Mixin.{attr}Attribute :")
            pos = expected.index("    public object? Constant", start)
            expected = expected[:pos] + "    public int AtOrdinal { get; init; }\n" + expected[pos:]
        pos = expected.index("[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]\npublic sealed class Astra.Mixin.OverwriteAttribute")
        expected = expected[:pos] + """[AttributeUsage(Class, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.OptionalMixinAttribute : System.Attribute
    public Astra.Mixin.MixinSide Side { get; init; }
    public OptionalMixinAttribute(string assembly, string typeName)
    public int Priority { get; init; }
    public string Assembly { get; }
    public string TypeName { get; }
    public string? Id { get; init; }

""" + expected[pos:]
    # RC2 adds two filter properties on each of these selectors and nothing else.
    if not rc2:
        for attr in ("AlsoAt", "Inject", "CallSite"):
            start = expected.index(f"class Astra.Mixin.{attr}Attribute :")
            end = expected.index("\n\n", start)
            pos = expected.index("    public string Callee" if attr == "CallSite" else "    public object? Constant", start)
            expected = (expected[:pos] + "    public int StringArgIndex { get; init; }\n" +
                        expected[pos:end] + "\n    public string? StringArg { get; init; }" + expected[end:])
    check_rc3_api(expected, check_freeze.rc3_api(api(ROOT), VERSION))
    def catalogue(cli):
        rows = json.loads(command(cli, "explain", "--json"))
        for row in rows:
            if row["Code"] in ("ASA004", "ASA005", "ASA006", "ASA018", "ASA030", "ASG007"):
                require(row.pop("Advice").strip(), "Missing compiler advice")
        return {r["Code"]: r for r in rows}
    before, after = catalogue(previous), catalogue(current)
    require(after.keys() - before.keys() == {"ASA041", "ASA042", "ASA043", "ASA044", "ASG008", "ASB001"} |
            check_freeze.COMPILER_ADDITIONS.keys(),
            "Unexpected compiler diagnostics")
    before["ASA005"]["WeaverCodes"].append("AM261")
    require(before["ASA018"]["WeaverCodes"] == ["AM210", "AM212"], "Old capture associations")
    before["ASA018"]["WeaverCodes"] = ["AM210", "AM211", "AM212", "AM213", "AM283"]
    require(after["ASA018"]["EditorFix"], "Missing capture fix")
    before["ASA018"]["EditorFix"] = after["ASA018"]["EditorFix"]
    require(all(after.get(k) == v for k, v in before.items()), "Diagnostic catalogue changed")
    print("PASS retained published signatures and all compiler diagnostic IDs and associations")
    if rc2 or version in ("1.0.0-preview.3", "1.0.0-rc.1.local.3", "1.0.0-rc.1.local.4"):
        # Preserve machine-readable contracts without freezing localized advice.
        for name in ("profile", "manifest", "mapping", "refmap", "plan", "audit", "resolve"):
            check_schema(name, json.loads(command(previous, "schema", name)),
                         check_freeze.rc3_schema(name, json.loads(command(current, "schema", name)), VERSION))
        def weaver_codes(cli):
            return sorted(row["Code"] for row in json.loads(command(cli, "explain", "--weaver", "--json")))
        added = ["AM215", "AM216", "AM217", "AM218", "AM219", "AM283", *check_freeze.WEAVER_ADDITIONS]
        if version not in ("1.0.0-rc.2.local.3", "1.0.0-rc.2.local.4"):
            added.append("AM187")
        require(sorted(weaver_codes(previous) + added) == weaver_codes(current), "Weaver diagnostic codes changed")
        print(f"PASS seven JSON contracts and weaver diagnostic IDs against {version}")


def replay_plugins(work, old, version, previous, current, command):
    for name, folder, expected, failure in [
        ("Workshop", "", "total=13 label=A fee=3", None),
        ("Generic", "app", "boxes=8,red tags=A!,7,A cost=8,10 units=6", "AM332"),
        ("Twin", "app", "north=10 south=19", "AM196")
    ]:
        demo = old / "demo" / name.lower()
        host = demo / folder / (name + ".App.dll")
        plugin = demo / "mods" / (name + ".Rules.dll")
        inputs = (host, "--mod", plugin)
        hashes = [sha256(path.read_bytes()).digest() for path in (host, plugin)]
        path = work / (name + ".json")
        before = command(previous, "plan", *inputs, "--json")
        path.write_text(before, encoding="utf-8")
        prior = json.loads(before)
        after = json.loads(command(current, "plan", *inputs, "--json"))
        # The emitted host may reference a newer contract. Everything else, including
        # hook order, candidates, original offsets and digests, must still agree.
        for plan, schema in ((prior, plan_schema(version)), (after, check_freeze.PLAN)):
            require(plan.pop("SchemaVersion") == schema and len(plan.pop("OutputSha256")) == 64, "Missing plan fields")
        require(prior == after, f"{name} plan drift")
        ready = json.loads(command(current, "audit", *inputs, "--baseline", path, "--json"))
        require(ready["Status"] == "Ready" and not ready["Findings"], f"{name} review drift")
        require(command(previous, "run", *inputs) == command(current, "run", *inputs, "--baseline", path) == expected,
                f"{name} result drift")
        if failure:
            args = ("audit", demo / "broken" / host.name, "--mod", plugin, "--json")
            findings = [json.loads(command(cli, *args, status=2))["Findings"] for cli in (previous, current)]
            require(findings[0] == findings[1] and any(f["Code"] == failure for f in findings[1]),
                    f"{name} lost diagnostic details")
        require(hashes == [sha256(p.read_bytes()).digest() for p in (host, plugin)], "Old input modified")
        print(f"PASS original {name} binary, saved plan, audit, result" + (f" and {failure}" if failure else ""))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("previous", type=Path, help="pinned release from 0.19.0 through 1.1.0-preview.1")
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--packages", action="store_true", help="also run SDK ApiCompat on the actual three library packages")
    with tempfile.TemporaryDirectory(prefix="astra-replay-") as temp:
        replay(Path(temp), parser.parse_args())
