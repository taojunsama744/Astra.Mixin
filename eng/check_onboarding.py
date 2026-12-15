"""Check CLI help, error recovery and a first offline plugin using isolated temporary directories."""
import argparse
import json
import os
from pathlib import Path
import re
import shlex
import shutil
import subprocess
import tempfile
from xml.etree import ElementTree

from build_dependencies import composition_package
from check_pulse import ROOT, VERSION, require

RELEASE = Path("bin/Release/net11.0")
DLL = "Astra.Mixin.Cli.dll"


def check(work, options):
    env = dict(os.environ, DOTNET_CLI_HOME=str(work / "home"), NUGET_PACKAGES=str(work / "cache"),
               DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1",
               DOTNET_CLI_USE_MSBUILD_SERVER="0", UseSharedCompilation="false")

    def run(*args, cwd=work, status=0):
        proc = subprocess.run(["dotnet", *args], cwd=cwd, capture_output=True, text=True, encoding="utf-8",
                              env=env, timeout=180)
        require(proc.returncode == status, f"{args} -> {proc.returncode}\n{proc.stdout[-2500:]}\n{proc.stderr[-1500:]}")
        return proc

    source = ROOT / "src/Astra.Mixin.Cli" / RELEASE
    cli = (ROOT / "cli" if options.bundle else source) / DLL
    shop = ROOT / ("demo/Shop.dll" if options.bundle else "samples/Shop/bin/Release/net11.0/Shop.dll")
    require(shop.is_file() and cli.is_file(), "Build Release and pack first")
    require(run(cli, "--version").stdout.strip() == VERSION, "CLI version mismatch")
    for name in ("new", "targets", "resolve", "plan", "audit", "run", "weave", "refmap", "locals", "explain", "schema"):
        help_text = run(cli, name, "--help").stdout
        require(f"astra-mixin {name} " in help_text and "Example" in help_text and
                run(cli, "help", name).stdout == help_text, f"{name} help mismatch")
    require("--mod " in run(cli, "plan", "absent.dll", "-h").stdout, "help tried to read the host")
    print("PASS command help for all 11 commands without file access")

    mistakes = work / "mistakes"
    mistakes.mkdir()
    for args, expected in [
        (["weave", shop, "--out", "--json"], "--out"),
        (["weave", shop, "--out", "--verify-il", "missing"], "--out"),
        (["audit", shop, "--html", "--json"], "--html"),
        (["refmap", shop, "--out", "--environment", "qa"], "--out"),
        (["new", "team.fail", "--out", "--unknown"], "--out"),
        (["new", "../bad", "--out", "new/plugin"], "plugin ID"),
        (["locals", shop, "Shop.Checkout::Quote", "--lib", "--json"], "--lib"),
        (["plan", shop, "--mod", "--mods", "absent"], "--mod"),
        (["plan", shop, "--out", "--json"], "--out"),
        (["plan", shop, "--out", "one", "--out", "two"], "Duplicate"),
        (["plan", shop, "--json", "--json"], "Duplicate"),
        (["weave", shop, "--out", "one", "--out", "two"], "Duplicate"),
        (["plan", shop, "--mods", "absent", "--profile", "missing"], "--profile"),
        (["audit", shop, "--point", "missing::Bad", "--html"], "--html"),
        (["resolve", "nonexistent", "--json", "--json"], "Duplicate"),
        (["run", shop, "--mdo"], "--mdo"),
        (["run", shop, "--out", "accidental"], "--out"),
        (["weave", shop, "--out", " "], "--out"),
        (["explain", "AM999", "--weaver"], "AM999")
    ]:
        result = run(cli, *args, cwd=mistakes, status=1)
        require(not result.stdout and expected in result.stderr and f"{args[0]} --help" in result.stderr,
                f"Unhelpful usage error {args}: {result.stderr}")
        require(not list(mistakes.iterdir()), f"Unexpected side effects: {args}")
    print("PASS 19 invalid command lines, actionable stderr and no generated files")

    catalog = json.loads(run(cli, "explain", "--weaver", "--json").stdout)
    codes = set()
    for path in (ROOT / "src").rglob("*.cs"):
        if path.name in {"WeaverHelp.cs", "DiagnosticHelp.cs", "CommandLine.cs", "AuditOutput.cs"} or \
                {"bin", "obj"}.intersection(path.parts):
            continue
        codes.update(re.findall(r'\bAM\d{3}\b', path.read_text(encoding="utf-8")))
    documented = set()
    for first, last in re.findall(r"^\| AM(\d{3})(?:–AM(\d{3}))? \|",
                                  (ROOT / "docs/Engineering.md").read_text(encoding="utf-8"), re.MULTILINE):
        documented.update(f"AM{i}" for i in range(int(first), int(last or first) + 1))
    require([row["Code"] for row in catalog] == sorted(codes) and documented == codes and
            all(row["Advice"].strip() for row in catalog), "AM guidance drift between code, CLI and manual")
    require("WrapOperation" in run(cli, "explain", "am134").stdout and
            "plan --json" in run(cli, "explain", "AM160").stdout, "missing recovery advice")
    require([row["Code"] for row in json.loads(run(cli, "explain", "AM120", "--json").stdout)] ==
            ["ASA003", "ASA034"], "reverse lookup changed")
    require(json.loads(run(cli, "explain", "AM120", "--weaver", "--json").stdout)[0]["Code"] == "AM120",
            "direct AM lookup failed")
    print(f"PASS {len(codes)} AM entries, reverse compiler lookup and direct guidance")

    mods = [ROOT / "demo/mods" / f"{name}.dll" if options.bundle else ROOT / "samples" / name / RELEASE / f"{name}.dll"
            for name in ("Discount", "Shipping")]
    inputs = (shop, "--mod", mods[1], "--mod", mods[0])
    baseline = work / "商店 原始计划.json"
    plan = run(cli, "plan", *inputs, "--json").stdout
    for path, flags in [(baseline, []), (work / "explicit.json", ["--json"])]:
        saved = run(cli, "plan", *inputs, *flags, "--out", path)
        original = path.read_bytes()
        require(not saved.stdout and original.decode("utf-8").replace("\r\n", "\n") == plan,
                "plan --out must preserve the original UTF-8 document and keep stdout clear")
        run(cli, "plan", shop, "--out", path, status=1)
        require(path.read_bytes() == original, "replaced an existing plan")
    run(cli, "plan", shop, "--out", mistakes, status=1)
    rejected = work / "invalid-plan.json"
    run(cli, "plan", shop, "--mod", mods[0], "--mod", mods[0], "--out", rejected, status=2)
    require(not rejected.exists() and not list(work.glob(".astra-*.tmp")), "failed plan leaked output")
    # Race two complete plans with different bindings for one output name.
    race = work / "first writer.json"
    writers = [subprocess.Popen(["dotnet", cli, "plan", *args, "--out", race], cwd=work, env=env,
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE) for args in (inputs, (shop,))]
    for writer in writers:
        stdout, _ = writer.communicate(timeout=90)
        require(not stdout, "plan --out leaked a document to stdout")
    statuses = [writer.returncode for writer in writers]
    require(sorted(statuses) == [0, 1], f"Expected a single baseline writer, got {statuses}")
    expected = plan if statuses[0] == 0 else run(cli, "plan", shop, "--json").stdout
    require(race.read_text(encoding="utf-8") == expected and not list(work.glob(".astra-*.tmp")),
            "Concurrent writes corrupted the baseline or leaked temporary files")
    print("PASS plan file, Unicode path, JSON equality, concurrent writers and no failed output")
    gate = (*inputs, "--baseline", baseline)
    require("total=18.00" in run(cli, "run", *gate).stdout, "valid plan rejected")
    for field in ("Mods", "Hooks"):
        altered = json.loads(plan)
        altered[field].reverse()
        baseline.write_text(json.dumps(altered), encoding="utf-8")
        report = json.loads(run(cli, "audit", *gate, "--json", status=2).stdout)
        require(report["Status"] == "Blocked" and report["Findings"][0]["Code"] == "AM160",
                f"accepted inconsistent {field} order")
        stopped = run(cli, "run", *gate, status=2)
        require(not stopped.stdout and "AM160" in stopped.stderr, "ran with invalid baseline")
        target = work / "export"
        run(cli, "weave", *gate, "--out", target, status=2)
        require(not target.exists() and not list(work.glob("export.stage-*")), "exported with invalid baseline")
    print("PASS valid baseline and rejected reordered Mods and Hooks for audit, run and weave")

    kit = work / "Astra Kit"
    feed = kit / "packages"
    feed.mkdir(parents=True)
    if options.bundle:
        published, packages = ROOT / "cli", ROOT / "packages"
    else:
        published, packages = source / "publish", ROOT / "artifacts/packages"
    shutil.copytree(published, kit / "cli")
    package = f"Astra.Mixin.{VERSION}.nupkg"
    shutil.copy2(packages / package, feed / package)

    def starter(version, name):
        project = work / name
        tool = kit / "cli" / DLL
        require(run(tool, "--version").stdout.strip() == version, "lost prerelease or leaked build metadata")
        run(tool, "new", "team.first", "--out", project)
        plugin = project / "Plugin/Plugin.csproj"
        require(ElementTree.parse(plugin).find(".//PackageReference").get("Version") == version,
                "wrong template dependency version")
        doc = (project / "README.md").read_text(encoding="utf-8")
        require("<feed>" not in doc and ".stage-" not in doc and str(work) not in doc, "non-portable template")
        steps = [shlex.split(line)[1:] for line in doc.splitlines() if line.startswith("dotnet ")]
        require(len(steps) == 3 and steps[0][0] == "build" and steps[0][-2] == "--source" and
                (project / steps[0][-1]).resolve() == feed and all((project / step[0]).resolve() == tool for step in steps[1:]),
                f"wrong generated paths: {steps}")
        run(*steps[0], cwd=project)
        require("team.first" in run(*steps[1], cwd=project).stdout, "profile resolution failed")
        require(run(*steps[2], cwd=project).stdout.strip() == "readings=4,13,2,18 units=1,17 accepted=4", "plugin failed")
        print(f"PASS {version} generated README commands and real plugin output")
        return project, steps

    project, steps = starter(VERSION, "First Plugin")
    bonus = project / "Plugin/Bonus.cs"
    original = bonus.read_text(encoding="utf-8")
    bonus.write_text(original.replace("int channel", "long channel"), encoding="utf-8")
    failed = run(*steps[0], cwd=project, status=1)
    require("ASA004" in failed.stdout + failed.stderr and "receiver" in run(cli, "explain", "ASA004").stdout,
            "no usable diagnostic for wrong input type")
    bonus.write_text(original, encoding="utf-8")
    run(*steps[0], cwd=project)
    require("4,13,2,18" in run(*steps[2], cwd=project).stdout, "repair did not recover")
    print("PASS compile failure, offline ASA004 lookup, repair and successful rerun")

    entry = project / "Host/Program.cs"
    entry.write_text('System.Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(args));', encoding="utf-8")
    run("build", "Host/Pulse.App.csproj", "-c", "Release", "--no-restore", cwd=project)
    forwarded = ["--help", "--json", "--", "two words", ""]
    stdout = run(cli, "run", project / "Host" / RELEASE / "Pulse.App.dll", "--", *forwarded).stdout
    require(json.loads(stdout) == forwarded, "CLI consumed or rewrote host arguments")
    print("PASS run -- forwards the complete host argument list")

    if options.prerelease:
        # Exercise a real package suffix independently of the numeric assembly version.
        scratch = work / "build"
        shutil.copytree(ROOT / "src", scratch / "src", ignore=shutil.ignore_patterns("bin", "obj"))
        shutil.copytree(ROOT / "docs/schemas", scratch / "docs/schemas")
        for item in ("global.json", "Directory.Build.props", "README.md", "README.zh-CN.md", "LICENSE",
                     "THIRD-PARTY-NOTICES.md", "samples/Pulse/App/Program.cs"):
            (scratch / item).parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(ROOT / item, scratch / item)
        cache = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
        cecil = packages if options.bundle else cache / "mono.cecil/0.11.6"
        preview = VERSION.split("-")[0] + "-rc.1"
        flags = ("-c", "Release", "--disable-build-servers", "-m:1", f"-p:Version={preview}",
                 f"-p:InformationalVersion={preview}+local.42")
        extra = () if options.bundle else ("--source", composition_package().parent)
        run("build", "src/Astra.Mixin.Cli", "--source", cecil, *extra, *flags, cwd=scratch)
        for target in ("Astra.Mixin", "Astra.Mixin.Cli"):
            run("pack", f"src/{target}", "--no-build", "--no-restore", "-o", feed, *flags, cwd=scratch)
        shutil.copytree(scratch / "src/Astra.Mixin.Cli" / RELEASE / "publish", kit / "cli", dirs_exist_ok=True)
        starter(preview, "Preview Plugin")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true", help="use a release zip after extraction")
    parser.add_argument("--prerelease", action="store_true", help="build a throwaway local prerelease in isolation")
    with tempfile.TemporaryDirectory(prefix="astra-first-") as folder:
        check(Path(folder).resolve(), parser.parse_args())
