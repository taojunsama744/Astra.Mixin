"""Run after Release build + pack. Tests actual nupkgs in a fresh, offline NuGet cache."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from xml.etree import ElementTree
from xml.sax.saxutils import escape

from check_freeze import PLAN

ROOT = Path(__file__).resolve().parents[1]
VERSION = ElementTree.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/Version")
PACKAGES = ROOT / "artifacts/packages"
SHOP = ROOT / "samples/Shop/bin/Release/net11.0/Shop.dll"


def verify(folder):
    env = dict(os.environ, NUGET_PACKAGES=str(folder / "fresh-packages"),
               DOTNET_CLI_HOME=str(folder / "home"), DOTNET_CLI_TELEMETRY_OPTOUT="1",
               DOTNET_NOLOGO="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1")

    def run(*cmd, success=True):
        proc = subprocess.run(cmd, cwd=folder, env=env, text=True, stdout=subprocess.PIPE,
                              stderr=subprocess.STDOUT, timeout=100)
        if (proc.returncode == 0) != success:
            raise RuntimeError(f"{cmd}: exit {proc.returncode}\n{proc.stdout}")
        return proc.stdout

    feed = folder / "packages"
    feed.mkdir()
    for name in ("Astra.Mixin", "Astra.Mixin.Cli", "Astra.Mixin.Weaver", "Astra.Mixin.Runtime"):
        shutil.copy2(PACKAGES / f"{name}.{VERSION}.nupkg", feed)
    cache = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
    shutil.copy2(cache / "mono.cecil/0.11.6/mono.cecil.0.11.6.nupkg", feed)

    config = folder / "NuGet.Config"
    config.write_text('<configuration><packageSources><clear/><add key="local" value="'
                      + escape(str(feed)) + '"/></packageSources></configuration>', encoding="utf-8")
    run("dotnet", "tool", "install", "Astra.Mixin.Cli", "--version", VERSION,
        "--tool-path", "tools", "--configfile", config)
    cli = folder / "tools" / ("astra-mixin.exe" if os.name == "nt" else "astra-mixin")
    if f"Astra Mixin {VERSION} " not in run(cli, "--help"):
        raise RuntimeError("CLI and package versions differ")
    print("PASS local dotnet tool install")
    shutil.copy2(SHOP, folder / "Shop.dll")
    (folder / "Consumer.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Astra.Mixin" Version="{VERSION}" />
    <Reference Include="Shop" HintPath="Shop.dll" />
  </ItemGroup>
</Project>""", encoding="utf-8")
    code = """using Astra.Mixin;
using Shop;
[GenerateMixin] public class ValueSource { public int Amount => 7; }
[AddMixin(typeof(ValueSource))] public partial class Settings { }
[Mixin(typeof(Checkout))]
public static class Bonus {
    [Inject(nameof(Checkout.Quote), At.Return)]
    public static void Add(CallbackInfo<decimal> info) => info.ReturnValue += new Settings().Amount;
}
"""
    plugin = folder / "Plugin.cs"
    plugin.write_text(code, encoding="utf-8")
    build = ("dotnet", "build", "Consumer.csproj", "-c", "Release", "--disable-build-servers", "-m:1")
    run(*build)
    mods = folder / "mods"
    mods.mkdir()
    shutil.copy2(folder / "bin/Release/net11.0/Consumer.dll", mods)
    print("PASS generator bundled in NuGet and clean consumer build")
    plugin.write_text(code.replace("CallbackInfo<decimal>", "CallbackInfo<long>"), encoding="utf-8")
    if "ASA002" not in run(*build, success=False):
        raise RuntimeError("Analyzer missing from package")
    print("PASS packaged analyzer reported ASA002")
    before = SHOP.read_bytes()
    options = ("--mods", mods)
    plan = json.loads(run(cli, "plan", SHOP, *options, "--json"))
    assert plan["OriginalSha256"] == hashlib.sha256(before).hexdigest().upper()
    assert len(plan["Hooks"]) == 1 and plan["Hooks"][0]["Point"] == "Return"
    baseline = folder / "plan.json"
    baseline.write_text(json.dumps(plan), encoding="utf-8")
    audit = json.loads(run(cli, "audit", SHOP, *options, "--baseline", baseline, "--json",
                           "--html", "review.html"))
    assert audit["Status"] == "Ready" and audit["Sites"] and (folder / "review.html").is_file()
    drift = json.loads(run(cli, "audit", SHOP, "--baseline", baseline, "--json", success=False))
    assert drift["Status"] == "Review"
    run(cli, "weave", SHOP, "--baseline", baseline, "--out", "drifted", success=False)
    assert not (folder / "drifted").exists()
    print("PASS installed CLI audit, saved plan guard and HTML output")
    assert "total=20.00" in run(cli, "run", SHOP)
    assert "total=27.00" in run(cli, "run", SHOP, *options)
    assert "total=17.00" in run(cli, "run", SHOP, *options, "--", "2")
    print("PASS clean launch, plan, runtime, arguments")
    run(cli, "weave", SHOP, *options, "--out", "new")
    assert "total=27.00" in run("dotnet", "new/Shop.dll")
    assert json.loads((folder / "new/astra-plan.json").read_text(encoding="utf-8")) == plan
    run(cli, "weave", SHOP, *options, "--out", "new", success=False)
    assert "AM102" in run(cli, "weave", SHOP, *options, *options, "--out", "bad", success=False)
    assert not (folder / "bad").exists() and SHOP.read_bytes() == before
    print("PASS standalone export, no overwrite, failed batch produces no bundle, SHA-256 unchanged")

    # Keep a separate DLL for the earlier generator checks. Exercise the new
    # instance syntax through the packaged analyzer, weaver and installed tool.
    member_code = """using Astra.Mixin;
using Shop;
[Mixin(typeof(Checkout))]
public class Rewards {
    [Shadow("<Calls>k__BackingField")] private int calls;
    [Unique] private int count;
    [Unique] private int Next() => ++count;
    [Inject(nameof(Checkout.Quote), At.Return)]
    private void Add(CallbackInfo<decimal> info) {
        calls += Next();
        info.ReturnValue += calls;
    }
}
"""
    plugin.write_text(member_code, encoding="utf-8")
    run(*build)
    member = folder / "bin/Release/net11.0/Consumer.dll"
    assert "total=22.00 calls=2" in run(cli, "run", SHOP, "--mod", member)
    plugin.write_text(member_code.replace("[Unique] private int count", "[Unique, Shadow] private int count"),
                      encoding="utf-8")
    if "ASA009" not in run(*build, success=False):
        raise RuntimeError("Missing member analyzer")
    print("PASS packaged Shadow, Unique, instance callback and ASA009")
    soft = member_code.replace("[Mixin(typeof(Checkout))]", """public interface IReport { int Read(); }
[Mixin(typeof(Checkout)), MixinInterface(typeof(IReport), Prefix = "Report_")]""").replace(
        '[Shadow("<Calls>k__BackingField")]', '[Shadow("countV2", Aliases = new[] { "<Calls>k__BackingField" })]').replace(
        "[Unique] private int count;", """[Unique(Conflict = UniqueConflict.Rename)] private int count;
    private int Report_Read() => count;""")
    plugin.write_text(soft, encoding="utf-8")
    run(*build)
    check = json.loads(run(cli, "plan", SHOP, "--mod", member, "--json"))
    assert check["SchemaVersion"] == PLAN and check["Interfaces"][0]["Prefix"] == "Report_"
    assert any(m["Shadow"] and m["Shadow"]["PrimaryName"] == "countV2" for m in check["Members"])
    assert any(m["Unique"] and m["Name"] == "count" for m in check["Members"])
    assert "total=22.00 calls=2" in run(cli, "run", SHOP, "--mod", member)
    for diagnostic, old, changed in [("ASA024", '"countV2"', '"<Calls>k__BackingField"'),
                                     ("ASA025", "UniqueConflict.Rename", "(UniqueConflict)99"),
                                     ("ASA026", "int Report_Read", "int Other_Read")]:
        plugin.write_text(soft.replace(old, changed), encoding="utf-8")
        if diagnostic not in run(*build, success=False):
            raise RuntimeError(f"Missing packaged diagnostic {diagnostic}")
    print("PASS packaged aliases, Unique.Rename, prefixed interface, ASA024 to ASA026")

    extension_code = """using Astra.Mixin;
using Shop;
public interface IRate { decimal Cost(int n); }
[Mixin(typeof(Checkout)), MixinInterface]
public sealed class Pricing : IRate {
    public decimal Cost(int n) => n * 6m;
    [Overwrite("Quote")] private decimal Charge(int n) => Cost(n);
}
"""
    plugin.write_text(extension_code, encoding="utf-8")
    run(*build)
    assert "total=24.00 calls=0" in run(cli, "run", SHOP, "--mod", member)
    current = json.loads(run(cli, "plan", SHOP, "--mod", member, "--json"))
    assert current["Hooks"] == [] and current["Interfaces"][0]["Contract"] == "IRate"
    assert any(m["Kind"] == "Overwrite" for m in current["Members"])
    for diagnostic, source in (
        ("ASA011", extension_code.replace(" : IRate", "")),
        ("ASA012", extension_code.replace("[Overwrite(", "[Unique, Overwrite(")),
    ):
        plugin.write_text(source, encoding="utf-8")
        if diagnostic not in run(*build, success=False):
            raise RuntimeError(f"Missing packaged diagnostic {diagnostic}")
    print("PASS packaged MixinInterface and Overwrite without hooks, ASA011 and ASA012")

    lifecycle_code = """using Astra.Mixin;
using Shop;
[Mixin(typeof(Checkout))]
public class History {
    [Unique] private readonly System.Collections.Generic.List<int> entries = new();
    [Unique] private static int first = 3;
    [Inject(Constructors.Static, At.Return)]
    public static void Boot(CallbackInfo ci) => first++;
    [Inject(Constructors.Instance, At.Return)]
    private void Open(CallbackInfo ci) => entries.Add(first);
    [ModifyReturnValue(nameof(Checkout.Quote))]
    private decimal Add(decimal total) => total + entries[0];
}
"""
    plugin.write_text(lifecycle_code, encoding="utf-8")
    run(*build)
    current = json.loads(run(cli, "plan", SHOP, "--mod", member, "--json"))
    assert current["SchemaVersion"] == PLAN and len(current["Constructors"]) == 2
    assert "total=24.00 calls=1" in run(cli, "run", SHOP, "--mod", member)
    for diagnostic, source in (
        ("ASA013", lifecycle_code.replace("Constructors.Instance, At.Return", "Constructors.Instance, At.Head")),
        ("ASA014", lifecycle_code.replace("class History {", "class History { static History() { first++; }")),
    ):
        plugin.write_text(source, encoding="utf-8")
        if diagnostic not in run(*build, success=False):
            raise RuntimeError(f"Missing packaged diagnostic {diagnostic}")
    print("PASS packaged constructors and field initializers, ASA013 and ASA014")

    selection_code = """using Astra.Mixin;
using Shop;
[Mixin(typeof(Checkout))]
public static class Options {
    [Group("price", Min=1, Max=1)]
    [ModifyReturnValue("Quote", Require=0, Expect=1, Allow=1)]
    [AlsoTarget("GetQuote", ParameterTypes=new[] { typeof(int) })]
    public static decimal Add(decimal total) => total + 3;
}
"""
    plugin.write_text(selection_code, encoding="utf-8")
    run(*build)
    current = json.loads(run(cli, "plan", SHOP, "--mod", member, "--json"))
    assert len(current["Selections"]) == 2 and current["Groups"][0]["Matched"] == 1
    assert "total=23.00 calls=1" in run(cli, "run", SHOP, "--mod", member)
    for diagnostic, source in (
        ("ASA015", selection_code.replace("Require=0", "Require=2")),
        ("ASA016", selection_code.replace("Max=1", "Max=0")),
        ("ASA017", selection_code.replace("GetQuote", "Quote")),
    ):
        plugin.write_text(source, encoding="utf-8")
        if diagnostic not in run(*build, success=False):
            raise RuntimeError(f"Missing packaged diagnostic {diagnostic}")
    print("PASS installed Group and AlsoTarget, ASA015 to ASA017")

    api = folder / "api"
    api.mkdir()
    (api / "RuntimeUser.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework></PropertyGroup>
  <ItemGroup><PackageReference Include="Astra.Mixin.Runtime" Version="{VERSION}" /></ItemGroup>
</Project>""", encoding="utf-8")
    (api / "Program.cs").write_text("""using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using System.Linq;

var plan = MixinWeaver.Weave(new WeaveRequest(args[0], [args[1]], [args[2]]));
if (plan.Dependencies.Count != 3 || plan.Dependencies.Single(d => d.Woven).Image.Name != "Market.Pricing")
    return 11;
using var runtime = new MixinRuntime(plan);
return await runtime.RunAsync("4");
""", encoding="utf-8")
    market = ROOT / "samples/Market"
    release = Path("bin/Release/net11.0")
    promo = api / "Market.Promo.dll"
    shutil.copy2(market / "Promo" / release / promo.name, promo)
    run("dotnet", "build", "api/RuntimeUser.csproj", "-c", "Release", "--disable-build-servers", "-m:1")
    output = run("dotnet", api / release / "RuntimeUser.dll", market / "App" / release / "Market.App.dll",
                 promo, market / "Rules" / release)
    if output.strip() != "units=4 total=18":
        raise RuntimeError(output)
    print("PASS packaged Runtime and Weaver consumer, multi-assembly plan and execution")

    site = folder / "sites"
    site.mkdir()
    bakery = ROOT / "samples/Bakery" / release / "Bakery.dll"
    shutil.copy2(bakery, site / bakery.name)
    (site / "Promo.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Astra.Mixin" Version="{VERSION}" />
    <Reference Include="Bakery" HintPath="Bakery.dll" />
  </ItemGroup>
</Project>""", encoding="utf-8")
    example = (ROOT / "samples/BakeryPromo/Promotion.cs").read_text(encoding="utf-8")
    source = site / "Promotion.cs"
    source.write_text(example, encoding="utf-8")
    bake = ("dotnet", "build", "sites/Promo.csproj", "-c", "Release", "--disable-build-servers", "-m:1")
    run(*bake)
    result = run(cli, "run", bakery, "--mod", site / release / "Promo.dll")
    if "regular=5 offer=12 total=17" not in result:
        raise RuntimeError(result)
    source.write_text(example.replace("Shift = Shift.Before", "Cancellable = true"), encoding="utf-8")
    if "ASA006" not in run(*bake, success=False):
        raise RuntimeError("Packaged analyzer did not detect a cancellable observer")
    print("PASS packaged invocation and field selectors, Slice, ModifyArg, Redirect and ASA006")

    parcel = ROOT / "samples/Parcel"
    desk = parcel / "Desk" / release / "Parcel.Desk.dll"
    shutil.copy2(desk, site / desk.name)
    project = site / "Promo.csproj"
    project.write_text(project.read_text(encoding="utf-8").replace(
        'Include="Bakery" HintPath="Bakery.dll"', 'Include="Parcel.Desk" HintPath="Parcel.Desk.dll"'),
        encoding="utf-8")
    allowance = (parcel / "Allowance/Allowance.cs").read_text(encoding="utf-8")
    source.write_text(allowance, encoding="utf-8")
    run(*bake)
    result = run(cli, "run", desk, "--mod", site / release / "Promo.dll")
    if not result.strip().endswith("kg=4 amount=17 charges=1 quotes=1"):
        raise RuntimeError(result)
    for code, change in (
        ("ASA007", ("Func<Carrier, int, int> next", "Func<Carrier, long, int> next")),
        ("ASA008", ("int Limit(int amount)", "long Limit(int amount)")),
    ):
        source.write_text(allowance.replace(*change), encoding="utf-8")
        if code not in run(*bake, success=False):
            raise RuntimeError(f"Packaged analyzer did not emit {code}")
    print("PASS packaged wrapper, expression and variable transforms, ASA007 and ASA008")

    lab = ROOT / "samples/PrintLab"
    host = lab / "App" / release / "PrintLab.App.dll"
    shutil.copy2(host, site / host.name)
    project.write_text(project.read_text(encoding="utf-8").replace(
        'Include="Parcel.Desk" HintPath="Parcel.Desk.dll"', 'Include="PrintLab.App" HintPath="PrintLab.App.dll"'),
        encoding="utf-8")
    offer = (lab / "Offer/Offer.cs").read_text(encoding="utf-8")
    source.write_text(offer, encoding="utf-8")
    run(*bake)
    view, = json.loads(run(cli, "locals", host, "PrintLab.PrintDesk::Quote", "--json"))
    assert view["Locals"][0]["Supported"] and 0 in view["Sites"][-1]["Assigned"]
    result = run(cli, "run", host, "--mod", site / release / "Promo.dll")
    assert result.splitlines() == ["requested=8 credits=2 due=30", "copies=6 rate=5 total=30 calls=1"]
    for code, change in (
        ("ASA018", ("LocalCapture(0)", "LocalCapture(-1)")),
        ("ASA019", ("ref int rate", "int rate")),
    ):
        source.write_text(offer.replace(*change), encoding="utf-8")
        if code not in run(*bake, success=False):
            raise RuntimeError(f"Packaged analyzer did not emit {code}")
    print("PASS packaged locals, LocalCapture, ModifyArgs, ASA018 and ASA019")

    climb = ROOT / "samples/Climb"
    host = climb / "App" / release / "Climb.App.dll"
    shutil.copy2(host, site / host.name)
    project.write_text(project.read_text(encoding="utf-8").replace(
        'Include="PrintLab.App" HintPath="PrintLab.App.dll"', 'Include="Climb.App" HintPath="Climb.App.dll"'),
        encoding="utf-8")
    bonus = (climb / "Bonus/Bonus.cs").read_text(encoding="utf-8")
    event = (climb / "Event/Event.cs").read_text(encoding="utf-8")
    combined = bonus + "\n" + event[event.index("[Mixin("):]
    source.write_text(combined, encoding="utf-8")
    run(*bake)
    result = run(cli, "run", host, "--mod", site / release / "Promo.dll")
    assert result.strip() == "gems=5 saved=25 shown=55 rounds=1"
    for code, change in (
        ("ASA020", ("Func<ScoreCard, int[], int, int, int> next", "Func<ScoreCard, int[], int, long, int> next")),
        ("ASA021", ("int lane, int value", "short lane, int value")),
        ("ASA022", ("typeof(Round)", "typeof(int)")),
    ):
        source.write_text(combined.replace(*change), encoding="utf-8")
        if code not in run(*bake, success=False):
            raise RuntimeError(f"Packaged analyzer did not emit {code}")
    print("PASS packaged NewObject, ModifyArray, WrapMethod and ASA020 to ASA022")

    pulse = ROOT / "samples/Pulse"
    host = pulse / "App" / release / "Pulse.App.dll"
    shutil.copy2(host, site / host.name)
    project.write_text(project.read_text(encoding="utf-8").replace(
        'Include="Climb.App" HintPath="Climb.App.dll"', 'Include="Pulse.App" HintPath="Pulse.App.dll"'),
        encoding="utf-8")
    guard = (pulse / "Guard/Guard.cs").read_text(encoding="utf-8")
    tariff = (pulse / "Tariff/Tariff.cs").read_text(encoding="utf-8")
    source.write_text(guard + "\n" + tariff[tariff.index("[Mixin("):], encoding="utf-8")
    run(*bake)
    result = run(cli, "run", host, "--mod", site / release / "Promo.dll")
    assert result.strip() == "readings=6,30,-1,45 units=3,15 accepted=3"
    source.write_text(guard.replace("CallbackRef<int>", "CallbackRef<long>"), encoding="utf-8")
    if "ASA002" not in run(*bake, success=False):
        raise RuntimeError("Packaged analyzer did not reject the wrong CallbackRef type")
    print("PASS installed CallbackRef cancellation, readback and ASA002")

    signal = ROOT / "samples/Signal"
    host = signal / "App" / release / "Signal.App.dll"
    shutil.copy2(host, site / host.name)
    project.write_text(project.read_text(encoding="utf-8").replace(
        'Include="Pulse.App" HintPath="Pulse.App.dll"', 'Include="Signal.App" HintPath="Signal.App.dll"'),
        encoding="utf-8")
    rules = (signal / "Rules/SignalRules.cs").read_text(encoding="utf-8")
    source.write_text(rules, encoding="utf-8")
    run(*bake)
    result = run(cli, "run", host, "--mod", site / release / "Promo.dll")
    assert result.splitlines() == ["·scaled=4·check", "·scaled=10·check", "low=0 high=11"]
    source.write_text(rules.replace("JumpKind.Conditional", "JumpKind.Conditional, Shift = Shift.After"), encoding="utf-8")
    if "ASA005" not in run(*bake, success=False):
        raise RuntimeError("Packaged analyzer accepted an ambiguous post-branch observer")
    print("PASS installed Tail, Jump, Constant, AlsoAt, InvokeAssign, post-store capture and ASA005")

    coffee = ROOT / "samples/Roastery"
    host = coffee / "App" / release / "Roastery.App.dll"
    shutil.copy2(host, site / host.name)
    project.write_text(project.read_text(encoding="utf-8").replace(
        'Include="Signal.App" HintPath="Signal.App.dll"', 'Include="Roastery.App" HintPath="Roastery.App.dll"'),
        encoding="utf-8")
    rates = (coffee / "Rates/Rates.cs").read_text(encoding="utf-8")
    labels = (coffee / "Labels/Labels.cs").read_text(encoding="utf-8")
    joined = rates + "\n" + labels[labels.index("[Mixin("):]
    source.write_text(joined, encoding="utf-8")
    run(*bake)
    result = run(cli, "run", host, "--mod", site / release / "Promo.dll")
    assert result.splitlines() == ["beans=10 packing=3", "retail-gift total=15"]
    for code, change in (
        ("ASA027", ('nameof(Order.Label), "retail"', 'nameof(Order.Label), 1.0d')),
        ("ASA028", ("int[] totals, int index", "int[] totals, short index")),
    ):
        source.write_text(joined.replace(*change), encoding="utf-8")
        if code not in run(*bake, success=False):
            raise RuntimeError(f"Packaged analyzer did not emit {code}")
    print("PASS packaged typed locals and literals, field and array redirects, ASA027 and ASA028")

    studio = ROOT / "samples/Studio"
    studio_host = studio / "App" / release / "Studio.App.dll"
    slices = folder / "scoped plugin"
    slices.mkdir()
    handler = slices / "Markers.cs"
    shutil.copy2(studio / "Markers/Markers.cs", handler)
    scoped_project = slices / "Markers.csproj"
    scoped_project.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Astra.Mixin" Version="{VERSION}" />
    <Reference Include="Studio.App" HintPath="{escape(str(studio_host))}" Private="false" />
  </ItemGroup>
