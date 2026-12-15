"""Verify saved plans, non-executing gates and the real CLI as a multi-assembly host."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
from xml.sax.saxutils import quoteattr
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]
BIN = Path("bin/Release/net11.0")
PROPS = ElementTree.parse(ROOT / "Directory.Build.props")
VERSION = PROPS.findtext("PropertyGroup/Version")
ASSEMBLY_VERSION = PROPS.findtext("PropertyGroup/AssemblyVersion")


def check(options, folder):
    cli = (ROOT / "cli" if options.bundle else ROOT / "src/Astra.Mixin.Cli" / BIN) / "Astra.Mixin.Cli.dll"

    def sample(project, name, bundled):
        if options.bundle:
            return ROOT / "demo" / bundled / (name + ".dll")
        return ROOT / "samples" / project / BIN / (name + ".dll")

    desk = sample("Parcel/Desk", "Parcel.Desk", "parcel")
    member = sample("Parcel/Member", "Parcel.Member", "parcel/mods")
    allowance = sample("Parcel/Allowance", "Parcel.Allowance", "parcel/mods")
    stats = folder / "PlanStats.dll"
    shutil.copyfile(sample("PlanStats", "PlanStats", "diagnostics"), stats)
    mods = ("--mod", member, "--mod", allowance)
    plan_args = ("plan", desk, *mods, "--json")

    def run(*args, code=0):
        p = subprocess.run(["dotnet", *args], cwd=folder, text=True, encoding="utf-8",
                           capture_output=True, timeout=120)
        if p.returncode != code:
            raise RuntimeError(f"Expected {code}, got {p.returncode} for {args}\n{p.stdout}\n{p.stderr}")
        return p

    def require(ok, message):
        if not ok:
            raise RuntimeError(message)

    def write(name, value):
        path = folder / name
        path.write_text(value, encoding="utf-8")
        return path

    def report(name, host, *args, status="Ready"):
        path = folder / f"Audit-v{VERSION}-{name}.html"
        code = {"Ready": 0, "Blocked": 2, "Review": 3}[status]
        output = run(cli, "audit", host, *args, "--json", "--html", path, code=code)
        data = json.loads(output.stdout)
        require(data["Status"] == status, output.stdout)
        page = path.read_text(encoding="utf-8")
        require("<details" in page and "<script" not in page and "Content-Security-Policy" in page, "Unsafe HTML")
        if options.reports:
            options.reports.mkdir(parents=True, exist_ok=True)
            with (options.reports / path.name).open("xb") as dest:
                dest.write(path.read_bytes())
        return data

    def build(directory, name, source, plugin, symbols="portable"):
        project = folder / directory
        project.mkdir()
        refs = ""
        if plugin:
            for file in (desk, cli.with_name("Astra.Mixin.dll")):
                refs += f'<Reference Include="{file.stem}" HintPath={quoteattr(str(file))} Private="false" />'
        write(project / "Program.cs", source)
        write(project / "Sample.csproj", f"""<Project Sdk="Microsoft.NET.Sdk">
            <PropertyGroup><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>
              <OutputType>{"Library" if plugin else "Exe"}</OutputType>
              <AssemblyVersion>{ASSEMBLY_VERSION}</AssemblyVersion><AssemblyName>{name}</AssemblyName>
              <DebugType>{symbols}</DebugType>
            </PropertyGroup><ItemGroup>{refs}</ItemGroup></Project>""")
        run("build", project, "-c", "Release", "--source", folder, "--disable-build-servers", "-m:1")
        return project / BIN / (name + ".dll")

    original = run(cli, *plan_args).stdout
    baseline = write("saved plan.json", original)
    shared = report("Shared", desk, *mods, "--baseline", baseline)
    require(shared["ComparedToBaseline"] and shared["Findings"] == [] and any(len(s["Chain"]) == 3 and not s["Conflict"]
            for s in shared["Sites"]), "Legal wrappers were flagged")
    ready = folder / "ready"
    run(cli, "weave", desk, *mods, "--baseline", baseline, "--out", ready)
    require(json.loads(original) == json.loads((ready / "astra-plan.json").read_text(encoding="utf-8")),
            "Saved plan and export differ")
    require("amount=14" in run(cli, "run", desk, *mods, "--baseline", ready / "astra-plan.json").stdout,
            "Guarded launch failed")
    run(cli, "audit", desk, *mods, "--html", baseline, code=1)
    require(baseline.read_text(encoding="utf-8") == original, "Output overwrote the baseline")
    invalid = write("invalid.json", '{"Host":"oops"}')
    blocked = run(cli, "audit", desk, "--baseline", invalid, "--json", code=2)
    require(json.loads(blocked.stdout)["Findings"][0]["Code"] == "AM160", "Malformed plan accepted")
    # The assembly and the target type share a name. Keep the CLR type and its signatures intact.
    changed = json.loads(original)
    changed["Host"] = "Other<test>&Host"
    for collection, key in (("Hooks", "TargetAssembly"), ("Targets", "Assembly"),
                            ("MixinTargets", "TargetAssembly"), ("Selections", "TargetAssembly"),
                            ("Groups", "TargetAssembly")):
        for item in changed[collection]:
            if item[key] == "Parcel.Desk":
                item[key] = changed["Host"]
    for decision in changed["Environment"]["Decisions"]:
        if decision["Candidate"]["TargetAssembly"] == "Parcel.Desk":
            decision["Candidate"]["TargetAssembly"] = changed["Host"]
    foreign = write("unusual.json", json.dumps(changed))
    wrong_host = run(cli, "audit", desk, *mods, "--baseline", foreign, "--html", "escaped.html", "--json", code=2)
    require(json.loads(wrong_host.stdout)["Findings"][0]["Code"] == "AM161", "Expected a valid foreign plan")
    escaped = (folder / "escaped.html").read_text(encoding="utf-8")
    require("Other&lt;test&gt;&amp;Host" in escaped and "Other<test>" not in escaped, "Unescaped HTML value")
    print("PASS baseline round-trip, compatible chains, guarded execution and no overwrite")

    # Only the source of the amount changes. Slot number, type, access and offset stay unchanged.
    source = (ROOT / "samples/Parcel/Desk/Program.cs").read_text(encoding="utf-8")
    upgraded = source.replace("public int Charge(int kg)", "public int Estimate(int kg) => kg * 3;\n"
                              "        public int Charge(int kg)").replace("amount = carrier.Charge", "amount = carrier.Estimate")
    revised = build("updated desk", "Parcel.Desk", upgraded, False)
    cap = build("cap", "Parcel.Limit", """using Parcel;
        using Astra.Mixin;
        [Mixin(typeof(Desk), Id="parcel.limit")] public static class Limit {
            [ModifyVariable("Quote", 0, LocalAccess.Store)]
            public static int Cap(int price) => Math.Min(price, 30);
        }""", True)
    previous = write("cap.json", run(cli, "plan", desk, "--mod", cap, "--json").stdout)
    changes = ("--mod", cap, "--baseline", previous)
    drift = report("Drift", revised, *changes, status="Review")
    issue = next(x for x in drift["Findings"] if x["Code"] == "AM165")
    require(issue["Mod"] == "Parcel.Limit" and issue["Id"] == "parcel.limit" and
            "::Cap(" in issue["Handler"] and "locals" in issue["Resolution"] and issue["Participants"] == [],
            "Expected the current binding without labeling it as a conflict")
    html = (folder / f"Audit-v{VERSION}-Drift.html").read_text(encoding="utf-8")
    require("当前绑定" in html and "parcel.limit" in html and "candidate.json" in html, "Missing review instructions")
    require("::Charge(" in issue["Before"] and "::Estimate(" in issue["After"] and
            issue["Offset"] == json.loads(previous.read_text(encoding="utf-8"))["Hooks"][0]["Offsets"][0],
            "Missing producer evidence")
    require("amount=12" in run(cli, "run", revised, "--mod", cap).stdout, "Silent drift did not reproduce")
    stopped = run(cli, "run", revised, *changes, code=3)
    require(not stopped.stdout and "AM165" in stopped.stderr and "parcel.limit" in stopped.stderr
            and "locals" in stopped.stderr, "Guarded launch lost binding guidance or ran the host")
    run(cli, "weave", revised, *changes, "--out", "unapproved", code=3)
    require(not (folder / "unapproved").exists(), "Export left output after drift")
    print("PASS changed producer at the same slot and offset, no launch or export after review")

    def redirect(name):
        return build(name, "Parcel." + name, f"""using Parcel;
            using Astra.Mixin;
            [Mixin(typeof(Desk), Id="parcel.{name.lower()}")] public static class {name} {{
                [Redirect("Quote", typeof(Carrier), "Charge")]
                public static int Rate(Carrier c, int kg) => kg * 2;
            }}""", True)

    competing = (*mods, "--mod", redirect("Weekend"), "--mod", redirect("Partner"))
    conflict = report("Conflict", desk, *competing, status="Blocked")
    site = next(s for s in conflict["Sites"] if s["Conflict"])
    issue, = conflict["Findings"]
    require(issue["Code"] == "AM134" and issue["Offset"] == site["Offset"] and
            {c["Id"] for c in issue["Participants"]} == {"parcel.weekend", "parcel.partner"}
            and len(issue["Participants"]) == 2 and "WrapOperation" in issue["Resolution"],
            "compatible wrappers must be excluded from redirect claims")
    require(len(site["Chain"]) == 5 and sum(p["Point"] == "Redirect" for p in site["Chain"]) == 2,
            "Missing redirect participants")
    rejected = run(cli, "weave", desk, *competing, "--out", "conflicting", code=2)
    for name in ("Weekend", "Partner"):
        location = f"Program.cs:5  [parcel.{name.lower()}] {name}::Rate"
        require(location in issue["Message"] and location in rejected.stderr, rejected.stderr)
    require(not (folder / "conflicting").exists(), "Conflicting export left output")
    print("PASS conflict participants, compatible neighbors and export refusal")

    # Two methods with the same name must be located by metadata token. The
    # return-value assignment and the first instruction deliberately differ.
    price = build("rate", "Rate", """using Astra.Mixin;
