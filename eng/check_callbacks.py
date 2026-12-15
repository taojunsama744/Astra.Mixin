"""Compare the same 0/1/10/50/100 plugin workload with both callback contracts."""
import argparse
import json
from pathlib import Path
import subprocess
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]
VERSION = ElementTree.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/Version")
TESTS = ROOT / "tests/Astra.Mixin.Tests/bin/Release/net11.0/Astra.Mixin.Tests.dll"


def check(options):
    outputs = {}
    for kind in ("CallbackInfo", "CallbackRef"):
        cmd = ["dotnet", TESTS, "--stress-bench"]
        if options.wrap:
            cmd.append("--wrap")
        if kind == "CallbackRef":
            cmd.append("--ref")
        data = subprocess.check_output(cmd, cwd=ROOT, text=True, encoding="utf-8", timeout=240)
        report = json.loads(data)
        if report["callback"] != kind or report["wrap"] != options.wrap or report["version"].partition("+")[0] != VERSION:
            raise RuntimeError("Rebuild Release before measuring")
        outputs[kind] = report
    left, right = outputs.values()
    if any(left[k] != right[k] for k in ("runtime", "rid", "processors", "samples", "calls")):
        raise RuntimeError("Mismatched measurement environment")
    print("mods | CallbackInfo ns / B | CallbackRef ns / B")
    if any([s["mods"] for s in report["scenarios"]] != [0, 1, 10, 50, 100] for report in outputs.values()):
        raise RuntimeError("Incomplete load matrix")
    for a, b in zip(left["scenarios"], right["scenarios"]):
        count, info, ref = a["mods"], a["mixed"], b["mixed"]
        print(f"{count:4} | {info['ns']:9.2f} / {info['bytes']:4} | {ref['ns']:9.2f} / {ref['bytes']:4}")
        if ref["bytes"] != 0:
            raise RuntimeError(f"Unexpected warmed CallbackRef allocation at {count} mods")
    if options.reports:
        options.reports.mkdir(parents=True, exist_ok=True)
        for kind, report in outputs.items():
            suffix = "-Wrap" if options.wrap else ""
            path = options.reports / f"Stress-v{VERSION}-{kind}{suffix}.json"
            with path.open("x", encoding="utf-8", newline="\n") as stream:
                stream.write(json.dumps(report, indent=2) + "\n")
    print("PASS both callback modes, ordered execution, checksums, deterministic plans and warm allocations")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reports", type=Path)
    parser.add_argument("--wrap", action="store_true", help="also wrap each operation")
    check(parser.parse_args())
