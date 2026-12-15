"""Create real mods against binary-only game inputs, with a fresh offline NuGet cache."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from xml.etree import ElementTree

from check_pulse import ROOT, VERSION, require

RELEASE = Path("bin/Release/net11.0")


def exercise(work, bundle):
    env = dict(os.environ, DOTNET_CLI_HOME=str(work / "home"), NUGET_PACKAGES=str(work / "cache"),
               DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1",
               DOTNET_GENERATE_ASPNET_CERTIFICATE="false", UseSharedCompilation="false", MSBUILDDISABLENODEREUSE="1")
    kit = work / "果园 & mods"
    cli = Path("cli/Astra.Mixin.Cli.dll")
    orchard = Path("demo/orchard/Orchard.dll")
    shutil.copytree(ROOT / ("cli" if bundle else "src/Astra.Mixin.Cli" / RELEASE / "publish"), kit / "cli")
    shutil.copy2(ROOT / "New-Mod.cmd", kit)
    feed = ROOT / ("packages" if bundle else "artifacts/packages")
    (kit / "packages").mkdir()
    shutil.copy2(feed / f"Astra.Mixin.{VERSION}.nupkg", kit / "packages")
    game = ROOT / ("demo/orchard" if bundle else "samples/Orchard" / RELEASE)
    (kit / orchard.parent).mkdir(parents=True)
    for ext in (".dll", ".runtimeconfig.json", ".deps.json"):
        shutil.copy2(game / ("Orchard" + ext), kit / orchard.parent)
    before = hashlib.sha256((kit / orchard).read_bytes()).digest()

    def run(*args, cwd=None, status=0, input_text="", cmd=False):
        result = subprocess.run([*([os.environ["COMSPEC"], "/d", "/c"] if cmd else ["dotnet"]), *args],
                                env=env, cwd=cwd or kit, input=input_text, capture_output=True,
                                encoding="utf-8", errors="replace", timeout=180)
        require(result.returncode == status,
                f"{args} exited {result.returncode}\n{result.stdout[-2000:]}\n{result.stderr[-1200:]}")
        return result.stdout.strip() if not status else result.stderr

    def reject(*args, match):
        message = run(cli, "new", "farm.bad", "--out", "unwritten", *args, status=1)
        require(match in message and not list(kit.glob("unwritten*")), message)
        return message

    hits = json.loads(run(cli, "targets", orchard, "--find", "harVEST", "--json"))
    require([x["Selector"] for x in hits] == ["Orchard.AppleTree::Harvest()", "Orchard.PearTree::Harvest()"], hits)
    for args in [("--game", orchard), ("--target", hits[0]["Selector"])]:
        reject(*args, match="--game")
    reject("--game", orchard, "--target", hits[0]["Selector"], "--at", "unknown", match="--at")
    reject("--game", orchard, "--target", "Orchard.AppleTree::Missing", match=hits[0]["Selector"])
    run(cli, "new", "--interactive", input_text=":q\n")
    require(not (kit / "my.mod").exists(), "cancel created a project")
    answers = "\nmissing\nHarvest\n9\n1\n\ninvalid id\ndemo\nfarm.double\n"
    if os.name == "nt":
        run("New-Mod.cmd", "--no-pause", cmd=True, input_text=answers)
    else:
        run(cli, "new", "--interactive", input_text=answers)
    project = kit / "farm.double"
    file = project / "Mixin.cs"
    body = file.read_text(encoding="utf-8")
    guide = (project / "README.md").read_text(encoding="utf-8")
    require("## English" in guide and "## 中文" in guide and "AstraCheck=true" in guide and
            "Uncomment the next line" in body and "取消下一行注释" in body, "Missing bilingual template instructions")
    require("CaptureInstance = true" in body and "CallbackInfo<int>" in body and
            "GameType.Harvest" in body, body)
    require(all(str(work) not in p.read_text(encoding="utf-8") and ".stage-" not in p.read_text(encoding="utf-8")
                for p in project.rglob("*") if p.is_file()), "project is tied to the staging directory")
    require("苹果 +3" in run("run", "-c", "Release", cwd=project), "default mod changed gameplay")
    file.write_text(body.replace("// callback.ReturnValue *= 2;", "callback.ReturnValue *= 2;"), encoding="utf-8")
    run(cli, "new", "farm.bad", "--game", orchard, "--target", hits[0]["Selector"], "--out", project, status=1)
    if os.name == "nt":
        actual = run("Start.cmd", "--no-pause", cwd=project, cmd=True)
    else:
        actual = run("run", "-c", "Release", cwd=project)
    require("苹果 +6" in actual and "再摘同一棵树 +0" in actual and "梨 +2" in actual, actual)
    require(before == hashlib.sha256((kit / orchard).read_bytes()).digest(), "modified game input")
    if os.name == "nt":
        run("New-Mod.cmd", orchard, "--no-pause", cmd=True, input_text="PearTree\n1\n1\nfarm.pear\n")
        require("Orchard.PearTree" in (kit / "farm.pear/Mixin.cs").read_text(encoding="utf-8"), "dropped DLL")
    print("PASS guided mod, binary-only game, safe edit, empty tree, unrelated target and no overwrite", flush=True)

    # Test the workflow of a player adding and removing a second, independently built mod.
    extra = kit / "extra"
    run(cli, "new", "farm.extra", "--game", orchard, "--target", hits[0]["Selector"], "--out", extra)
    other = extra / "Mixin.cs"
    other.write_text(other.read_text(encoding="utf-8").replace(
        "// callback.ReturnValue *= 2;", "if (callback.ReturnValue > 0) callback.ReturnValue++;"), encoding="utf-8")
    require("苹果 +4" in run("run", "-c", "Release", cwd=extra), "second mod should add one")
    entry = extra / RELEASE / "AstraPlugin.farm.extra.dll"
    shutil.copy2(entry, project / "Mods")
    for active, expected in [(True, 7), (False, 6)]:
        if not active:
            (project / "Mods" / entry.name).unlink()
        actual = run("run", "-c", "Release", "--no-build", cwd=project)
        require(f"苹果 +{expected} " in actual and "再摘同一棵树 +0" in actual and "梨 +2" in actual, actual)
    require(before == hashlib.sha256((kit / orchard).read_bytes()).digest(), "coexistence modified game input")
    print("PASS drop-in second mod: 3 -> 6 -> 7 -> 6 without rebuilding or copying the game", flush=True)

    basket = "Orchard.Basket::Collect(int)"
    calls = json.loads(run(cli, "targets", orchard, "--calls", basket, "--json"))
    require([(c["Number"], c["AtOrdinal"]) for c in calls[:5]] ==
            [(1, 0), (2, 0), (3, 1), (4, 1), (5, 2)], calls)
    require("PickPear" in calls[1]["Call"] and "PickApple" in calls[4]["Call"], calls)
    create = ("--game", orchard, "--target", basket)
    reject(*create, "--call", "2", "--call", "2", match="distinct")
    reject(*create, "--call", "0", match="distinct")
    reject(*create, "--at", "before", match="--call")
    reject(*create, "--at", "tail", "--call", "2", match="--call")
    run(cli, "new", "--interactive", "--game", orchard, input_text="Collect\n1\n5\n2,5\nfarm.mark\n")
    marks = kit / "farm.mark/Mixin.cs"
    src = marks.read_text(encoding="utf-8")
    require('Member = "PickPear"' in src and 'Member = "PickApple"' in src and
            "AtOrdinal = 0" in src and "AtOrdinal = 2" in src and "Require = 2" in src, src)
    marks.write_text(src.replace("// ", "self.MarkLast(); // ", 1), encoding="utf-8")
    actual = run("run", "-c", "Release", "--", "round", cwd=marks.parent)
    require(actual.count("标记 25") == 2, actual)
    run(cli, "new", "farm.limit", *create, "--call", "3", "--out", "limit")
    guard = kit / "limit/Mixin.cs"
    guard.write_text(guard.read_text(encoding="utf-8").replace(
        "// ", "if (self.Picked >= capacity) callback.CancelWith(self.Picked); // ", 1), encoding="utf-8")
    shutil.copy2(marks.parent / RELEASE / "AstraPlugin.farm.mark.dll", guard.parent / "Mods")
    actual = run("run", "-c", "Release", "--", "round", cwd=guard.parent)
    require("容量 2    收获 2    采摘顺序 12    标记 2    已关门 True" in actual and
            "容量 6    收获 5    采摘顺序 12345    标记 25    已关门 True" in actual, actual)
    print("PASS independent call ordinals, guided multi-select and cancellable Before with finally cleanup", flush=True)

    run(cli, "new", "farm.gift", "--game", orchard, "--target", "Orchard.Festival::Reward",
        "--optional", "--out", "gift")
    gift = kit / "gift"
    require(not ElementTree.parse(gift / "Mod.csproj").findall(".//Reference"), "optional mod references the game")
    code = gift / "Mixin.cs"
    code.write_text(code.read_text(encoding="utf-8").replace("// callback.ReturnValue", "callback.ReturnValue"), encoding="utf-8")
    actual = run("run", "-c", "Release", "--", "round", cwd=gift)
    require("节庆奖励 +2" in actual, actual)
    active = json.loads(run(cli, "plan", orchard, "--mod",
                             gift / RELEASE / "AstraPlugin.farm.gift.dll", "--json"))
    require(len(active["Hooks"]) == 1 and active["Environment"]["Decisions"][0]["Apply"], active)
    require(before == hashlib.sha256((kit / orchard).read_bytes()).digest(), "game changed")
    print("PASS optional named target compiled without a game reference", flush=True)

    # Build the second game outside the kit. No source or project reference is available to the mod.
    source = work / "fixture"
    source.mkdir()
    (source / "Game.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
</Project>""", encoding="utf-8")
    (source / "Program.cs").write_text("""
using System;
using Farm;
System.IO.File.WriteAllText("started.txt", "yes");
Console.WriteLine($"{Craft.Yield(3)} {Craft.Yield("pear")} {Craft.Price()} {string.Join(",", args)}");
Console.WriteLine($"orders={Craft.Cart(3)}");
namespace Farm {
    public sealed class Basket {
        public int Total;
        public void Add(string item, int amount) => Total += amount;
    }
    public static class Craft {
        public static int Cart(int current) {
            var basket = new Basket();
            basket.Add("orange", current);
            basket.Add("pear", 9);
            return basket.Total;
        }
        public static int Yield(int @class) => @class * 2;
        public static string Yield(string label) => label;
        public static int Price() => Fee(3);
        private static int Fee(int self) => self + 1;
        public static void Reset() {}
        public static T Keep<T>(T value) => value;
        public static int Fail() => throw new Exception();
        public static int Read(ref int x) => x;
        public static System.Collections.Generic.List<int> List(int[] callback) => new(callback);
    }
}""", encoding="utf-8")
    run("build", source, "-c", "Release", "--source", kit / "packages", "-o", kit / "Game files",
        "-p:UseAppHost=false", "--disable-build-servers", "-m:1")
    game = Path("Game files/Game.dll")
    absent = json.loads(run(cli, "plan", game, "--mod", gift / RELEASE / "AstraPlugin.farm.gift.dll", "--json"))
    require(not absent["Hooks"] and absent["Environment"]["Decisions"][0]["Votes"][0]["Plugin"] == "$optional",
            "missing optional assembly was not skipped")
    new = ("--game", game, "--target")
    message = reject(*new, "Farm.Craft::Yield", match="Yield(int)")
    require("Yield(string)" in message, message)
    reject(*new, "Farm.Craft::Keep", match="Generic")
    reject(*new, "Farm.Craft::Read", match="ref/out")
    reject(*new, "Farm.Craft::Fail", match="--at head")
    reject(*new, "Farm.Craft::Reset", "--at", "value", match="returns void")
    reject(*new, "Farm.Craft::Price", "--at", "condition", "--call", "1", match="void")
    reject(*new, "Farm.Craft::Cart", "--at", "condition", "--call", "1", "--call", "2", match="exactly one")
    reject(*new, "Farm.Craft::Cart", "--at", "condition", match="--call")
    run(cli, "new", "farm.value", *new, "Farm.Craft::Cart", "--at", "value", "--optional", "--out", "value")
    run(cli, "new", "farm.guard", *new, "Farm.Craft::Cart", "--at", "condition", "--call", "2", "--by-id", "--out", "guard")
    for number, follow in [(7, ""), (8, "2\n")]:
        run(cli, "new", "--game", game, "--interactive", input_text=f"Cart\n1\n{number}\n{follow}farm.menu{number}\n")
    require("ModifyReturnValue" in (kit / "farm.menu7/Mixin.cs").read_text(encoding="utf-8"), "interactive result")
    require((kit / "farm.menu8/Mixin.cs").read_text(encoding="utf-8").replace("farm.menu8", "farm.guard") ==
            (kit / "guard/Mixin.cs").read_text(encoding="utf-8"), "interactive guard differs")
    for mod, method, point in [("farm.stop", "Yield(int)", "head"), ("farm.fee", "Fee", "tail"),
                               ("farm.reset", "Reset", "head"), ("farm.list", "List", "return")]:
        run(cli, "new", mod, *new, "Farm.Craft::" + method, "--at", point, "--out", mod)
    require(not list(kit.rglob("started.txt")), "search or generation executed game code")
    file = kit / "farm.stop/Mixin.cs"
    code = file.read_text(encoding="utf-8")
    require("ref int @class" in code and "Cancellable = true" in code, code)
    file.write_text(code.replace("// ", "if (@class == 3) callback.CancelWith(42); // ", 1), encoding="utf-8")
    actual = run("run", "-c", "Release", "--", "two words", "--help", cwd=file.parent)
    require("42 pear 4 two words,--help" in actual, actual)
    require((kit / game.parent / "started.txt").is_file(),
            "relative game content resolved outside the game folder")
    file = kit / "farm.fee/Mixin.cs"
    code = file.read_text(encoding="utf-8")
    require('Inject("Fee", At.Tail' in code, code)
    file.write_text(code.replace("// callback.ReturnValue", "callback.ReturnValue"), encoding="utf-8")
    require("6 pear 8" in run("run", "-c", "Release", cwd=file.parent), "private method not patched")
    for mod in ("farm.reset", "farm.list"):
        require("6 pear 4" in run("run", "-c", "Release", cwd=kit / mod), mod)
    print("PASS exact overload, Head cancellation, forwarded args, private Tail, void and typed collection", flush=True)
    for folder, old, edit, expected in [
            ("value", "return current;", "return current + current_;", "orders=15"),
            ("guard", "return true;", "return arg1 < 9;", "orders=3")]:
        file = kit / folder / "Mixin.cs"
        code = file.read_text(encoding="utf-8")
        require(old in code and "CallbackInfo" not in code, code)
        if folder == "guard":
            require('StringArg = "pear"' in code and "Basket receiver" in code, code)
        require("orders=12" in run("run", "-c", "Release", cwd=file.parent), "template changed gameplay")
        file.write_text(code.replace(old, edit), encoding="utf-8")
        require(expected in run("run", "-c", "Release", cwd=file.parent), "template edit failed")
    print("PASS guided and CLI direct results and guarded calls, no-op defaults and actual edits", flush=True)

    market = ROOT / ("demo/market" if bundle else "samples/Market/App" / RELEASE)
    (kit / "deps").mkdir()
    shutil.copy2(market / "Market.Pricing.dll", kit)
    shutil.copy2(market / "Market.Catalog.dll", kit / "deps")
    run(cli, "new", "farm.cost", "--game", "Market.Pricing.dll", "--target", "Market.Pricing::Subtotal",
        "--lib", "deps", "--out", "cost")
    actual = run("run", "-c", "Release", cwd=kit / "cost")
    require("1 mods, 1 hooks" in actual and "Market.Pricing::Subtotal" in actual, actual)
    args = ("--game", "Market.Pricing.dll", "--target", "Market.Pricing::Subtotal", "--lib", "deps")
    reject(*args, "--entry", orchard, match="does not reference")
    (kit / "entry").mkdir()
    for suffix in (".dll", ".deps.json", ".runtimeconfig.json"):
        shutil.copy2(market / ("Market.App" + suffix), kit / "entry")
    run(cli, "new", "farm.price", *args, "--entry", "entry/Market.App.dll", "--out", "price")
    file = kit / "price/Mixin.cs"
    file.write_text(file.read_text(encoding="utf-8").replace("// callback.ReturnValue", "callback.ReturnValue"), encoding="utf-8")
    actual = run("run", "-c", "Release", "--", "7", cwd=file.parent)
    require("units=7 total=70" in actual, actual)
    shutil.copy2(kit / "deps/Market.Catalog.dll", kit / "entry")
    run(cli, "new", "farm.entry", "--game", "Market.Pricing.dll", "--target", "Market.Pricing::Subtotal",
        "--entry", "entry/Market.App.dll", "--out", "beside")
    require("units=4 total=20" in run("run", "-c", "Release", cwd=kit / "beside"), "entry-local dependency")
    print("PASS class library alone, split entry point, separate dependencies and unrelated launcher rejection")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true")
    with tempfile.TemporaryDirectory(prefix="astra-game-") as temp:
        exercise(Path(temp).resolve(), parser.parse_args().bundle)
