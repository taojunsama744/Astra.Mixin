"""Run the archived 0.1.0 Shop mods against seven hosts, using both CLI versions."""
import argparse
import hashlib
from pathlib import Path
import subprocess
import tempfile
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
CURRENT = ROOT / "src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll"
BASELINE_SHA256 = "dae22caccf6d600aab49a4ed5e7477b51ede31b1ab73787ac9d9bc3c5b8724f7"


def run(*args, code=0, contains=()):
    result = subprocess.run(["dotnet", *args], text=True, stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT, timeout=120)
    if result.returncode != code or any(text not in result.stdout for text in contains):
        raise RuntimeError(f"dotnet {args} exited {result.returncode}, expected {code}, {contains}\n{result.stdout}")


def check(archive, folder):
    if hashlib.sha256(archive.read_bytes()).hexdigest() != BASELINE_SHA256:
        raise ValueError("Expected the original Astra.Mixin-0.1.0.zip")
    with ZipFile(archive) as bundle:
        bundle.extractall(folder)
    base = folder / "Astra.Mixin-0.1.0"
    old = base / "cli/Astra.Mixin.Cli.dll"
    mods = base / "demo/mods"
    shop = (base / "samples/Shop/Program.cs").read_text(encoding="utf-8")
    cases = [
        ("original", shop, "18.00", None),
        ("price", shop.replace("5m;", "6m;"), "21.20", None),
        ("version", shop, "18.00", None),
        ("overload", shop.replace("public decimal Quote(int",
                                  "public decimal Quote() => 0m; public decimal Quote(int"), "AM120", None),
        ("rename", shop.replace("Quote(", "Cost("), "AM120", None),
        ("field", shop.replace("Calls { get; private set; }", "Calls;"), "AM140", "MissingMethodException"),
        ("internal", shop.replace("public int Calls", "internal int Calls"), "AM141", "MethodAccessException"),
    ]
    for name, source, expected, previous_error in cases:
        host = folder / name
        host.mkdir()
        version = "2.0.0.0" if name == "version" else "0.1.0.0"
        (host / "Program.cs").write_text(source, encoding="utf-8")
        (host / "Shop.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <AssemblyVersion>{version}</AssemblyVersion>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>""", encoding="utf-8")
        run("build", host, "-c", "Release", "--source", base / "packages", "--disable-build-servers", "-m:1")
        target = host / "bin/Release/net11.0/Shop.dll"
        before = target.read_bytes()
        inputs = (target, "--mods", mods)
        if previous_error:
            run(old, "plan", *inputs)
            run(old, "run", *inputs, code=1, contains=(previous_error, "get_Calls"))
            diagnostic = (expected, "shop.shipping", "get_Calls")
            run(CURRENT, "plan", *inputs, code=2, contains=diagnostic)
            run(CURRENT, "weave", *inputs, "--out", host / "output", code=2, contains=diagnostic)
            if (host / "output").exists():
                raise RuntimeError("Failed upgrade wrote an output folder")
        else:
            for cli in (old, CURRENT):
                if expected == "AM120":
                    run(cli, "plan", *inputs, code=2, contains=(expected, "Quote"))
                else:
                    run(cli, "plan", *inputs, contains=("2 mods, 3 hooks",))
                    run(cli, "run", *inputs, contains=(f"quantity=4 total={expected} calls=1",))
        if target.read_bytes() != before:
            raise RuntimeError("Input host modified")
        print(f"PASS {name} -> {expected}", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path, help="original Astra.Mixin-0.1.0.zip")
    with tempfile.TemporaryDirectory(prefix="astra-upgrade-") as tmp:
        check(parser.parse_args().archive, Path(tmp))
