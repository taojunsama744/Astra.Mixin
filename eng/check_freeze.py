"""Compare the 1.0 contract against its reviewed RC3 baseline. Never rewrite the baseline."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import re
import subprocess
from xml.etree import ElementTree


BASELINE = json.loads(Path(__file__).with_name("frozen-1.0.json").read_bytes())
SCHEMAS = ("profile", "manifest", "mapping", "refmap", "resolve", "plan", "audit")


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


def command_surface(call):
    names = re.findall(r"^  astra-mixin (\S+)", call("--help"), flags=re.MULTILINE)
    result = {}
    for name in names:
        help_text = call(name, "--help")
        usage = [line for line in help_text.splitlines() if line.startswith("astra-mixin ")]
        # Option labels use a single space before a value and padding before the description.
        options = re.findall(r"^  (--[\w-]+(?: \S+)?)", help_text, flags=re.MULTILINE)
        result[name] = fingerprint([usage, sorted(options)])
    return result


def measure(root, cli, env=None):
    def call(*args):
        return subprocess.check_output(["dotnet", cli, *args], cwd=root, env=env, encoding="utf-8", timeout=120).strip()

    info = json.loads(call("--version", "--json"))
    props = ElementTree.parse(root / "Directory.Build.props")
    if info["Version"] != props.findtext("PropertyGroup/Version") or not re.fullmatch(r"1\.0\.0(?:-[\w.-]+)?", info["Version"]):
        raise RuntimeError("CLI version differs from the 1.0 release line or build metadata")
    if info["ContractVersion"] != props.findtext("PropertyGroup/AstraContractVersion"):
        raise RuntimeError("ContractVersion differs from the selected package")
    schemas = {}
    for name in SCHEMAS:
        schema = json.loads(call("schema", name))
        if schema != json.loads((root / "docs/schemas" / (name + ".schema.json")).read_bytes()):
            raise RuntimeError(f"CLI and documented {name} schema disagree")
        schemas[name] = fingerprint(schema)
    return {
        "framework": props.findtext("PropertyGroup/TargetFramework"),
        "contract": info["ContractVersion"],
        "plan": info["PlanSchema"],
        "publicApi": public_api((root / "docs/PublicAPI.md").read_text(encoding="utf-8-sig")),
        "schemas": schemas,
        "commands": command_surface(call),
        "buildDiagnostics": diagnostics(json.loads(call("explain", "--json"))),
        "weaverDiagnostics": diagnostics(json.loads(call("explain", "--weaver", "--json"))),
    }


def verify(root, cli, env=None):
    expected = BASELINE["surface"]
    current = measure(root, cli, env)
    compare(expected, current)
    print("PASS 1.0 freeze: 3 API snapshots, 7 JSON schemas, CLI commands and diagnostic mappings", flush=True)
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