using Parcel;
[Mixin(typeof(Desk), Id="price.rate")] public static class Rate {
    public static int Apply(int n) => n;
    [Inject("Quote", At.Return)] public static void Apply(CallbackInfo<int> cb) {
        if (cb.ReturnValue < 1) return;
        cb.ReturnValue /= 2;
    }
}""", True)
    fee = build("fee", "Fee", """using Astra.Mixin;
using Parcel;
[Mixin(typeof(Desk), Id="price.fee")] public static class Fee {
    [Inject("Quote", At.Return)] public static void Add(CallbackRef<int> cb) {
#line 41 "X:/private/Author/加价&费用.cs"
        cb.ReturnValue += 3;
    }
}""", True, symbols="embedded")
    replacement = build("fixed", "Fixed", """using Astra.Mixin;
using Parcel;
[Mixin(typeof(Desk), Id="price.fixed")] public sealed class Fixed {
    [Overwrite("Quote")] private int Cost(Carrier carrier, int kg) => 120;
}""", True)
    shared = (desk, "--mod", price, "--mod", fee)
    baseline = run(cli, "plan", *shared, "--json").stdout
    require("Program.cs" not in baseline and "费用.cs" not in baseline, "symbols leaked into a plan")
    plain = run(cli, "plan", *shared).stdout
    strict = run(cli, "run", *shared, "--strict-returns", code=2)
    require(not strict.stdout, "blocked run invoked the game")
    page_path = folder / "sources.html"
    output = run(cli, "audit", *shared, "--json", "--html", page_path)
    finding, = json.loads(output.stdout)["Findings"]
    for message in [plain, strict.stderr, finding["Message"]]:
        require("Program.cs:7  [price.rate]" in message and "加价&费用.cs:41  [price.fee]" in message and
                str(folder) not in message and "private/Author" not in message, message)
    page = page_path.read_text(encoding="utf-8")
    require("加价&amp;费用.cs:41" in page and "Program.cs:7" in page and "private/Author" not in page, "source HTML")
    require(all(".cs:" not in p["Member"] for p in finding["Participants"]), "handler identity changed")
    exclusive = (desk, "--mod", replacement, "--mod", price)
    error = run(cli, "plan", *exclusive, code=2).stderr
    require("AM184" in error and "Program.cs:4  [price.fixed]" in error and
            "Program.cs:7  [price.rate]" in error, error)
    print("PASS AM134, AM184 and AM187 portable and embedded source locations, overloads, redaction and HTML")

    pdb = price.with_suffix(".pdb")
    saved = pdb.rename(folder / "saved.pdb")
    for blob in (None, b"broken", replacement.with_suffix(".pdb").read_bytes()):
        if blob is not None:
            pdb.write_bytes(blob)
        error = run(cli, "plan", *shared, "--strict-returns", code=2).stderr
        require("AM187" in error and "price.rate" in error and "Program.cs:" not in error and
                "加价&费用.cs:41" in error, error)
        require(run(cli, "plan", *shared, "--json").stdout == baseline, "a PDB changed the plan")
    shutil.copyfile(saved, pdb)
    require(run(cli, "plan", *shared).stdout == plain, "stale negative lookup")
    hidden = build("hidden", "Hidden", """using Astra.Mixin;
