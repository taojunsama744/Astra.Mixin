"""Exercise two independent wrappers, value transforms and standalone execution."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def check(bundle, configuration, folder):
    output = Path("bin") / configuration / "net11.0"
    example = ROOT / "samples/Parcel"
    cli = (ROOT / ("cli" if bundle else Path("src/Astra.Mixin.Cli") / output)) / "Astra.Mixin.Cli.dll"

    def component(name):
        source = example / name / output
        if bundle:
            source = ROOT / "demo/parcel"
            if name != "Desk":
                source /= "mods"
        return source / f"Parcel.{name}.dll"

    def run(*args):
        result = subprocess.run(["dotnet", *args], cwd=folder, capture_output=True, encoding="utf-8", timeout=60)
        if result.returncode:
            raise RuntimeError(result.stdout + result.stderr)
        return result.stdout.strip()

    def require(condition, detail):
        if not condition:
            raise RuntimeError(detail)

    host, outer, inner = map(component, ("Desk", "Member", "Allowance"))
    original = {p: sha256(p.read_bytes()).hexdigest().upper() for p in (host, outer, inner)}
    mods = ("--mod", inner, "--mod", outer)
    reverse = ("--mod", outer, "--mod", inner)
    plan = json.loads(run(cli, "plan", host, *mods, "--json"))
    require(plan == json.loads(run(cli, "plan", host, *reverse, "--json")), "Reordered plan changed")
    hooks = plan["Hooks"]
    require(len(hooks) == 4, hooks)
    local, first, second, transform = hooks
    require(local["Point"] == "ModifyVariable" and local["LocalAccess"] == "Store" and
            local["LocalIndex"] == 0 and local["Sites"] == 1, local)
    require([h["Id"] for h in (first, second)] == ["parcel.member", "parcel.allowance"], hooks)
    require(first["Point"] == second["Point"] == "WrapOperation" and
            transform["Point"] == "ModifyExpressionValue", hooks)
    require(first["Offsets"] == second["Offsets"] == transform["Offsets"] and
            first["Offsets"][0] < local["Offsets"][0] and "::Charge(" in first["Members"][0], hooks)
    require("Store V_0" in run(cli, "plan", host, *mods), "Missing local in the text plan")
    print("PASS Parcel plan, two wrapper priorities, value transform and local store")

    require(run(host) == "kg=4 amount=20 charges=1 quotes=1", "Wrong baseline")
    for mod in (outer, inner):
        require(run(cli, "run", host, "--mod", mod).endswith("kg=4 amount=17 charges=1 quotes=1"),
                f"Incorrect isolated result for {mod}")
    out = folder / "parcel export"
    run(cli, "weave", host, *reverse, "--out", out)
    require(plan == json.loads((out / "astra-plan.json").read_text(encoding="utf-8")), "Export plan drift")
    require(plan["OutputSha256"] == sha256((out / host.name).read_bytes()).hexdigest().upper(), "Export hash")
    for kg, price in [(0, 0), (1, 0), (4, 14), (10, 30)]:
        trace = ["member.in", "allowance.in", "allowance.out", "member.out"] if kg else ["member.free"]
        trace.append(f"kg={kg} amount={price} charges={int(kg != 0)} quotes=1")
        require(run(cli, "run", host, *mods, "--", str(kg)).splitlines() == trace, f"Runtime {kg}")
        require(run(out / host.name, str(kg)).splitlines() == trace, f"Export {kg}")
    require(all(sha256(p.read_bytes()).hexdigest().upper() == digest for p, digest in original.items()),
            "Input changed")
    print("PASS Parcel standalone mods, nesting, short circuit, fee and cap at 0, 1, 4 and 10 kg")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--configuration", choices=("Release", "Debug"), default="Release")
    options = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="astra-parcel-") as work:
        check(options.bundle, options.configuration, Path(work))
