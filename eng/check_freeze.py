"""Compare the 1.0 contract against its reviewed RC3 baseline. Never rewrite the baseline."""
import argparse
from hashlib import sha256
from copy import deepcopy
import json
from pathlib import Path
import re
import subprocess
from xml.etree import ElementTree


BASELINE = json.loads(Path(__file__).with_name("frozen-1.0.json").read_bytes())
SCHEMAS = ("profile", "manifest", "mapping", "refmap", "resolve", "plan", "audit")
CONTRACTS = {"1.0.0": BASELINE["surface"]["contract"], "1.1.0": "1.1.0.0", "1.2.0": "1.2.0.0"}
PLAN = 19
OPTIONS = {"targets": "--expressions Type::Method", "new": "--expression PATTERN"}
EXPRESSION_DIAGNOSTICS = {"ASA045": ["AM340"]}
COMPILER_ADDITIONS = {**EXPRESSION_DIAGNOSTICS, "ASA046": ["AM341"], "ASA047": ["AM342"]}
WEAVER_ADDITIONS = {code: [] for codes in COMPILER_ADDITIONS.values() for code in codes}


def release_line(version):
    line = version.split("-")[0]
    if line not in CONTRACTS or not re.fullmatch(r"\d+\.\d+\.\d+(?:-[\w.-]+)?", version):
        raise RuntimeError(f"Unreviewed release line: {version}")
    return line


def rc3_api(document, version):
    """Remove exactly the reviewed extensions. Anything else must match the original RC3 hash."""
    line = release_line(version)
    if line == "1.0.0":
        return document
    if line == "1.2.0":
        replacements = [
            ("[AttributeUsage(Method, Property, Field, Event, AllowMultiple=False, Inherited=False)]\n"
             "public sealed class Astra.Mixin.UniqueAttribute",
             "[AttributeUsage(Method, Field, AllowMultiple=False, Inherited=False)]\n"
             "public sealed class Astra.Mixin.UniqueAttribute"),
            ("    UniqueProperty = 7\n", ""), ("    UniqueEvent = 8\n", ""),
            ("    public const int CurrentSchema = 19\n", "    public const int CurrentSchema = 18\n"),
        ]
        for addition, original in replacements:
            if document.count(addition) != 1:
                raise RuntimeError(f"Missing or repeated reviewed API: {addition.strip()}")
            document = document.replace(addition, original)
    for addition in ("""[AttributeUsage(Method, AllowMultiple=False, Inherited=False)]
public sealed class Astra.Mixin.ExpressionAttribute : System.Attribute
    public ExpressionAttribute(string pattern)
    public string Pattern { get; }

""", "    public ModifyExpressionValueAttribute(string method)\n"):
        if document.count(addition) != 1:
            raise RuntimeError(f"Missing or repeated reviewed API: {addition.strip()}")
        document = document.replace(addition, "")
    return document


def rc3_schema(name, schema, version):
    if release_line(version) != "1.2.0" or name not in ("plan", "audit"):
        return schema
    original = deepcopy(schema)
    properties = original["properties"]
    kinds = properties["Members"]["items"]["properties"]["Kind"]["enum"]
    if kinds[-2:] != ["UniqueProperty", "UniqueEvent"]:
        raise RuntimeError("Expected the reviewed property and event kinds")
    del kinds[-2:]
    if name == "plan":
        if properties["SchemaVersion"]["const"] != PLAN:
            raise RuntimeError("Unexpected schema version for member plans")
        properties["SchemaVersion"]["const"] = 18
    return original


def rc3_diagnostics(rows, additions):
    for code, expected in additions.items():
        found = [r for r in rows if r["Code"] == code]
        if len(found) != 1 or found[0]["WeaverCodes"] != expected or found[0]["EditorFix"]:
            raise RuntimeError(f"Changed additional diagnostic: {code}")
    return [r for r in rows if r["Code"] not in additions]


