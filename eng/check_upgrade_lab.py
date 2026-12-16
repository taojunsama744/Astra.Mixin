"""Exercise a package-only host integration, with optional binary replay from a pinned release."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from zipfile import ZipFile

from check_freeze import PLAN
from check_previous import pinned_version, plan_schema
from check_pulse import ROOT, VERSION, require

OUTPUT = Path("bin/Release/net11.0")
LIBS = ("Astra.Mixin", "Astra.Mixin.Weaver", "Astra.Mixin.Runtime")


def digest(file):
    return sha256(file.read_bytes()).hexdigest()


def check(work, options):
    cli = (ROOT / "cli" if options.bundle else ROOT / "src/Astra.Mixin.Cli" / OUTPUT) / "Astra.Mixin.Cli.dll"
    packages = ROOT / ("packages" if options.bundle else "artifacts/packages")
    source = ROOT / "samples/UpgradeLab"
    project = work / "外部项目 Lab"
    shutil.copytree(source, project, ignore=shutil.ignore_patterns("bin", "obj", "packages"))
    shutil.copy2(ROOT / "global.json", project)
    env = dict(os.environ, DOTNET_CLI_HOME=str(work / "home"), NUGET_PACKAGES=str(work / "cache"),
               DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1",
               UseSharedCompilation="false", MSBUILDDISABLENODEREUSE="1")
    feed = project / "packages"
    feed.mkdir()
    cache = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
    cecil = "mono.cecil.0.11.6.nupkg"
    shutil.copy2((packages if options.bundle else cache / "mono.cecil/0.11.6") / cecil, feed)
    for lib in LIBS:
        shutil.copy2(packages / f"{lib}.{VERSION}.nupkg", feed)

    def run(*args, code=0):
        result = subprocess.run(["dotnet", *args], cwd=project, env=env, capture_output=True,
                                encoding="utf-8", timeout=240)
        require(result.returncode == code, f"{args} exited {result.returncode}\n{result.stdout[-1800:]}\n{result.stderr[-900:]}")
        return result.stdout.strip()

    def build(target, version):
        run("build", target, "-c", "Release", "-m:1", "--disable-build-servers", "-v:q", f"-p:AstraVersion={version}")

    version, first_cli = VERSION, cli
    if options.previous:
        version = pinned_version(options.previous)
        require(version != VERSION, "Specify a different pinned release for binary replay")
        with ZipFile(options.previous) as archive:
            archive.extractall(work)
        old = work / f"Astra.Mixin-{version}"
        first_cli = old / "cli/Astra.Mixin.Cli.dll"
        for lib in LIBS:
            shutil.copy2(old / "packages" / f"{lib}.{version}.nupkg", feed)
    require(run(first_cli, "--version") == version and run(cli, "--version") == VERSION, "CLI version mismatch")
    build("UpgradeLab.slnx", version)
    plugin = project / "Plugin" / OUTPUT / "Delivery.Rebate.dll"
    runner = project / "Runner" / OUTPUT / "Delivery.Runner.dll"
    hosts = {folder: project / folder / OUTPUT / "Delivery.Core.dll" for folder in ("Stable", "Changed", "Renamed")}
    saved = work / "approved.json"
    run(first_cli, "plan", hosts["Stable"], "--mod", plugin, "--out", saved)
    inputs = {p: digest(p) for p in [*hosts.values(), plugin, runner, saved]}
    schema = plan_schema(version) if options.previous else PLAN
    require(json.loads(saved.read_text(encoding="utf-8"))["SchemaVersion"] == schema, "Unexpected plan format")

    def verify_resolution(target):
        for lib in LIBS:
            with ZipFile(feed / f"{lib}.{target}.nupkg") as package:
                require((runner.parent / (lib + ".dll")).read_bytes() == package.read(f"lib/net11.0/{lib}.dll"),
                        f"Runner resolved unexpected {lib} for {target}")

    verify_resolution(version)
    original = run(runner, saved)
    require(len(original.splitlines()) == 5 and "PASS Rollback" in original, original)
    if options.previous:
        # Obtain a fresh dependency layout and deps.json for the new packages.
        # Restore the original launcher bytes. Neither the plugin nor hosts are rebuilt.
        old_runner = runner.read_bytes()
        build("Runner/Runner.csproj", VERSION)
        verify_resolution(VERSION)
        runner.write_bytes(old_runner)
        require(run(runner, saved) == original, "Precompiled launcher results changed under new runtime")
        print(f"PASS {version} -> {VERSION} precompiled launcher, plugin, library hosts and original plan")
    print(original)

    for name, code, status in (("Stable", 0, "Ready"), ("Changed", 3, "Review"), ("Renamed", 2, "Blocked")):
        args = (hosts[name], "--mod", plugin, "--baseline", saved)
        report = json.loads(run(cli, "audit", *args, "--json", code=code))
        require(report["Status"] == status and report["ComparedToBaseline"] == (name != "Renamed"), report)
        output = work / f"export-{name}"
        proof = ("--verify-il", options.verifier.resolve()) if options.verifier else ()
        result = run(cli, "weave", *args, "--out", output, *proof, code=code)
        if code:
            require(not output.exists() and not list(work.glob(output.name + ".stage-*")), "partial output")
        else:
            require((output / "Delivery.Core.dll").is_file(), "library export missing")
            if proof:
                require(all(file in result for file in ("Delivery.Core.dll", "Delivery.Rebate.dll", "Astra.Mixin.dll")),
                        "incomplete IL verification")
    require(all(digest(p) == h for p, h in inputs.items()), "Changed an original input, plan or launcher")
    print("PASS CLI statuses agree, no blocked exports, identical original binaries and plan")
    return {"compiledWith": version, "executedWith": VERSION, "schema": schema,
            "originalInputs": {str(p.relative_to(work).as_posix()): h for p, h in inputs.items()},
            "application": original.splitlines(), "auditExitCodes": {"Ready": 0, "Review": 3, "Blocked": 2},
            "verifiedExport": bool(options.verifier)}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--previous", type=Path, help="optional pinned earlier ZIP for binary replay")
    parser.add_argument("--verifier", type=Path)
    parser.add_argument("--report", type=Path, help="write a new JSON result")
    opts = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="astra-embed-") as directory:
        result = check(Path(directory).resolve(), opts)
    if opts.report:
        with opts.report.open("x", encoding="utf-8") as stream:
            json.dump(result, stream, indent=2, ensure_ascii=False)
            stream.write("\n")