</Project>""", encoding="utf-8")
    build_scoped = ("dotnet", "build", scoped_project, "-c", "Release", "--source", feed,
                    "--disable-build-servers", "-m:1")
    run(*build_scoped)
    scope_plugin = slices / release / "Markers.dll"
    scope_args = (studio_host, "--mod", scope_plugin)
    scoped = json.loads(run(cli, "plan", *scope_args, "--json"))["Selections"][0]
    if [s["Id"] for s in scoped["Slices"]] != ["encore", "opening"] or scoped["Candidates"] != 3:
        raise RuntimeError("Installed CLI did not report named slices")
    if run(cli, "run", *scope_args).strip() != "played=6 marked=235":
        raise RuntimeError("Wrong scoped dispatch")
    handler.write_text(handler.read_text(encoding="utf-8").replace('Slice = "encore"', 'Slice = "unknown"'),
                       encoding="utf-8")
    if "ASA029" not in run(*build_scoped, success=False):
        raise RuntimeError("Missing named-slice diagnostic")
    print("PASS installed named slices, scoped selectors, CLI plan and ASA029")

    twin = ROOT / "samples/Twin"
    twin_host = twin / "App" / release / "Twin.App.dll"
    rules = folder / "twin plugin"
    rules.mkdir()
    project = rules / "Rules.csproj"
    project.write_text(scoped_project.read_text(encoding="utf-8").replace(
        escape(str(studio_host)), escape(str(twin_host))).replace("Studio.App", "Twin.App"), encoding="utf-8")
    source = rules / "Rules.cs"
    original = (twin / "Rules/Rules.cs").read_text(encoding="utf-8")
    source.write_text(original, encoding="utf-8")
    compile_rules = ("dotnet", "build", project, "-c", "Release", "--source", feed, "--disable-build-servers", "-m:1")
    run(*compile_rules)
    if run(cli, "run", twin_host, "--mod", rules / release / "Rules.dll").strip() != "north=10 south=19":
        raise RuntimeError("Wrong multi-target dispatch")
    for before, after, code in [("typeof(South)", "typeof(North)", "ASA030"),
                                ("Cancellable = true", "Cancellable = false", "ASA031")]:
        source.write_text(original.replace(before, after), encoding="utf-8")
        if code not in run(*compile_rules, success=False):
            raise RuntimeError(f"Missing {code}")
    print("PASS packaged multi-target rules, private static bridges, cancellation, ASA030 and ASA031")

    generic = ROOT / "samples/Generic"
    app = generic / "App" / release / "Generic.App.dll"
    plugin_dir = folder / "generic plugin"
    plugin_dir.mkdir()
    generic_project = plugin_dir / "Rules.csproj"
    generic_project.write_text(project.read_text(encoding="utf-8").replace(
        escape(str(twin_host)), escape(str(app))).replace("Twin.App", "Generic.App"), encoding="utf-8")
    code = plugin_dir / "Rules.cs"
    valid = (generic / "Rules/Rules.cs").read_text(encoding="utf-8")
    code.write_text(valid, encoding="utf-8")
    build_generic = ("dotnet", "build", generic_project, "-c", "Release", "--source", feed, "--disable-build-servers", "-m:1")
    run(*build_generic)
    if run(cli, "run", app, "--mod", plugin_dir / release / "Rules.dll").strip() != "boxes=8,red tags=A!,7,A cost=8,10 units=6":
        raise RuntimeError("Incorrect closed generic dispatch")
    code.write_text(valid.replace("typeof(string)", "typeof(string), typeof(int)", 1), encoding="utf-8")
    if "ASA033" not in run(*build_generic, success=False):
        raise RuntimeError("Missing generic arity diagnostic")
    print("PASS packaged closed generic rules and ASA033")

    beacon = ROOT / "samples/Beacon"
    display = beacon / "App" / release / "Beacon.App.dll"

    def build_beacon(name, host_reference):
        directory = folder / ("beacon " + name)
        directory.mkdir()
        project = directory / (name + ".csproj")
        reference = (f'<Reference Include="Beacon.App" HintPath="{escape(str(display))}" Private="false" />'
                     if host_reference else "")
        project.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Astra.Mixin" Version="{VERSION}" />
    {reference}
  </ItemGroup>
</Project>""", encoding="utf-8")
        code = directory / (name + ".cs")
        shutil.copy2(beacon / name / code.name, code)
        command = ("dotnet", "build", project, "-c", "Release", "--source", feed, "--disable-build-servers", "-m:1")
        run(*command)
        return directory / release / (name + ".dll"), command, code

    policy, _, _ = build_beacon("Policy", False)
    beacon_mod, beacon_build, rule_file = build_beacon("Rules", True)
    opts = (display, "--mod", beacon_mod, "--side", "client", "--flag", "kiosk",
            "--service", str(policy) + "::Beacon.DisplayService", "--config-plugin", str(policy) + "::Beacon.Maintenance")
    if run(cli, "run", *opts).strip() != "board=30 kiosk=25":
        raise RuntimeError("Contract-only service or config plugin did not run")
    decisions = json.loads(run(cli, "plan", *opts, "--json"))["Environment"]["Decisions"]
    if [d["Apply"] for d in decisions] != [False, True, False, False]:
        raise RuntimeError("Incorrect packaged environment decisions")
    rule_file.write_text(rule_file.read_text(encoding="utf-8").replace("MixinSide.Client", "(MixinSide)17"),
                         encoding="utf-8")
    if "ASA032" not in run(*beacon_build, success=False):
        raise RuntimeError("Missing invalid-side diagnostic")
    print("PASS installed planning service, config plugin, side gates, contract-only selector and ASA032")

    station = ROOT / "samples/Station"
    dev = station / "Dev" / release / "Station.App.dll"
    ship = station / "Ship" / release / "Station.App.dll"
    consumer = folder / "mapped plugin"
    consumer.mkdir()
    mapping = consumer / "ship.astra-map.json"
    shutil.copy2(station / "Promo/Promo.cs", consumer)
    shutil.copy2(station / "Promo" / mapping.name, mapping)
    project = consumer / "MapConsumer.csproj"
    project.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Astra.Mixin" Version="{VERSION}" />
    <Reference Include="Station.App" HintPath="{escape(str(dev))}" Private="false" />
    <AdditionalFiles Include="*.astra-map.json" />
  </ItemGroup>
