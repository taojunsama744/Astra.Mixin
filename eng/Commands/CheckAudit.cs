namespace Astra.Build;

internal static class CheckAudit
{
    internal const string Description = "Verify saved plans, non-executing gates and the real CLI as a multi-assembly host.";

    internal static readonly Value ASSEMBLY_VERSION = BuildInfo.Properties.FindText("PropertyGroup/AssemblyVersion");

    internal static void Check(Value options, Value folder)
    {
        Value cli = (options["bundle"].HasValue ? Root / "cli" : Root / "src/Astra.Mixin.Cli" / BuildInfo.Release) / "Astra.Mixin.Cli.dll";

        Value Sample(Value project, Value name, Value bundled)
        {
            if (options["bundle"].HasValue)
            {
                return Root / "demo" / bundled / (name + ".dll");
            }
            return Root / "samples" / project / BuildInfo.Release / (name + ".dll");
        }

        Value desk = Sample("Parcel/Desk", "Parcel.Desk", "parcel");
        Value member = Sample("Parcel/Member", "Parcel.Member", "parcel/mods");
        Value allowance = Sample("Parcel/Allowance", "Parcel.Allowance", "parcel/mods");
        Value stats = folder / "PlanStats.dll";
        Copy(Sample("PlanStats", "PlanStats", "diagnostics"), stats);
        Value mods = Seq("--mod", member, "--mod", allowance);
        Value planArgs = Seq(["plan", desk, .. mods, "--json"]);

        Value Run(Value args, Value code = default)
        {
            if (code.IsNull) code = 0;
            Value p = Execute(Seq(["dotnet", .. args]), cwd: folder, timeout: 120);
            if (p["returncode"] != code)
            {
                throw Failure($"Expected {code}, got {p["returncode"]} for {args}\n{p["stdout"]}\n{p["stderr"]}");
            }
            return p;
        }

        Value Write(Value name, Value value)
        {
            Value path = folder / name;
            path.WriteText(value);
            return path;
        }

        Value Report(Value name, Value host, Value args, Value status = default)
        {
            if (status.IsNull) status = "Ready";
            Value path = folder / $"Audit-v{BuildInfo.Version}-{name}.html";
            Value code = Map(("Ready", 0), ("Blocked", 2), ("Review", 3))[status];
            Value output = Run(Seq([cli, "audit", host, .. args, "--json", "--html", path]), code: code);
            Value data = ParseJson(output["stdout"]);
            Require(data["Status"] == status, output["stdout"]);
            Value page = path.ReadText();
            Require((page.Has("<details") && !page.Has("<script") && page.Has("Content-Security-Policy")), "Unsafe HTML");
            if (options["reports"].HasValue)
            {
                options["reports"].MakeDirectory(parents: true, existOk: true);
                using (var dest = new NewFile(options["reports"] / path.Name))
                {
                    dest.Write(path.ReadBytes());
                }
            }
            return data;
        }

        Value Build(Value directory, Value name, Value source, Value plugin, Value symbols = default)
        {
            if (symbols.IsNull) symbols = "portable";
            Value project = folder / directory;
            project.MakeDirectory();
            Value refs = "";
            if (plugin.HasValue)
            {
                foreach (var @file in Seq(desk, cli.WithName("Astra.Mixin.dll")))
                {
                    refs += $"<Reference Include=\"{@file.Stem}\" HintPath={QuoteXml(AsText(@file))} Private=\"false\" />";
                }
            }
            Write(project / "Program.cs", source);
            Write(project / "Sample.csproj",
                $"<Project Sdk=\"Microsoft.NET.Sdk\">\n            <PropertyGroup><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>\n              <OutputType>{(plugin.HasValue ? "Library" : "Exe")}</OutputType>\n              <AssemblyVersion>{ASSEMBLY_VERSION}</AssemblyVersion><AssemblyName>{name}</AssemblyName>\n              <DebugType>{symbols}</DebugType>\n            </PropertyGroup><ItemGroup>{refs}</ItemGroup></Project>");
            Run(Seq("build", project, "-c", "Release", "--source", folder, "--disable-build-servers", "-m:1"));
            return project / BuildInfo.Release / (name + ".dll");
        }

        Value original = Run(Seq([cli, .. planArgs]))["stdout"];
        Value baseline = Write("saved plan.json", original);
        Value shared = Report("Shared", desk, Seq([.. mods, "--baseline", baseline]));
        Value notice = shared["Findings"].Single();
        Value chain = shared["Sites"].Single(s => s["Chain"].Length == 3);
        Require(
            shared["ComparedToBaseline"].HasValue && !chain["Conflict"].HasValue &&
            notice["Code"] == "AM188" && notice["Severity"] == "Info" &&
            notice["Target"] == chain["Target"] && notice["Offset"] == chain["Offset"] &&
            Collect(notice["Participants"].Select(p => Seq(p["Id"], p["Role"]))) ==
                Seq(Seq("parcel.member", "WrapOperation"), Seq("parcel.allowance", "WrapOperation"),
                    Seq("parcel.allowance", "ModifyExpressionValue")),
            "Expected an informational AM188 with both wrappers and the value transform in dispatch order");
        Value ready = folder / "ready";
        Run(Seq([cli, "weave", desk, .. mods, "--baseline", baseline, "--out", ready]));
        Require(ParseJson(original) == ParseJson((ready / "astra-plan.json").ReadText()), "Saved plan and export differ");
        Require(Run(Seq([cli, "run", desk, .. mods, "--baseline", ready / "astra-plan.json"]))["stdout"].Has("amount=14"),
            "Guarded launch failed");
        Run(Seq([cli, "audit", desk, .. mods, "--html", baseline]), code: 1);
        Require(baseline.ReadText() == original, "Output overwrote the baseline");
        Value invalid = Write("invalid.json", "{\"Host\":\"oops\"}");
        Value blocked = Run(Seq(cli, "audit", desk, "--baseline", invalid, "--json"), code: 2);
        Require(ParseJson(blocked["stdout"])["Findings"][0]["Code"] == "AM160", "Malformed plan accepted");

        // The assembly and the target type share a name. Keep the CLR type and its signatures intact.
        Value changed = ParseJson(original);
        changed.Set("Host", "Other<test>&Host");
        foreach (var (collection, key) in Seq(
            Seq("Hooks", "TargetAssembly"), Seq("Targets", "Assembly"), Seq("MixinTargets", "TargetAssembly"),
            Seq("Selections", "TargetAssembly"), Seq("Groups", "TargetAssembly")))
        {
            foreach (var item in changed[collection])
            {
                if (item[key] == "Parcel.Desk")
                {
                    item.Set(key, changed["Host"]);
                }
            }
        }
        foreach (var decision in changed["Environment"]["Decisions"])
        {
            if (decision["Candidate"]["TargetAssembly"] == "Parcel.Desk")
            {
                decision["Candidate"].Set("TargetAssembly", changed["Host"]);
            }
        }
        Value foreign = Write("unusual.json", Json(changed));
        Value wrongHost = Run(Seq([cli, "audit", desk, .. mods, "--baseline", foreign, "--html", "escaped.html", "--json"]), code: 2);
        Require(Collect(ParseJson(wrongHost["stdout"])["Findings"].Select(f => f["Code"])) == Seq("AM161", "AM188"),
            "The blocking foreign-host diagnostic must precede the shared expression notice");
        Value escaped = (folder / "escaped.html").ReadText();
        Require((escaped.Has("Other&lt;test&gt;&amp;Host") && !escaped.Has("Other<test>")), "Unescaped HTML value");
        Log("PASS baseline round-trip, compatible chains, guarded execution and no overwrite");

        // Only the source of the amount changes. Slot number, type, access and offset stay unchanged.
        Value source = (Root / "samples/Parcel/Desk/Program.cs").ReadText();
        Value upgraded = source.Replace("public int Charge(int kg)", "public int Estimate(int kg) => kg * 3;\n        public int Charge(int kg)").Replace("amount = carrier.Charge", "amount = carrier.Estimate");
        Value revised = Build("updated desk", "Parcel.Desk", upgraded, false);
        Value cap = Build(
            "cap", "Parcel.Limit",
            """
            using Parcel;
                    using Astra.Mixin;
                    [Mixin(typeof(Desk), Id="parcel.limit")] public static class Limit {
                        [ModifyVariable("Quote", 0, LocalAccess.Store)]
                        public static int Cap(int price) => Math.Min(price, 30);
                    }
            """,
            true);
        Value previous = Write("cap.json", Run(Seq(cli, "plan", desk, "--mod", cap, "--json"))["stdout"]);
        Value changes = Seq("--mod", cap, "--baseline", previous);
        Value drift = Report("Drift", revised, changes, status: "Review");
        Value issue = Collect(drift["Findings"].Where(x => x["Code"] == "AM165")).First();
        Require(
            (issue["Mod"] == "Parcel.Limit" && issue["Id"] == "parcel.limit" && issue["Handler"].Has("::Cap(") &&
                issue["Resolution"].Has("locals") &&
                issue["Participants"] == Seq()),
            "Expected the current binding without labeling it as a conflict");
        Value html = (folder / $"Audit-v{BuildInfo.Version}-Drift.html").ReadText();
        Require((html.Has("当前绑定") && html.Has("parcel.limit") && html.Has("candidate.json")), "Missing review instructions");
        Require(
            (issue["Before"].Has("::Charge(") && issue["After"].Has("::Estimate(") &&
                issue["Offset"] == ParseJson(previous.ReadText())["Hooks"][0]["Offsets"][0]),
            "Missing producer evidence");
        Require(Run(Seq(cli, "run", revised, "--mod", cap))["stdout"].Has("amount=12"), "Silent drift did not reproduce");
        Value stopped = Run(Seq([cli, "run", revised, .. changes]), code: 3);
        Require((!stopped["stdout"].HasValue && stopped["stderr"].Has("AM165") && stopped["stderr"].Has("parcel.limit") &&
                stopped["stderr"].Has("locals")),
            "Guarded launch lost binding guidance or ran the host");
        Run(Seq([cli, "weave", revised, .. changes, "--out", "unapproved"]), code: 3);
        Require(!(folder / "unapproved").Exists(), "Export left output after drift");
        Log("PASS changed producer at the same slot and offset, no launch or export after review");

        Value Redirect(Value name)
        {
            return Build(
                name, ("Parcel." + name),
                $"using Parcel;\n            using Astra.Mixin;\n            [Mixin(typeof(Desk), Id=\"parcel.{name.Lower()}\")] public static class {name} {{\n                [Redirect(\"Quote\", typeof(Carrier), \"Charge\")]\n                public static int Rate(Carrier c, int kg) => kg * 2;\n            }}",
                true);
        }

        Value competing = Seq([.. mods, "--mod", Redirect("Weekend"), "--mod", Redirect("Partner")]);
        Value conflict = Report("Conflict", desk, competing, status: "Blocked");
        Value site = Collect(conflict["Sites"].Where(s => s["Conflict"].HasValue)).First();
        Require(conflict["Findings"].Length == 2 &&
            conflict["Findings"].Single(f => f["Code"] == "AM188") == notice,
            "Competing redirects must not change the shared expression notice");
        issue = conflict["Findings"].Single(f => f["Code"] == "AM134");
        Require(
            (issue["Code"] == "AM134" && issue["Offset"] == site["Offset"] &&
                Distinct(issue["Participants"].Select(c => c["Id"])) == Distinct(Seq("parcel.weekend", "parcel.partner")) &&
                issue["Participants"].Length == 2 &&
                issue["Resolution"].Has("WrapOperation")),
            "compatible wrappers must be excluded from redirect claims");
        Require((site["Chain"].Length == 5 && Total(Collect(site["Chain"].Select(p => p["Point"] == "Redirect"))) == 2),
            "Missing redirect participants");
        Value rejected = Run(Seq([cli, "weave", desk, .. competing, "--out", "conflicting"]), code: 2);
        foreach (var name in Seq("Weekend", "Partner"))
        {
            Value location = $"Program.cs:5  [parcel.{name.Lower()}] {name}::Rate";
            Require((issue["Message"].Has(location) && rejected["stderr"].Has(location)), rejected["stderr"]);
        }
        Require(!(folder / "conflicting").Exists(), "Conflicting export left output");
        Log("PASS conflict participants, compatible neighbors and export refusal");

        // Two methods with the same name must be located by metadata token. The
        // return-value assignment and the first instruction deliberately differ.
        Value price = Build(
            "rate", "Rate",
            """
            using Astra.Mixin;
            using Parcel;
            [Mixin(typeof(Desk), Id="price.rate")] public static class Rate {
                public static int Apply(int n) => n;
                [Inject("Quote", At.Return)] public static void Apply(CallbackInfo<int> cb) {
                    if (cb.ReturnValue < 1) return;
                    cb.ReturnValue /= 2;
                }
            }
            """,
            true);
        Value fee = Build(
            "fee", "Fee",
            """
            using Astra.Mixin;
            using Parcel;
            [Mixin(typeof(Desk), Id="price.fee")] public static class Fee {
                [Inject("Quote", At.Return)] public static void Add(CallbackRef<int> cb) {
            #line 41 "X:/private/Author/加价&费用.cs"
                    cb.ReturnValue += 3;
                }
            }
            """,
            true, symbols: "embedded");
        Value replacement = Build(
            "fixed", "Fixed",
            """
            using Astra.Mixin;
            using Parcel;
            [Mixin(typeof(Desk), Id="price.fixed")] public sealed class Fixed {
                [Overwrite("Quote")] private int Cost(Carrier carrier, int kg) => 120;
            }
            """,
            true);
        shared = Seq(desk, "--mod", price, "--mod", fee);
        baseline = Run(Seq([cli, "plan", .. shared, "--json"]))["stdout"];
        Require((!baseline.Has("Program.cs") && !baseline.Has("费用.cs")), "symbols leaked into a plan");
        Value plain = Run(Seq([cli, "plan", .. shared]))["stdout"];
        Value strict = Run(Seq([cli, "run", .. shared, "--strict-returns"]), code: 2);
        Require(!strict["stdout"].HasValue, "blocked run invoked the game");
        Value pagePath = folder / "sources.html";
        Value output = Run(Seq([cli, "audit", .. shared, "--json", "--html", pagePath]));
        Value finding = ParseJson(output["stdout"])["Findings"].Single();
        foreach (var message in Seq(plain, strict["stderr"], finding["Message"]))
        {
            Require(
                (message.Has("Program.cs:7  [price.rate]") && message.Has("加价&费用.cs:41  [price.fee]") &&
                    !message.Has(AsText(folder)) &&
                    !message.Has("private/Author")),
                message);
        }
        Value page = pagePath.ReadText();
        Require((page.Has("加价&amp;费用.cs:41") && page.Has("Program.cs:7") && !page.Has("private/Author")), "source HTML");
        Require(finding["Participants"].All(p => !p["Member"].Has(".cs:")), "handler identity changed");
        Value exclusive = Seq(desk, "--mod", replacement, "--mod", price);
        Value error = Run(Seq([cli, "plan", .. exclusive]), code: 2)["stderr"];
        Require((error.Has("AM184") && error.Has("Program.cs:4  [price.fixed]") && error.Has("Program.cs:7  [price.rate]")), error);
        Log("PASS AM134, AM184 and AM187 portable and embedded source locations, overloads, redaction and HTML");

        Value pdb = price.WithSuffix(".pdb");
        Value saved = pdb.Rename(folder / "saved.pdb");
        foreach (var blob in Seq(Nil, Binary("broken"), replacement.WithSuffix(".pdb").ReadBytes()))
        {
            if (!blob.IsNull)
            {
                pdb.WriteBytes(blob);
            }
            error = Run(Seq([cli, "plan", .. shared, "--strict-returns"]), code: 2)["stderr"];
            Require((error.Has("AM187") && error.Has("price.rate") && !error.Has("Program.cs:") && error.Has("加价&费用.cs:41")), error);
            Require(Run(Seq([cli, "plan", .. shared, "--json"]))["stdout"] == baseline, "a PDB changed the plan");
        }
        Copy(saved, pdb);
        Require(Run(Seq([cli, "plan", .. shared]))["stdout"] == plain, "stale negative lookup");
        Value hidden = Build(
            "hidden", "Hidden",
            """
            using Astra.Mixin;
            using Parcel;
            [Mixin(typeof(Desk), Id="price.hidden")] public static class Hidden {
                [Inject("Quote", At.Return)] public static void Change(CallbackInfo<int> cb) {
                    if (cb.ReturnValue < 1) return;
            #line hidden
                    cb.ReturnValue += 2;
            #line default
                }
            }
            """,
            true);
        Value masked = Run(Seq(cli, "plan", desk, "--mod", hidden, "--mod", fee, "--strict-returns"), code: 2)["stderr"];
        Require((masked.Has("AM187") && masked.Has("price.hidden") && !masked.Has("Program.cs:") && masked.Has("加价&费用.cs:41")), masked);
        Log("PASS missing, damaged and mismatched sidecars, stable plans and no symbol file locks");

        // The actual product is a CLI host, a separate weaver, a runtime and two Cecil libraries.
        Value statsArgs = Seq("--mod", stats);
        Value outer = ParseJson(Run(Seq([cli, "plan", cli, .. statsArgs, "--json"]))["stdout"]);
        Require(
            (outer["Hooks"][0]["TargetAssembly"] == "Astra.Mixin.Weaver" &&
                outer["Dependencies"].Any(d => (d["Name"] == "Mono.Cecil" && !d["Woven"].HasValue))),
            "Wrong self-host target");
        Value export = folder / "instrumented";
        Run(Seq([cli, "weave", cli, .. statsArgs, "--out", export]));
        foreach (var cmd in Seq(Seq([cli, "run", cli, .. statsArgs, "--"]), Seq(export / cli.Name)))
        {
            Value nested = Run(Seq([.. cmd, .. planArgs]));
            Require((ParseJson(nested["stdout"]) == ParseJson(original) &&
                    nested["stderr"].Trim() == "[plan-stats] host=Parcel.Desk mods=2 hooks=4"),
                "Invalid nested output");
        }
        Log("PASS real CLI, separate weaver, netstandard Cecil dependency and intact JSON in memory and on disk");

        if (options["verifier"].HasValue)
        {
            Value installed = Collect(Reversed(Run(Seq("--list-runtimes"))["stdout"].Lines()).Where(line => line.StartsWith("Microsoft.NETCore.App 11."))).First();
            var (_, version, location) = installed.Split(" ", 2);
            Value runtime = FilePath(location.RemovePrefix("[").RemoveSuffix("]"));
            Execute(
                Seq(
                    options["verifier"].Resolve(), "-s", "System.Private.CoreLib", "-r", runtime / version / "*.dll",
                    "-r", export / "*.dll", export / "Astra.Mixin.Weaver.dll", export / "PlanStats.dll", "-c",
                    "--statistics"),
                check: true, timeout: 90);
        }
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", help: "test binaries inside a release archive", flag: true);
        parser.Add("--verifier", help: "optional ilverify executable");
        parser.Add("--reports", help: "copy HTML examples to a new or empty folder");
        using (var work = new Workspace(prefix: "astra-audit-"))
        {
            Check(parser.Parse(argv), FilePath(work));
        }
        return 0;
    }
}