using Parcel;
[Mixin(typeof(Desk), Id="price.hidden")] public static class Hidden {
    [Inject("Quote", At.Return)] public static void Change(CallbackInfo<int> cb) {
        if (cb.ReturnValue < 1) return;
#line hidden
        cb.ReturnValue += 2;
#line default
    }
}""", True)
    masked = run(cli, "plan", desk, "--mod", hidden, "--mod", fee, "--strict-returns", code=2).stderr
    require("AM187" in masked and "price.hidden" in masked and "Program.cs:" not in masked and
            "加价&费用.cs:41" in masked, masked)
    print("PASS missing, damaged and mismatched sidecars, stable plans and no symbol file locks")

    # The actual product is a CLI host, a separate weaver, a runtime and two Cecil libraries.
    stats_args = ("--mod", stats)
    outer = json.loads(run(cli, "plan", cli, *stats_args, "--json").stdout)
    require(outer["Hooks"][0]["TargetAssembly"] == "Astra.Mixin.Weaver" and
            any(d["Name"] == "Mono.Cecil" and not d["Woven"] for d in outer["Dependencies"]),
            "Wrong self-host target")
    export = folder / "instrumented"
    run(cli, "weave", cli, *stats_args, "--out", export)
    for cmd in [(cli, "run", cli, *stats_args, "--"), (export / cli.name,)]:
        nested = run(*cmd, *plan_args)
        require(json.loads(nested.stdout) == json.loads(original) and
                nested.stderr.strip() == "[plan-stats] host=Parcel.Desk mods=2 hooks=4", "Invalid nested output")
    print("PASS real CLI, separate weaver, netstandard Cecil dependency and intact JSON in memory and on disk")

    if options.verifier:
        installed = next(line for line in reversed(run("--list-runtimes").stdout.splitlines())
                         if line.startswith("Microsoft.NETCore.App 11."))
        _, version, location = installed.split(" ", 2)
        runtime = Path(location.removeprefix("[").removesuffix("]"))
        subprocess.run([options.verifier.resolve(), "-s", "System.Private.CoreLib", "-r", runtime / version / "*.dll",
                        "-r", export / "*.dll", export / "Astra.Mixin.Weaver.dll", export / "PlanStats.dll",
                        "-c", "--statistics"], check=True, timeout=90)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", action="store_true", help="test binaries inside a release archive")
    parser.add_argument("--verifier", type=Path, help="optional ilverify executable")
    parser.add_argument("--reports", type=Path, help="copy HTML examples to a new or empty folder")
    with tempfile.TemporaryDirectory(prefix="astra-audit-") as work:
        check(parser.parse_args(), Path(work))
