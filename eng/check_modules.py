"""Test filename-based loading without collecting or downloading third-party game files."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

from check_pulse import ROOT, VERSION, require


def exercise(work, options):
    release = Path("bin/Release/net11.0")
    cli = work / "cli/Astra.Mixin.Cli.dll"
    shutil.copytree(ROOT / ("cli" if options.bundle else "src/Astra.Mixin.Cli" / release / "publish"), cli.parent)
    feed = work / "packages"
    feed.mkdir()
    shutil.copy2(ROOT / ("packages" if options.bundle else "artifacts/packages") / f"Astra.Mixin.{VERSION}.nupkg", feed)
    scratch = work / "tmp"
    scratch.mkdir()
    env = dict(os.environ, DOTNET_CLI_HOME=str(work / "home"), NUGET_PACKAGES=str(work / "cache"),
               TMP=str(scratch), TMPDIR=str(scratch), TEMP=str(scratch), DOTNET_NOLOGO="1", NuGetAudit="false",
               DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1",
               UseSharedCompilation="false", MSBUILDDISABLENODEREUSE="1")

    def dotnet(*args, cwd=work, code=0, answers=""):
        p = subprocess.run(["dotnet", *args], cwd=cwd, env=env, encoding="utf-8", errors="replace",
                           input=answers, capture_output=True, timeout=150)
        require(p.returncode == code, f"{args} exited {p.returncode}\n{p.stdout[-1300:]}\n{p.stderr[-1300:]}")
        return (p.stdout + p.stderr).strip()

    def project(name, source, reference=None, executable=False):
        folder = work / name
        folder.mkdir()
        kind = "Exe" if executable else "Library"
        item = f'<ProjectReference Include="../{reference}/{reference}.csproj" />' if reference else ""
        (folder / (name + ".csproj")).write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>{kind}</OutputType><TargetFramework>net11.0</TargetFramework>
    <UseAppHost>false</UseAppHost></PropertyGroup>
  <ItemGroup>{item}</ItemGroup>
</Project>""", encoding="utf-8")
        (folder / "Source.cs").write_text(source, encoding="utf-8")
        return folder / release / (name + ".dll")

    project("Traits", "public interface IStore {}")
    project("BaseGame", "public abstract class StoreBase : IStore {}", "Traits")
    module = project("Rules", """namespace Economy;
public class Store : StoreBase {
    public int Receive() => 7;
    public int Split(int n) { if (n < 0) return -1; return n; }
    public void Notify() { }
}
public class OtherStore { public int Receive() => 8; }
public class East { public class Basket { public int Price() => 5; } }
public class West { public class Basket { public int Price(int n) => n; } }
""", "BaseGame")
    entry = project("Launcher", """using System;
using System.IO;
using System.Runtime.Loader;
File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "game-started.txt"), "started");
var location = AppContext.BaseDirectory;
var game = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(location, "Rules.dll"));
var store = game.GetType("Economy.Store", true);
Console.WriteLine(store.GetMethod("Receive").Invoke(Activator.CreateInstance(store), null));
Console.WriteLine(string.Join("|", args));
return args.Length > 0 ? 17 : 0;
""", executable=True)
    for name in ("Launcher", "Rules"):
        dotnet("build", name, "--source", feed, "-c", "Release", "--disable-build-servers", "-m:1")
    originals = {p: p.read_bytes() for p in (entry, module)}
    hits = json.loads(dotnet(cli, "targets", module, "--find", "store::REC", "--json"))
    require([h["Selector"] for h in hits] == ["Economy.Store::Receive()"], hits)
    project_dir = work / "MyMod"
    new = (cli, "new", "food.double", "--game", module, "--target", hits[0]["Selector"], "--out", project_dir)
    for flags in (("--dynamic",), ("--entry", entry), ("--entry", entry, "--module", module)):
        require("--dynamic" in dotnet(*new, *flags, code=1) and not project_dir.exists(), flags)
    problem = dotnet(cli, "new", "food.bad", "--game", module, "--target", "Basket::Price(int)",
                     "--out", project_dir, code=1)
    require("East.Basket::Price()" in problem and "West.Basket::Price(int)" in problem and
            not project_dir.exists(), problem)
    guided = (cli, "new", "--interactive", "--game", module, "--entry", entry)
    result = dotnet(*guided, answers="1\n:q\n")
    require("没有静态引用" in result and not (work / "my.mod").exists(), result)
    result = dotnet(*guided, answers="\nStore::Rec\n1\n\nfood.preview\n")
    require("仅检查计划" in result and "--module" not in (work / "food.preview/Mod.csproj").read_text(), result)
    result = dotnet(*guided, answers="1\n\nStore::Rec\n1\n\nfood.test\n")
    require("文件加载模式" in result and "--module" in (work / "food.test/Mod.csproj").read_text(), result)
    short = list(new)
    short[short.index(hits[0]["Selector"])] = "Store::Receive()"
    dotnet(*short, "--entry", entry, "--dynamic")
    template = (project_dir / "Mod.csproj").read_text(encoding="utf-8")
    require(all(word in template for word in ("--module", "BaseGame.dll", "Traits.dll")), template)
    source = project_dir / "Mixin.cs"
    source.write_text(source.read_text(encoding="utf-8").replace("// callback.ReturnValue", "callback.ReturnValue"),
                      encoding="utf-8")
    preview = dotnet("run", "-c", "Release", "--property:AstraCheck=true", cwd=project_dir)
    require("Economy.Store::Receive" in preview and not list(work.rglob("game-started.txt")), preview)
    if os.name == "nt":
        check = subprocess.run([os.environ["COMSPEC"], "/d", "/c", "Check.cmd", "--no-pause"], cwd=project_dir,
                               env=env, encoding="utf-8", capture_output=True, timeout=150)
        require(check.returncode == 0 and "Economy.Store::Receive" in check.stdout and
                not list(work.rglob("game-started.txt")), check.stdout + check.stderr)
    print("PASS guided mode selection, cancellation, short selectors, ambiguity and preview without launching", flush=True)
    # Strict checks must stop before even the first invocation of the launcher.
    second = work / "food.test"
    source2 = second / "Mixin.cs"
    original_source = source2.read_text(encoding="utf-8")
    plugin = project_dir / release / "AstraPlugin.food.double.dll"
    def companion(body):
        source2.write_text(original_source.replace("// callback.ReturnValue *= 2;", body), encoding="utf-8")
        dotnet("build", "-c", "Release", "--disable-build-servers", "-v:q", cwd=second)
        return shutil.copy2(second / release / "AstraPlugin.food.test.dll", project_dir / "Mods")

    other = Path(companion("callback.ReturnValue += 3;"))
    both = (entry, "--module", module, "--mod", other, "--mod", plugin)
    normal = json.loads(dotnet(cli, "audit", *both, "--json"))
    strict = json.loads(dotnet(cli, "audit", *both, "--strict-returns", "--json", code=2))
    for report, blocked in [(normal, False), (strict, True)]:
        finding, = report["Findings"]
        require(finding["Code"] == "AM187" and finding["Offset"] == report["Sites"][0]["Offset"] and
                [p["Id"] for p in finding["Participants"]] == ["food.double", "food.test"], finding)
        require(report["Status"] == ("Blocked" if blocked else "Ready") and
                report["Sites"][0]["Conflict"] == blocked, report)
    require("AM187" in dotnet(cli, "run", *both, "--strict-returns", code=2), "strict run")
    require("AM187" in dotnet(cli, "weave", *both, "--strict-returns", "--out", work / "blocked", code=2)
            and not list(work.glob("blocked*")), "strict export")
    require("AM187" in dotnet("run", "-c", "Release", "--property:AstraCheck=true", cwd=project_dir),
            "normal preview missed the shared price")
    require("AM187" in dotnet("run", "-c", "Release", "--property:AstraStrictReturns=true",
                               cwd=project_dir, code=2), "strict template launch")
    if os.name == "nt":
        check = subprocess.run([os.environ["COMSPEC"], "/d", "/c", "Check-Strict.cmd", "--no-pause"],
                               cwd=project_dir, env=env, encoding="utf-8", errors="replace",
                               capture_output=True, timeout=150)
        require(check.returncode == 2 and "AM187" in check.stderr, check.stdout + check.stderr)
    companion("System.Console.WriteLine(callback.ReturnValue);")
    preview = json.loads(dotnet(cli, "audit", *both, "--json", "--strict-returns"))
    require(not preview["Findings"] and not list(work.rglob("game-started.txt")), preview)
    other.rename(work / "disabled.dll")
    print("PASS shared writers, read-only observer, strict run, checks and atomic refusal", flush=True)
    def branch(folder, body):
        path = work / folder
        (path / "Mixin.cs").write_text(f"""using Astra.Mixin;
[Mixin(typeof(Economy.Store), Id="{folder}")]
public static class ExitRule {{
    [Inject("Notify", At.Return)] public static void See(CallbackInfo cb) {{ }}
    {body}
}}""", encoding="utf-8")
        dotnet("build", "-c", "Release", "--disable-build-servers", "-v:q", cwd=path)
        return path / release / ("AstraPlugin." + folder + ".dll")

    tail = branch("food.test", '[Inject("Split", At.Tail)] public static void Change(CallbackRef<int> cb) => cb.ReturnValue++;')
    first = branch("food.preview", '[Inject("Split", At.Return, Ordinal = 0)] public static void Scale(CallbackInfo<int> cb) => cb.ReturnValue *= 2;')
    compare = (cli, "audit", entry, "--module", module, "--mod", first, "--mod", tail, "--json", "--strict-returns")
    separate = json.loads(dotnet(*compare))
    require(separate["Status"] == "Ready" and not separate["Findings"] and
            len([s for s in separate["Sites"] if "::Split(" in s["Target"]]) == 2, separate)
    branch("food.preview", '[ModifyReturnValue("Split")] public static int Scale(int n) => n * 2;')
    overlap = json.loads(dotnet(*compare, code=2))
    finding, = overlap["Findings"]
    require(finding["Code"] == "AM187" and "::Split(" in finding["Target"] and
            [p["Role"] for p in finding["Participants"]] == ["ModifyReturnValue", "Tail"] and
            sum(s["Conflict"] for s in overlap["Sites"]) == 1, overlap)
    print("PASS disjoint physical returns, void observers, Tail and ModifyReturnValue overlap", flush=True)
    require(dotnet("run", "-c", "Release", cwd=project_dir).endswith("14"), "generated mod not applied")
    require((entry.parent / "game-started.txt").is_file(), "launcher marker missing")
    print("PASS exact short type filter, indirect references and generated dynamic-module project", flush=True)
    plugin = project_dir / release / "AstraPlugin.food.double.dll"
    args = (entry, "--module", module, "--mod", plugin)
    baseline = work / "plan.json"
    dotnet(cli, "plan", *args, "--out", baseline)
    audit = json.loads(dotnet(cli, "audit", *args, "--baseline", baseline, "--json"))
    require(audit["Status"] == "Ready" and audit["ComparedToBaseline"], audit)
    output = dotnet(cli, "run", *args, "--", "a b", "", "--flag", code=17)
    require(output.splitlines() == ["14", "a b||--flag"], output)
    require(not list(scratch.glob("astra-play-*")), "run leaked staging directory")
    export = work / "export"
    verify = ["--verify-il", options.verifier.resolve()] if options.verifier else []
    dotnet(cli, "weave", *args, "--out", export, *verify)
    deps = (export / "Launcher.deps.json").read_text(encoding="utf-8")
    require("Rules.dll" not in deps and "Traits.dll" in deps, "game module must remain file-loaded")
    require(dotnet(export / "Launcher.dll") == "14", "standalone output mismatch")
    print("PASS plan, audit, forwarded arguments, child exit, cleanup and standalone export", flush=True)
    renamed = work / "Bad.dll"
    shutil.copy2(module, renamed)
    for paths, diagnostic in (([renamed], "AM153"), ([entry], "AM153"), ([module, module], "AM102"),
                              ([export / module.name], "AM105")):
        flags = [arg for path in paths for arg in ("--module", path)]
        error = dotnet(cli, "plan", entry, *flags, code=2)
        require(diagnostic in error, error)
    require("AM201" in dotnet(cli, "plan", module, "--module", entry, code=2), "library accepted as launcher")
    require(all(path.read_bytes() == data for path, data in originals.items()), "changed game inputs")
    print("PASS duplicate, renamed, executable, already woven and non-entry rejection with inputs unchanged")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true")
    parser.add_argument("--verifier", type=Path)
    with tempfile.TemporaryDirectory(prefix="astra modules ") as folder:
        exercise(Path(folder).resolve(), parser.parse_args())