</Project>""", encoding="utf-8")
    build_map = ("dotnet", "build", project, "-c", "Release", "--source", feed, "--disable-build-servers", "-m:1")
    run(*build_map)
    plugin = consumer / release / "MapConsumer.dll"
    if json.loads(run(cli, "refmap", plugin))["mod"] != "MapConsumer":
        raise RuntimeError("Generated refmap identity")
    if run(cli, "run", ship, "--mod", plugin, "--environment", "ship").strip() != "fare=16 code=102":
        raise RuntimeError("Mapped package consumer")
    # Older mtimes must not hide a removed, newly copied, or replaced mapping.
    original = mapping.read_text(encoding="utf-8")
    previous = mapping.stat().st_mtime_ns
    compiled = plugin.stat().st_mtime_ns
    run(*build_map)
    if compiled != plugin.stat().st_mtime_ns:
        raise RuntimeError("Unchanged maps caused a rebuild")
    mapping.unlink()
    run(*build_map)
    if "AM291" not in run(cli, "refmap", plugin, success=False):
        raise RuntimeError("Stale embedded refmap after removing the last input")
    shutil.copy2(station / "Promo" / mapping.name, mapping)
    run(*build_map)
    if json.loads(run(cli, "refmap", plugin))["environment"] != "ship":
        raise RuntimeError("New map ignored because of an older mtime")
    mapping.write_text(original.replace('"ship"', '"alternate"'), encoding="utf-8")
    os.utime(mapping, ns=(previous, previous))
    run(*build_map)
    if json.loads(run(cli, "refmap", plugin))["environment"] != "alternate":
        raise RuntimeError("Mapping change ignored because of an older mtime")
    duplicate = consumer / "another.astra-map.json"
    shutil.copy2(mapping, duplicate)
    if "ASG004" not in run(*build_map, success=False):
        raise RuntimeError("Missing duplicate mapping diagnostic")
    duplicate.unlink()
    mapping.write_text(mapping.read_text(encoding="utf-8").replace('"Rate"', '"Absent"'), encoding="utf-8")
    if "ASG005" not in run(*build_map, success=False):
        raise RuntimeError("Missing development field diagnostic")
    print("PASS installed refmap generator, deployment, ASG004 and ASG005")

    project = folder / "my first plugin"
    run(cli, "new", "team.first", "--out", project)
    profile = project / "profile.json"
    config = json.loads(profile.read_text(encoding="utf-8"))
    run(cli, "new", "team.other", "--out", project, success=False)
    run(cli, "new", "../wrong", "--out", "invalid", success=False)
    assert not (folder / "invalid").exists() and not list(folder.glob("*.stage-*"))
    run("dotnet", "build", project / "Plugin/Plugin.csproj", "-c", "Release", "--source", feed,
        "--disable-build-servers", "-m:1", "-warnaserror")
    entry = project / "Host" / release / "Pulse.App.dll"
    invoke = (cli, "run", entry, "--profile", profile)
    assert run(*invoke).strip() == "readings=4,13,2,18 units=1,17 accepted=4"
    config["features"] = []
    profile.write_text(json.dumps(config), encoding="utf-8")
    assert run(*invoke).strip() == "readings=3,12,1,17 units=1,17 accepted=4"
    config["plugins"].append("guard.json")
    config["features"] = ["bonus"]
    shutil.copy2(pulse / "Profiles/guard.json", project)
    shutil.copy2(pulse / "Guard" / release / "Pulse.Guard.dll", project)
    profile.write_text(json.dumps(config), encoding="utf-8")
    assert run(*invoke).strip() == "readings=4,11,-1,16 units=3,15 accepted=3"
    assert json.loads(run(cli, "resolve", profile, "--json"))["LoadOrder"] == ["pulse.guard", "team.first"]
    print("PASS installed new template, offline build, feature toggle, existing Pulse.Guard integration and no overwrite")

    receipt = ROOT / "samples/Receipt"
    app = receipt / "App" / release / "Receipt.App.dll"
    for part, source in (("Points", "NamedLine.cs"), ("Rules", "Ink.cs")):
        example = folder / part
        example.mkdir()
        reference = ""
        if part == "Rules":
            shutil.copy2(app, example)
            reference = '<Reference Include="Receipt.App" HintPath="Receipt.App.dll" Private="false" />'
        csproj = example / f"Receipt.{part}.csproj"
        csproj.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Astra.Mixin" Version="{VERSION}" />
    {reference}
  </ItemGroup>
</Project>""", encoding="utf-8")
        shutil.copy2(receipt / part / source, example)
        compile_example = ("dotnet", "build", csproj, "-c", "Release", "--source", feed,
                           "--disable-build-servers", "-m:1", "-warnaserror")
        run(*compile_example)
    options = ("--mod", folder / "Rules" / release / "Receipt.Rules.dll",
               "--point", str(folder / "Points" / release / "Receipt.Points.dll") + "::Receipt.Points.NamedLine")
    assert run(cli, "run", app, *options).strip() == "total=60 observed=1"
    # Move the chosen literal to the first call. An ordinal-only solution would now charge for paper.
    moved = folder / "reordered"
    moved.mkdir()
    project_file = moved / "Receipt.App.csproj"
    project_file.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <Version>{VERSION}</Version>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>""", encoding="utf-8")
    original = (receipt / "App/Program.cs").read_text(encoding="utf-8")
    changed = original.replace('Line(2, "paper") + Line(3, "ink")', 'Line(3, "ink") + Line(2, "paper")')
    assert changed != original
    (moved / "Program.cs").write_text(changed, encoding="utf-8")
    run("dotnet", "build", project_file, "-c", "Release", "--source", feed, "--disable-build-servers", "-m:1")
    first_line = moved / release / "Receipt.App.dll"
    assert run(cli, "run", first_line, *options).strip() == "total=60 observed=1"
    old_plan = run(cli, "plan", app, *options, "--json")
    baseline = folder / "receipt.json"
    baseline.write_text(old_plan, encoding="utf-8")
    changed_report = json.loads(run(cli, "audit", first_line, *options, "--baseline", baseline, "--json", success=False))
    assert changed_report["Status"] == "Review" and "AM164" in {f["Code"] for f in changed_report["Findings"]}
    print("PASS unchanged selector finds moved product and baseline reports the new offset")
    ink = folder / "Rules/Ink.cs"
    ink.write_text(ink.read_text(encoding="utf-8").replace("receipt.named", "Invalid ID"), encoding="utf-8")
    if "ASA023" not in run(*compile_example, success=False):
        raise RuntimeError("Expected ASA023 from the packaged analyzer")
    print("PASS installed CLI, contract-only selector, independently built rules and ASA023")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="astra-pack-") as tmp:
        verify(Path(tmp))