def fingerprint(value):
    return sha256(json.dumps(value, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


def public_api(document):
    # Ignore the prose, release label and platform line endings. Preserve each signature verbatim.
    sections = re.findall(r"^## (Astra\.Mixin\S*)\n\n```text\n(.*?)^```$", document.replace("\r\n", "\n"),
                          flags=re.MULTILINE | re.DOTALL)
    if len(sections) != 3 or len(dict(sections)) != 3:
        raise RuntimeError("Expected three distinct PublicAPI.md sections")
    return {name: fingerprint(body.rstrip()) for name, body in sections}


def diagnostics(rows):
    # Prose can improve between releases. Codes, reverse lookups and available fixes are public.
    return fingerprint(sorted((r["Code"], sorted(r["WeaverCodes"]), bool(r["EditorFix"])) for r in rows))


def command_surface(call, additions=None):
    names = re.findall(r"^  astra-mixin (\S+)", call("--help"), flags=re.MULTILINE)
    result = {}
    for name in names:
        help_text = call(name, "--help")
        usage = [line for line in help_text.splitlines() if line.startswith("astra-mixin ")]
        # Option labels use a single space before a value and padding before the description.
        options = re.findall(r"^  (--[\w-]+(?: \S+)?)", help_text, flags=re.MULTILINE)
        if additions and name in additions:
            extra = additions[name]
            if options.count(extra) != 1:
                raise RuntimeError(f"Missing or repeated option: {name} {extra}")
            options.remove(extra)
        result[name] = fingerprint([usage, sorted(options)])
    return result


def measure(root, cli, env=None):
    def call(*args):
        return subprocess.check_output(["dotnet", cli, *args], cwd=root, env=env, encoding="utf-8", timeout=120).strip()

    info = json.loads(call("--version", "--json"))
    props = ElementTree.parse(root / "Directory.Build.props")
    line = release_line(info["Version"])
    if info["Version"] != props.findtext("PropertyGroup/Version"):
        raise RuntimeError("CLI version differs from build metadata")
    if info["ContractVersion"] != props.findtext("PropertyGroup/AstraContractVersion") or info["ContractVersion"] != CONTRACTS[line]:
        raise RuntimeError("ContractVersion differs from the selected package")
    schemas = {}
    for name in SCHEMAS:
        schema = json.loads(call("schema", name))
        if schema != json.loads((root / "docs/schemas" / (name + ".schema.json")).read_bytes()):
            raise RuntimeError(f"CLI and documented {name} schema disagree")
        schemas[name] = fingerprint(rc3_schema(name, schema, line))
    compiler = json.loads(call("explain", "--json"))
    weaver = json.loads(call("explain", "--weaver", "--json"))
    if line != "1.0.0":
        compiler = rc3_diagnostics(compiler, EXPRESSION_DIAGNOSTICS if line == "1.1.0" else COMPILER_ADDITIONS)
        weaver = rc3_diagnostics(weaver, {"AM340": []} if line == "1.1.0" else WEAVER_ADDITIONS)
    return {
        "framework": props.findtext("PropertyGroup/TargetFramework"),
        "contract": info["ContractVersion"],
        "plan": info["PlanSchema"],
        "publicApi": public_api(rc3_api((root / "docs/PublicAPI.md").read_text(encoding="utf-8-sig"), line)),
        "schemas": schemas,
        "commands": command_surface(call, OPTIONS if line != "1.0.0" else None),
        "buildDiagnostics": diagnostics(compiler),
        "weaverDiagnostics": diagnostics(weaver),
    }


def verify(root, cli, env=None):
    line = release_line(ElementTree.parse(root / "Directory.Build.props").findtext("PropertyGroup/Version"))
    expected = dict(BASELINE["surface"], contract=CONTRACTS[line], plan=PLAN if line == "1.2.0" else 18)
    current = measure(root, cli, env)
    compare(expected, current)
    print(f"PASS 1.0 freeze + reviewed {line} surface: 3 API snapshots, 7 JSON schemas, CLI commands and diagnostic mappings", flush=True)
    return fingerprint(current)


def compare(expected, actual, path="contract"):
    if isinstance(expected, dict) and isinstance(actual, dict):
        if expected.keys() != actual.keys():
            raise RuntimeError(f"1.0 freeze: keys changed under {path}: {sorted(expected.keys() ^ actual.keys())}")
        for key, value in expected.items():
            compare(value, actual[key], f"{path}.{key}")
    elif expected != actual:
        raise RuntimeError(f"1.0 freeze: {path} changed. Compare with RC3 before accepting a new contract.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true", help="use the CLI from an extracted distribution")
    args = parser.parse_args()
    base = Path(__file__).resolve().parents[1]
    tool = base / ("cli" if args.bundle else "src/Astra.Mixin.Cli/bin/Release/net11.0")
    verify(base, tool / "Astra.Mixin.Cli.dll")
