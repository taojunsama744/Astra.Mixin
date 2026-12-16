"""Compare offline schemas to the reviewed documents and validate real files (requires Python jsonschema 4)."""
import argparse
from copy import deepcopy
import json
import shutil
from pathlib import Path
import subprocess
import tempfile
from xml.etree import ElementTree

from jsonschema import Draft202012Validator

from check_freeze import PLAN
from check_pulse import ROOT, VERSION, require

RELEASE = Path("bin/Release/net11.0")
SCHEMAS = ("profile", "manifest", "mapping", "refmap", "plan", "audit", "resolve")


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def check(work, bundle):
    cli = (ROOT / "cli" if bundle else ROOT / "src/Astra.Mixin.Cli" / RELEASE) / "Astra.Mixin.Cli.dll"

    def command(*args, code=0):
        result = subprocess.run(["dotnet", cli, *args], cwd=work, capture_output=True, text=True,
                                encoding="utf-8", timeout=120)
        require(result.returncode == code, f"{args} -> {result.returncode} {result.stderr} {result.stdout[:600]}")
        return result.stdout.strip()

    def sample(project, filename, folder=""):
        return (ROOT / "demo" / folder if bundle else ROOT / "samples" / project / RELEASE) / filename

    details = json.loads(command("--version", "--json"))
    assembly = ElementTree.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/AstraContractVersion")
    require(details["ContractVersion"] == assembly and details["Version"] == command("--version") == VERSION and
            details["PlanSchema"] == PLAN and details["Runtime"].startswith("11."), "wrong contract identity")
    validators = {}
    for name in SCHEMAS:
        expected = read(ROOT / "docs/schemas" / f"{name}.schema.json")
        actual = json.loads(command("schema", name))
        require(actual == expected, f"Review JSON contract drift in {name}.schema.json")
        Draft202012Validator.check_schema(actual)
        validators[name] = Draft202012Validator(actual)
    target = work / "插件 说明.json"
    command("schema", "manifest", "--out", target)
    before = target.read_bytes()
    command("schema", "profile", "--out", target, code=1)
    require(target.read_bytes() == before and read(target) == validators["manifest"].schema, "schema output clobbered")
    command("schema", "unknown", "--out", "oops.json", code=1)
    require(not (work / "oops.json").exists(), "unknown schema left a file")
    print("PASS version, seven reviewed Draft 2020-12 schemas, offline export and safe file creation")

    def invalid(name, value):
        require(not validators[name].is_valid(value), f"{name} accepted {str(value)[:180]}")

    for name in ("standard", "lite"):
        profile = ROOT / "samples/Pulse/Profiles" / f"{name}.json"
        doc = read(profile)
        validators["profile"].validate(doc)
        for relative in doc["plugins"]:
            manifest = read(profile.parent / relative)
            validators["manifest"].validate(manifest)
        resolved = json.loads(command("resolve", profile, "--json"))
        validators["resolve"].validate(resolved)
    # All files are valid in isolation. Cross-file errors must still produce a valid audit report.
    market = ROOT / "samples/Market/Profiles"
    for config in ("ready.json", "conflict.json", "graph.json"):
        item = read(market / config)
        validators["profile"].validate(item)
        for file in item["plugins"]:
            validators["manifest"].validate(read(market / file))
    blocked = json.loads(command("audit", work / "missing.dll", "--profile", market / "graph.json", "--json", code=2))
    validators["audit"].validate(blocked)
    require({f["Code"] for f in blocked["Findings"]} == {"AM242", "AM243", "AM244"}, "incomplete audit")
    print("PASS individually valid Market manifests and blocked multi-error profile")
    invalid("manifest", dict(manifest, id="Invalid"))
    invalid("manifest", dict(manifest, version="1.0.0-rc.1"))
    invalid("manifest", dict(manifest, mixins=[]))
    invalid("manifest", dict(manifest, assembly="../bad.dll"))
    invalid("profile", dict(doc, plugins=["../outside.json"]))
    invalid("profile", dict(doc, schema=2))
    invalid("resolve", {k: v for k, v in resolved.items() if k != "LoadOrder"})
    for bad in (dict(doc, plguins=[]), dict(doc, features=["BAD"]), dict(doc, features=["one", "one"])):
        invalid("profile", bad)
        path = work / "bad.json"
        # Invalid feature IDs are checked after the listed manifests have been read.
        path.write_text(json.dumps(dict(bad, plugins=[])), encoding="utf-8")
        command("resolve", path, code=2)
    print("PASS Pulse profiles, manifests, resolve reports and invalid plugin declarations")

    source = next((ROOT / "samples/Station/Promo").glob("*.astra-map.json"))
    mapping = read(source)
    plugin = sample("Station/Promo", "Station.Promo.dll", "station/mods")
    refmap = json.loads(command("refmap", plugin, "--environment", "ship"))
    validators["mapping"].validate(mapping)
    validators["refmap"].validate(refmap)
    invalid("refmap", mapping)
    invalid("mapping", refmap)
    mapped = sample("Station/Ship", "Station.App.dll", "station/ship")
    mapped_plan = json.loads(command("plan", mapped, "--mod", plugin, "--environment", "ship", "--json"))
    validators["plan"].validate(mapped_plan)
    print("PASS separate source and deployment mappings and the mapped Station plan")

    configs = work / "profile"
    shutil.copytree(ROOT / "samples/Pulse/Profiles", configs)
    for part in ("Guard", "Scale", "Stats", "Tariff", "Fixed"):
        shutil.copy2(sample("Pulse/" + part, f"Pulse.{part}.dll", "pulse/profile"), configs)
    for scenario in [
        (sample("Pulse/App", "Pulse.App.dll", "pulse"), "--profile", configs / "standard.json"),
        (sample("Generic/App", "Generic.App.dll", "generic/app"), "--mod",
         sample("Generic/Rules", "Generic.Rules.dll", "generic/mods")),
        (sample("FarmStand", "FarmStand.dll", "farmstand"), "--mod",
         sample("FarmStandMods/Ledger", "FarmStand.Ledger.dll", "farmstand/mods"), "--mod",
         sample("FarmStandMods/Receipt", "FarmStand.Receipt.dll", "farmstand/mods")),
        (sample("Beacon/App", "Beacon.App.dll", "beacon"), "--mod", sample("Beacon/Rules", "Beacon.Rules.dll", "beacon/mods"),
         "--side", "client", "--service", str(sample("Beacon/Policy", "Beacon.Policy.dll", "beacon/policy")) + "::Beacon.DisplayService")
    ]:
        for kind in ("plan", "audit"):
            validators[kind].validate(json.loads(command(kind, *scenario, "--json")))
    print("PASS full profile, closed generics, merged properties/events and custom service plans and audits")

    shop = sample("Shop", "Shop.dll")
    discount = sample("Discount", "Discount.dll", "mods")
    shipping = sample("Shipping", "Shipping.dll", "mods")
    args = (shop, "--mod", discount, "--mod", shipping)
    plan = json.loads(command("plan", *args, "--json"))
    validators["plan"].validate(plan)
    invalid("plan", dict(plan, SchemaVersion=16))
    invalid("plan", dict(plan, NewRequiredField=True))
    invalid("plan", {k: v for k, v in plan.items() if k != "Profile"})
    path = work / "saved.json"
    path.write_text(json.dumps(plan), encoding="utf-8")

    def audit(expected, inputs, code):
        review = json.loads(command("audit", *inputs, "--baseline", path, "--json", code=code))
        validators["audit"].validate(review)
        require(review["Status"] == expected, f"expected {expected}")
        invalid("audit", {k: v for k, v in review.items() if k != "Status"})
        return review

    audit("Ready", args, 0)
    audit("Review", (shop, "--mod", discount), 3)
    for kind in ["Head, Head", "Head,", 0, None]:
        wrong = deepcopy(plan)
        wrong["Hooks"][0]["Point"] = kind
        invalid("plan", wrong)
        path.write_text(json.dumps(wrong), encoding="utf-8")
        finding = audit("Blocked", args, 2)["Findings"][0]
        require(finding["Code"] == "AM160" and "$.Hooks[0].Point" in finding["Message"], "missing plan location")
    print("PASS plan fields, malformed points and actual Ready, Review and Blocked audit reports")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true", help="check an extracted release")
    with tempfile.TemporaryDirectory(prefix="astra-schema-") as temp:
        check(Path(temp), parser.parse_args().bundle)
