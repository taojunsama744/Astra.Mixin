namespace Astra.Build;

internal static class CheckPackages
{
    internal const string Description = "Run after Release build + pack. Tests actual nupkgs in a fresh, offline NuGet cache.";

    internal static readonly Value PACKAGES = Root / "artifacts/packages";
    internal static readonly Value SHOP = Root / "samples/Shop/bin/Release/net11.0/Shop.dll";

    internal static void Verify(Value folder)
    {
        Value env = Merge(Variables(),
            Map(
                ("NUGET_PACKAGES", AsText(folder / "fresh-packages")), ("DOTNET_CLI_HOME", AsText(folder / "home")),
                ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"), ("DOTNET_NOLOGO", "1"),
                ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "1")));

        Value Run(Value cmd, Value success = default)
        {
            if (success.IsNull) success = true;
            Value proc = Execute(cmd, cwd: folder, env: env, timeout: 100, merge: true);
            if ((proc["returncode"] == 0) != success)
            {
                throw Failure($"{cmd}: exit {proc["returncode"]}\n{proc["stdout"]}");
            }
            return proc["stdout"];
        }

        Value feed = folder / "packages";
        feed.MakeDirectory();
        foreach (var name in Seq("Astra.Mixin", "Astra.Mixin.Cli", "Astra.Mixin.Weaver", "Astra.Mixin.Runtime"))
        {
            Copy(PACKAGES / $"{name}.{BuildInfo.Version}.nupkg", feed);
        }
        Value cache = FilePath(Variables().Get("NUGET_PACKAGES", Home / ".nuget/packages"));
        Copy(cache / "mono.cecil/0.11.6/mono.cecil.0.11.6.nupkg", feed);

        Value config = folder / "NuGet.Config";
        config.WriteText((("<configuration><packageSources><clear/><add key=\"local\" value=\"" + XmlEscape(AsText(feed))) + "\"/></packageSources></configuration>"));
        Run(Seq(
                "dotnet", "tool", "install", "Astra.Mixin.Cli", "--version", BuildInfo.Version, "--tool-path", "tools",
                "--configfile", config));
        Value cli = folder / "tools" / (OsName == "nt" ? "astra-mixin.exe" : "astra-mixin");
        if (!Run(Seq(cli, "--help")).Has($"Astra Mixin {BuildInfo.Version} "))
        {
            throw Failure("CLI and package versions differ");
        }
        Log("PASS local dotnet tool install");
        Copy(SHOP, folder / "Shop.dll");
        (folder / "Consumer.csproj").WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Astra.Mixin\" Version=\"{BuildInfo.Version}\" />\n    <Reference Include=\"Shop\" HintPath=\"Shop.dll\" />\n  </ItemGroup>\n</Project>");
        Value code =
            """
            using Astra.Mixin;
            using Shop;
            [GenerateMixin] public class ValueSource { public int Amount => 7; }
            [AddMixin(typeof(ValueSource))] public partial class Settings { }
            [Mixin(typeof(Checkout))]
            public static class Bonus {
                [Inject(nameof(Checkout.Quote), At.Return)]
                public static void Add(CallbackInfo<decimal> info) => info.ReturnValue += new Settings().Amount;
            }

            """;
        Value plugin = folder / "Plugin.cs";
        plugin.WriteText(code);
        Value build = Seq("dotnet", "build", "Consumer.csproj", "-c", "Release", "--disable-build-servers", "-m:1");
        Run(build);
        Value mods = folder / "mods";
        mods.MakeDirectory();
        Copy(folder / "bin/Release/net11.0/Consumer.dll", mods);
        Log("PASS generator bundled in NuGet and clean consumer build");
        plugin.WriteText(code.Replace("CallbackInfo<decimal>", "CallbackInfo<long>"));
        if (!Run(build, success: false).Has("ASA002"))
        {
            throw Failure("Analyzer missing from package");
        }
        Log("PASS packaged analyzer reported ASA002");
        Value before = SHOP.ReadBytes();
        Value options = Seq("--mods", mods);
        Value plan = ParseJson(Run(Seq([cli, "plan", SHOP, .. options, "--json"])));
        Assert(plan["OriginalSha256"] == Hash(before).Upper());
        Assert((plan["Hooks"].Length == 1 && plan["Hooks"][0]["Point"] == "Return"));
        Value baseline = folder / "plan.json";
        baseline.WriteText(Json(plan));
        Value audit = ParseJson(Run(Seq([cli, "audit", SHOP, .. options, "--baseline", baseline, "--json", "--html", "review.html"])));
        Assert((audit["Status"] == "Ready" && audit["Sites"].HasValue && (folder / "review.html").IsFile()));
        Value drift = ParseJson(Run(Seq(cli, "audit", SHOP, "--baseline", baseline, "--json"), success: false));
        Assert(drift["Status"] == "Review");
        Run(Seq(cli, "weave", SHOP, "--baseline", baseline, "--out", "drifted"), success: false);
        Assert(!(folder / "drifted").Exists());
        Log("PASS installed CLI audit, saved plan guard and HTML output");
        Assert(Run(Seq(cli, "run", SHOP)).Has("total=20.00"));
        Assert(Run(Seq([cli, "run", SHOP, .. options])).Has("total=27.00"));
        Assert(Run(Seq([cli, "run", SHOP, .. options, "--", "2"])).Has("total=17.00"));
        Log("PASS clean launch, plan, runtime, arguments");
        Run(Seq([cli, "weave", SHOP, .. options, "--out", "new"]));
        Assert(Run(Seq("dotnet", "new/Shop.dll")).Has("total=27.00"));
        Assert(ParseJson((folder / "new/astra-plan.json").ReadText()) == plan);
        Run(Seq([cli, "weave", SHOP, .. options, "--out", "new"]), success: false);
        Assert(Run(Seq([cli, "weave", SHOP, .. options, .. options, "--out", "bad"]), success: false).Has("AM102"));
        Assert((!(folder / "bad").Exists() && SHOP.ReadBytes() == before));
        Log("PASS standalone export, no overwrite, failed batch produces no bundle, SHA-256 unchanged");

        // Keep a separate DLL for the earlier generator checks. Exercise the new
        // instance syntax through the packaged analyzer, weaver and installed tool.
        Value memberCode =
            """
            using Astra.Mixin;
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

            """;
        plugin.WriteText(memberCode);
        Run(build);
        Value member = folder / "bin/Release/net11.0/Consumer.dll";
        Assert(Run(Seq(cli, "run", SHOP, "--mod", member)).Has("total=22.00 calls=2"));
        plugin.WriteText(memberCode.Replace("[Unique] private int count", "[Unique, Shadow] private int count"));
        if (!Run(build, success: false).Has("ASA009"))
        {
            throw Failure("Missing member analyzer");
        }
        Log("PASS packaged Shadow, Unique, instance callback and ASA009");
        Value soft = memberCode.Replace("[Mixin(typeof(Checkout))]",
            """
            public interface IReport { int Read(); }
            [Mixin(typeof(Checkout)), MixinInterface(typeof(IReport), Prefix = "Report_")]
            """).Replace("[Shadow(\"<Calls>k__BackingField\")]",
            "[Shadow(\"countV2\", Aliases = new[] { \"<Calls>k__BackingField\" })]").Replace("[Unique] private int count;",
            """
            [Unique(Conflict = UniqueConflict.Rename)] private int count;
                private int Report_Read() => count;
            """);
        plugin.WriteText(soft);
        Run(build);
        Value check = ParseJson(Run(Seq(cli, "plan", SHOP, "--mod", member, "--json")));
        Assert((check["SchemaVersion"] == CheckFreeze.PlanSchema && check["Interfaces"][0]["Prefix"] == "Report_"));
        Assert(check["Members"].Any(m => (m["Shadow"].HasValue && m["Shadow"]["PrimaryName"] == "countV2")));
        Assert(check["Members"].Any(m => (m["Unique"].HasValue && m["Name"] == "count")));
        Assert(Run(Seq(cli, "run", SHOP, "--mod", member)).Has("total=22.00 calls=2"));
        Value source = default;
        foreach (var (diagnostic, old, badName) in Seq(
            Seq("ASA024", "\"countV2\"", "\"<Calls>k__BackingField\""),
            Seq("ASA025", "UniqueConflict.Rename", "(UniqueConflict)99"),
            Seq("ASA026", "int Report_Read", "int Other_Read")))
        {
            plugin.WriteText(soft.Replace(old, badName));
            if (!Run(build, success: false).Has(diagnostic))
            {
                throw Failure($"Missing packaged diagnostic {diagnostic}");
            }
        }
        Log("PASS packaged aliases, Unique.Rename, prefixed interface, ASA024 to ASA026");

        Value extensionCode =
            """
            using Astra.Mixin;
            using Shop;
            public interface IRate { decimal Cost(int n); }
            [Mixin(typeof(Checkout)), MixinInterface]
            public sealed class Pricing : IRate {
                public decimal Cost(int n) => n * 6m;
                [Overwrite("Quote")] private decimal Charge(int n) => Cost(n);
            }

            """;
        plugin.WriteText(extensionCode);
        Run(build);
        Assert(Run(Seq(cli, "run", SHOP, "--mod", member)).Has("total=24.00 calls=0"));
        Value current = ParseJson(Run(Seq(cli, "plan", SHOP, "--mod", member, "--json")));
        Assert((current["Hooks"] == Seq() && current["Interfaces"][0]["Contract"] == "IRate"));
        Assert(current["Members"].Any(m => m["Kind"] == "Overwrite"));
        foreach (var item168 in Seq(Seq("ASA011", extensionCode.Replace(" : IRate", "")),
            Seq("ASA012", extensionCode.Replace("[Overwrite(", "[Unique, Overwrite("))))
        {
            (Value diagnostic, source) = item168;
            plugin.WriteText(source);
            if (!Run(build, success: false).Has(diagnostic))
            {
                throw Failure($"Missing packaged diagnostic {diagnostic}");
            }
        }
        Log("PASS packaged MixinInterface and Overwrite without hooks, ASA011 and ASA012");

        Value lifecycleCode =
            """
            using Astra.Mixin;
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

            """;
        plugin.WriteText(lifecycleCode);
        Run(build);
        current = ParseJson(Run(Seq(cli, "plan", SHOP, "--mod", member, "--json")));
        Assert((current["SchemaVersion"] == CheckFreeze.PlanSchema && current["Constructors"].Length == 2));
        Assert(Run(Seq(cli, "run", SHOP, "--mod", member)).Has("total=24.00 calls=1"));
        foreach (var item196 in Seq(Seq("ASA013", lifecycleCode.Replace("Constructors.Instance, At.Return", "Constructors.Instance, At.Head")),
            Seq("ASA014", lifecycleCode.Replace("class History {", "class History { static History() { first++; }"))))
        {
            (Value diagnostic, source) = item196;
            plugin.WriteText(source);
            if (!Run(build, success: false).Has(diagnostic))
            {
                throw Failure($"Missing packaged diagnostic {diagnostic}");
            }
        }
        Log("PASS packaged constructors and field initializers, ASA013 and ASA014");

        Value selectionCode =
            """
            using Astra.Mixin;
            using Shop;
            [Mixin(typeof(Checkout))]
            public static class Options {
                [Group("price", Min=1, Max=1)]
                [ModifyReturnValue("Quote", Require=0, Expect=1, Allow=1)]
                [AlsoTarget("GetQuote", ParameterTypes=new[] { typeof(int) })]
                public static decimal Add(decimal total) => total + 3;
            }

            """;
        plugin.WriteText(selectionCode);
        Run(build);
        current = ParseJson(Run(Seq(cli, "plan", SHOP, "--mod", member, "--json")));
        Assert((current["Selections"].Length == 2 && current["Groups"][0]["Matched"] == 1));
        Assert(Run(Seq(cli, "run", SHOP, "--mod", member)).Has("total=23.00 calls=1"));
        foreach (var item220 in Seq(
            Seq("ASA015", selectionCode.Replace("Require=0", "Require=2")),
            Seq("ASA016", selectionCode.Replace("Max=1", "Max=0")),
            Seq("ASA017", selectionCode.Replace("GetQuote", "Quote"))))
        {
            (Value diagnostic, source) = item220;
            plugin.WriteText(source);
            if (!Run(build, success: false).Has(diagnostic))
            {
                throw Failure($"Missing packaged diagnostic {diagnostic}");
            }
        }
        Log("PASS installed Group and AlsoTarget, ASA015 to ASA017");

        Value api = folder / "api";
        api.MakeDirectory();
        (api / "RuntimeUser.csproj").WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework></PropertyGroup>\n  <ItemGroup><PackageReference Include=\"Astra.Mixin.Runtime\" Version=\"{BuildInfo.Version}\" /></ItemGroup>\n</Project>");
        (api / "Program.cs").WriteText(
            """
            using Astra.Mixin.Runtime;
            using Astra.Mixin.Weaver;
            using System.Linq;

            var plan = MixinWeaver.Weave(new WeaveRequest(args[0], [args[1]], [args[2]]));
            if (plan.Dependencies.Count != 3 || plan.Dependencies.Single(d => d.Woven).Image.Name != "Market.Pricing")
                return 11;
            using var runtime = new MixinRuntime(plan);
            return await runtime.RunAsync("4");

            """);
        Value market = Root / "samples/Market";
        Value release = BuildInfo.Release;
        Value promo = api / "Market.Promo.dll";
        Copy(market / "Promo" / release / promo.Name, promo);
        Run(Seq("dotnet", "build", "api/RuntimeUser.csproj", "-c", "Release", "--disable-build-servers", "-m:1"));
        Value output = Run(Seq(
                "dotnet", api / release / "RuntimeUser.dll", market / "App" / release / "Market.App.dll", promo,
                market / "Rules" / release));
        if (output.Trim() != "units=4 total=18")
        {
            throw Failure(output);
        }
        Log("PASS packaged Runtime and Weaver consumer, multi-assembly plan and execution");

        Value site = folder / "sites";
        site.MakeDirectory();
        Value bakery = Root / "samples/Bakery" / release / "Bakery.dll";
        Copy(bakery, site / bakery.Name);
        (site / "Promo.csproj").WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n    <ImplicitUsings>enable</ImplicitUsings>\n    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Astra.Mixin\" Version=\"{BuildInfo.Version}\" />\n    <Reference Include=\"Bakery\" HintPath=\"Bakery.dll\" />\n  </ItemGroup>\n</Project>");
        Value example = (Root / "samples/BakeryPromo/Promotion.cs").ReadText();
        source = site / "Promotion.cs";
        source.WriteText(example);
        Value bake = Seq("dotnet", "build", "sites/Promo.csproj", "-c", "Release", "--disable-build-servers", "-m:1");
        Run(bake);
        Value result = Run(Seq(cli, "run", bakery, "--mod", site / release / "Promo.dll"));
        if (!result.Has("regular=5 offer=12 total=17"))
        {
            throw Failure(result);
        }
        source.WriteText(example.Replace("Shift = Shift.Before", "Cancellable = true"));
        if (!Run(bake, success: false).Has("ASA006"))
        {
            throw Failure("Packaged analyzer did not detect a cancellable observer");
        }
        Log("PASS packaged invocation and field selectors, Slice, ModifyArg, Redirect and ASA006");

        Value parcel = Root / "samples/Parcel";
        Value desk = parcel / "Desk" / release / "Parcel.Desk.dll";
        Copy(desk, site / desk.Name);
        Value project = site / "Promo.csproj";
        project.WriteText(project.ReadText().Replace("Include=\"Bakery\" HintPath=\"Bakery.dll\"", "Include=\"Parcel.Desk\" HintPath=\"Parcel.Desk.dll\""));
        Value allowance = (parcel / "Allowance/Allowance.cs").ReadText();
        source.WriteText(allowance);
        Run(bake);
        result = Run(Seq(cli, "run", desk, "--mod", site / release / "Promo.dll"));
        if (!Truthy(result.Trim().EndsWith("kg=4 amount=17 charges=1 quotes=1")))
        {
            throw Failure(result);
        }
        foreach (var item298 in Seq(Seq("ASA007", Seq("Func<Carrier, int, int> next", "Func<Carrier, long, int> next")),
            Seq("ASA008", Seq("int Limit(int amount)", "long Limit(int amount)"))))
        {
            (code, Value change) = item298;
            source.WriteText(allowance.Replace(change[0], change[1]));
            if (!Run(bake, success: false).Has(code))
            {
                throw Failure($"Packaged analyzer did not emit {code}");
            }
        }
        Log("PASS packaged wrapper, expression and variable transforms, ASA007 and ASA008");

        Value lab = Root / "samples/PrintLab";
        Value host = lab / "App" / release / "PrintLab.App.dll";
        Copy(host, site / host.Name);
        project.WriteText(project.ReadText().Replace("Include=\"Parcel.Desk\" HintPath=\"Parcel.Desk.dll\"",
                "Include=\"PrintLab.App\" HintPath=\"PrintLab.App.dll\""));
        Value offer = (lab / "Offer/Offer.cs").ReadText();
        source.WriteText(offer);
        Run(bake);
        Value view = ParseJson(Run(Seq(cli, "locals", host, "PrintLab.PrintDesk::Quote", "--json"))).Single();
        Assert((Truthy(view["Locals"][0]["Supported"]) && view["Sites"][-1]["Assigned"].Has(0)));
        result = Run(Seq(cli, "run", host, "--mod", site / release / "Promo.dll"));
        Assert(result.Lines() == Seq("requested=8 credits=2 due=30", "copies=6 rate=5 total=30 calls=1"));
        foreach (var item320 in Seq(Seq("ASA018", Seq("LocalCapture(0)", "LocalCapture(-1)")), Seq("ASA019", Seq("ref int rate", "int rate"))))
        {
            (code, Value change) = item320;
            source.WriteText(offer.Replace(change[0], change[1]));
            if (!Run(bake, success: false).Has(code))
            {
                throw Failure($"Packaged analyzer did not emit {code}");
            }
        }
        Log("PASS packaged locals, LocalCapture, ModifyArgs, ASA018 and ASA019");

        Value climb = Root / "samples/Climb";
        host = climb / "App" / release / "Climb.App.dll";
        Copy(host, site / host.Name);
        project.WriteText(project.ReadText().Replace("Include=\"PrintLab.App\" HintPath=\"PrintLab.App.dll\"", "Include=\"Climb.App\" HintPath=\"Climb.App.dll\""));
        Value bonus = (climb / "Bonus/Bonus.cs").ReadText();
        Value @event = (climb / "Event/Event.cs").ReadText();
        Value combined = ((bonus + "\n") + @event.Slice(@event.IndexOf("[Mixin("), Nil));
        source.WriteText(combined);
        Run(bake);
        result = Run(Seq(cli, "run", host, "--mod", site / release / "Promo.dll"));
        Assert(result.Trim() == "gems=5 saved=25 shown=55 rounds=1");
        foreach (var item342 in Seq(
            Seq("ASA020", Seq("Func<ScoreCard, int[], int, int, int> next", "Func<ScoreCard, int[], int, long, int> next")),
            Seq("ASA021", Seq("int lane, int value", "short lane, int value")),
            Seq("ASA022", Seq("typeof(Round)", "typeof(int)"))))
        {
            (code, Value change) = item342;
            source.WriteText(combined.Replace(change[0], change[1]));
            if (!Run(bake, success: false).Has(code))
            {
                throw Failure($"Packaged analyzer did not emit {code}");
            }
        }
        Log("PASS packaged NewObject, ModifyArray, WrapMethod and ASA020 to ASA022");

        Value pulse = Root / "samples/Pulse";
        host = pulse / "App" / release / "Pulse.App.dll";
        Copy(host, site / host.Name);
        project.WriteText(project.ReadText().Replace("Include=\"Climb.App\" HintPath=\"Climb.App.dll\"", "Include=\"Pulse.App\" HintPath=\"Pulse.App.dll\""));
        Value guard = (pulse / "Guard/Guard.cs").ReadText();
        Value tariff = (pulse / "Tariff/Tariff.cs").ReadText();
        source.WriteText(((guard + "\n") + tariff.Slice(tariff.IndexOf("[Mixin("), Nil)));
        Run(bake);
        result = Run(Seq(cli, "run", host, "--mod", site / release / "Promo.dll"));
        Assert(result.Trim() == "readings=6,30,-1,45 units=3,15 accepted=3");
        source.WriteText(guard.Replace("CallbackRef<int>", "CallbackRef<long>"));
        if (!Run(bake, success: false).Has("ASA002"))
        {
            throw Failure("Packaged analyzer did not reject the wrong CallbackRef type");
        }
        Log("PASS installed CallbackRef cancellation, readback and ASA002");

        Value signal = Root / "samples/Signal";
        host = signal / "App" / release / "Signal.App.dll";
        Copy(host, site / host.Name);
        project.WriteText(project.ReadText().Replace("Include=\"Pulse.App\" HintPath=\"Pulse.App.dll\"", "Include=\"Signal.App\" HintPath=\"Signal.App.dll\""));
        Value rules = (signal / "Rules/SignalRules.cs").ReadText();
        source.WriteText(rules);
        Run(bake);
        result = Run(Seq(cli, "run", host, "--mod", site / release / "Promo.dll"));
        Assert(result.Lines() == Seq("·scaled=4·check", "·scaled=10·check", "low=0 high=11"));
        source.WriteText(rules.Replace("JumpKind.Conditional", "JumpKind.Conditional, Shift = Shift.After"));
        if (!Run(bake, success: false).Has("ASA005"))
        {
            throw Failure("Packaged analyzer accepted an ambiguous post-branch observer");
        }
        Log("PASS installed Tail, Jump, Constant, AlsoAt, InvokeAssign, post-store capture and ASA005");

        Value coffee = Root / "samples/Roastery";
        host = coffee / "App" / release / "Roastery.App.dll";
        Copy(host, site / host.Name);
        project.WriteText(project.ReadText().Replace("Include=\"Signal.App\" HintPath=\"Signal.App.dll\"",
                "Include=\"Roastery.App\" HintPath=\"Roastery.App.dll\""));
        Value rates = (coffee / "Rates/Rates.cs").ReadText();
        Value labels = (coffee / "Labels/Labels.cs").ReadText();
        Value joined = ((rates + "\n") + labels.Slice(labels.IndexOf("[Mixin("), Nil));
        source.WriteText(joined);
        Run(bake);
        result = Run(Seq(cli, "run", host, "--mod", site / release / "Promo.dll"));
        Assert(result.Lines() == Seq("beans=10 packing=3", "retail-gift total=15"));
        foreach (var item398 in Seq(Seq("ASA027", Seq("nameof(Order.Label), \"retail\"", "nameof(Order.Label), 1.0d")),
            Seq("ASA028", Seq("int[] totals, int index", "int[] totals, short index"))))
        {
            (code, Value change) = item398;
            source.WriteText(joined.Replace(change[0], change[1]));
            if (!Run(bake, success: false).Has(code))
            {
                throw Failure($"Packaged analyzer did not emit {code}");
            }
        }
        Log("PASS packaged typed locals and literals, field and array redirects, ASA027 and ASA028");

        Value studio = Root / "samples/Studio";
        Value studioHost = studio / "App" / release / "Studio.App.dll";
        Value slices = folder / "scoped plugin";
        slices.MakeDirectory();
        Value handler = slices / "Markers.cs";
        Copy(studio / "Markers/Markers.cs", handler);
        Value scopedProject = slices / "Markers.csproj";
        scopedProject.WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n    <ImplicitUsings>enable</ImplicitUsings>\n    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Astra.Mixin\" Version=\"{BuildInfo.Version}\" />\n    <Reference Include=\"Studio.App\" HintPath=\"{XmlEscape(AsText(studioHost))}\" Private=\"false\" />\n  </ItemGroup>\n</Project>");
        Value buildScoped = Seq("dotnet", "build", scopedProject, "-c", "Release", "--source", feed, "--disable-build-servers", "-m:1");
        Run(buildScoped);
        Value scopePlugin = slices / release / "Markers.dll";
        Value scopeArgs = Seq(studioHost, "--mod", scopePlugin);
        Value scoped = ParseJson(Run(Seq([cli, "plan", .. scopeArgs, "--json"])))["Selections"][0];
        if ((Collect(scoped["Slices"].Select(s => s["Id"])) != Seq("encore", "opening") || scoped["Candidates"] != 3))
        {
            throw Failure("Installed CLI did not report named slices");
        }
        if (Run(Seq([cli, "run", .. scopeArgs])).Trim() != "played=6 marked=235")
        {
            throw Failure("Wrong scoped dispatch");
        }
        handler.WriteText(handler.ReadText().Replace("Slice = \"encore\"", "Slice = \"unknown\""));
        if (!Run(buildScoped, success: false).Has("ASA029"))
        {
            throw Failure("Missing named-slice diagnostic");
        }
        Log("PASS installed named slices, scoped selectors, CLI plan and ASA029");

        Value twin = Root / "samples/Twin";
        Value twinHost = twin / "App" / release / "Twin.App.dll";
        rules = folder / "twin plugin";
        rules.MakeDirectory();
        project = rules / "Rules.csproj";
        project.WriteText(scopedProject.ReadText().Replace(XmlEscape(AsText(studioHost)), XmlEscape(AsText(twinHost))).Replace("Studio.App", "Twin.App"));
        source = rules / "Rules.cs";
        Value original = (twin / "Rules/Rules.cs").ReadText();
        source.WriteText(original);
        Value compileRules = Seq("dotnet", "build", project, "-c", "Release", "--source", feed, "--disable-build-servers", "-m:1");
        Run(compileRules);
        if (Run(Seq(cli, "run", twinHost, "--mod", rules / release / "Rules.dll")).Trim() != "north=10 south=19")
        {
            throw Failure("Wrong multi-target dispatch");
        }
        foreach (var item455 in Seq(Seq("typeof(South)", "typeof(North)", "ASA030"), Seq("Cancellable = true", "Cancellable = false", "ASA031")))
        {
            (before, Value after, code) = item455;
            source.WriteText(original.Replace(before, after));
            if (!Run(compileRules, success: false).Has(code))
            {
                throw Failure($"Missing {code}");
            }
        }
        Log("PASS packaged multi-target rules, private static bridges, cancellation, ASA030 and ASA031");

        Value generic = Root / "samples/Generic";
        Value app = generic / "App" / release / "Generic.App.dll";
        Value pluginDir = folder / "generic plugin";
        pluginDir.MakeDirectory();
        Value genericProject = pluginDir / "Rules.csproj";
        genericProject.WriteText(project.ReadText().Replace(XmlEscape(AsText(twinHost)), XmlEscape(AsText(app))).Replace("Twin.App", "Generic.App"));
        code = pluginDir / "Rules.cs";
        Value valid = (generic / "Rules/Rules.cs").ReadText();
        code.WriteText(valid);
        Value buildGeneric = Seq("dotnet", "build", genericProject, "-c", "Release", "--source", feed, "--disable-build-servers", "-m:1");
        Run(buildGeneric);
        if (Run(Seq(cli, "run", app, "--mod", pluginDir / release / "Rules.dll")).Trim() != "boxes=8,red tags=A!,7,A cost=8,10 units=6")
        {
            throw Failure("Incorrect closed generic dispatch");
        }
        code.WriteText(valid.Replace("typeof(string)", "typeof(string), typeof(int)", 1));
        if (!Run(buildGeneric, success: false).Has("ASA033"))
        {
            throw Failure("Missing generic arity diagnostic");
        }
        Log("PASS packaged closed generic rules and ASA033");

        Value beacon = Root / "samples/Beacon";
        Value display = beacon / "App" / release / "Beacon.App.dll";

        Value BuildBeacon(Value name, Value hostReference)
        {
            Value directory = folder / ("beacon " + name);
            directory.MakeDirectory();
            Value project = directory / (name + ".csproj");
            Value reference = (hostReference.HasValue ? $"<Reference Include=\"Beacon.App\" HintPath=\"{XmlEscape(AsText(display))}\" Private=\"false\" />" : "");
            project.WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n    <ImplicitUsings>enable</ImplicitUsings>\n    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Astra.Mixin\" Version=\"{BuildInfo.Version}\" />\n    {reference}\n  </ItemGroup>\n</Project>");
            Value code = directory / (name + ".cs");
            Copy(beacon / name / code.Name, code);
            Value command = Seq("dotnet", "build", project, "-c", "Release", "--source", feed, "--disable-build-servers", "-m:1");
            Run(command);
            return Seq(directory / release / (name + ".dll"), command, code);
        }

        var (policy, _, _) = BuildBeacon("Policy", false);
        var (beaconMod, beaconBuild, ruleFile) = BuildBeacon("Rules", true);
        Value opts = Seq(
            display, "--mod", beaconMod, "--side", "client", "--flag", "kiosk", "--service",
            (AsText(policy) + "::Beacon.DisplayService"), "--config-plugin", (AsText(policy) + "::Beacon.Maintenance"));
        if (Run(Seq([cli, "run", .. opts])).Trim() != "board=30 kiosk=25")
        {
            throw Failure("Contract-only service or config plugin did not run");
        }
        Value decisions = ParseJson(Run(Seq([cli, "plan", .. opts, "--json"])))["Environment"]["Decisions"];
        if (Collect(decisions.Select(d => d["Apply"])) != Seq(false, true, false, false))
        {
            throw Failure("Incorrect packaged environment decisions");
        }
        ruleFile.WriteText(ruleFile.ReadText().Replace("MixinSide.Client", "(MixinSide)17"));
        if (!Run(beaconBuild, success: false).Has("ASA032"))
        {
            throw Failure("Missing invalid-side diagnostic");
        }
        Log("PASS installed planning service, config plugin, side gates, contract-only selector and ASA032");

        Value station = Root / "samples/Station";
        Value dev = station / "Dev" / release / "Station.App.dll";
        Value ship = station / "Ship" / release / "Station.App.dll";
        Value consumer = folder / "mapped plugin";
        consumer.MakeDirectory();
        Value mapping = consumer / "ship.astra-map.json";
        Copy(station / "Promo/Promo.cs", consumer);
        Copy(station / "Promo" / mapping.Name, mapping);
        project = consumer / "MapConsumer.csproj";
        project.WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n    <ImplicitUsings>enable</ImplicitUsings>\n    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Astra.Mixin\" Version=\"{BuildInfo.Version}\" />\n    <Reference Include=\"Station.App\" HintPath=\"{XmlEscape(AsText(dev))}\" Private=\"false\" />\n    <AdditionalFiles Include=\"*.astra-map.json\" />\n  </ItemGroup>\n</Project>");
        Value buildMap = Seq("dotnet", "build", project, "-c", "Release", "--source", feed, "--disable-build-servers", "-m:1");
        Run(buildMap);
        plugin = consumer / release / "MapConsumer.dll";
        if (ParseJson(Run(Seq(cli, "refmap", plugin)))["mod"] != "MapConsumer")
        {
            throw Failure("Generated refmap identity");
        }
        if (Run(Seq(cli, "run", ship, "--mod", plugin, "--environment", "ship")).Trim() != "fare=16 code=102")
        {
            throw Failure("Mapped package consumer");
        }

        // Older mtimes must not hide a removed, newly copied, or replaced mapping.
        original = mapping.ReadText();
        Value previous = mapping.StMtimeNs;
        Value compiled = plugin.StMtimeNs;
        Run(buildMap);
        if (compiled != plugin.StMtimeNs)
        {
            throw Failure("Unchanged maps caused a rebuild");
        }
        mapping.Delete();
        Run(buildMap);
        if (!Run(Seq(cli, "refmap", plugin), success: false).Has("AM291"))
        {
            throw Failure("Stale embedded refmap after removing the last input");
        }
        Copy(station / "Promo" / mapping.Name, mapping);
        Run(buildMap);
        if (ParseJson(Run(Seq(cli, "refmap", plugin)))["environment"] != "ship")
        {
            throw Failure("New map ignored because of an older mtime");
        }
        mapping.WriteText(original.Replace("\"ship\"", "\"alternate\""));
        SetTimestamp(mapping, previous);
        Run(buildMap);
        if (ParseJson(Run(Seq(cli, "refmap", plugin)))["environment"] != "alternate")
        {
            throw Failure("Mapping change ignored because of an older mtime");
        }
        Value duplicate = consumer / "another.astra-map.json";
        Copy(mapping, duplicate);
        if (!Run(buildMap, success: false).Has("ASG004"))
        {
            throw Failure("Missing duplicate mapping diagnostic");
        }
        duplicate.Delete();
        mapping.WriteText(mapping.ReadText().Replace("\"Rate\"", "\"Absent\""));
        if (!Run(buildMap, success: false).Has("ASG005"))
        {
            throw Failure("Missing development field diagnostic");
        }
        Log("PASS installed refmap generator, deployment, ASG004 and ASG005");

        project = folder / "my first plugin";
        Run(Seq(cli, "new", "team.first", "--out", project));
        Value profile = project / "profile.json";
        config = ParseJson(profile.ReadText());
        Run(Seq(cli, "new", "team.other", "--out", project), success: false);
        Run(Seq(cli, "new", "../wrong", "--out", "invalid"), success: false);
        Assert((!(folder / "invalid").Exists() && !Truthy(Collect(folder.Glob("*.stage-*")))));
        Run(Seq(
                "dotnet", "build", project / "Plugin/Plugin.csproj", "-c", "Release", "--source", feed,
                "--disable-build-servers", "-m:1", "-warnaserror"));
        Value entry = project / "Host" / release / "Pulse.App.dll";
        Value invoke = Seq(cli, "run", entry, "--profile", profile);
        Assert(Run(invoke).Trim() == "readings=4,13,2,18 units=1,17 accepted=4");
        config.Set("features", Seq());
        profile.WriteText(Json(config));
        Assert(Run(invoke).Trim() == "readings=3,12,1,17 units=1,17 accepted=4");
        config["plugins"].Add("guard.json");
        config.Set("features", Seq("bonus"));
        Copy(pulse / "Profiles/guard.json", project);
        Copy(pulse / "Guard" / release / "Pulse.Guard.dll", project);
        profile.WriteText(Json(config));
        Assert(Run(invoke).Trim() == "readings=4,11,-1,16 units=3,15 accepted=3");
        Assert(ParseJson(Run(Seq(cli, "resolve", profile, "--json")))["LoadOrder"] == Seq("pulse.guard", "team.first"));
        Log("PASS installed new template, offline build, feature toggle, existing Pulse.Guard integration and no overwrite");

        Value receipt = Root / "samples/Receipt";
        app = receipt / "App" / release / "Receipt.App.dll";
        Value compileExample = default;
        foreach (var item606 in Seq(Seq("Points", "NamedLine.cs"), Seq("Rules", "Ink.cs")))
        {
            (Value part, source) = item606;
            example = folder / part;
            example.MakeDirectory();
            Value reference = "";
            if (part == "Rules")
            {
                Copy(app, example);
                reference = "<Reference Include=\"Receipt.App\" HintPath=\"Receipt.App.dll\" Private=\"false\" />";
            }
            Value csproj = example / $"Receipt.{part}.csproj";
            csproj.WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n    <ImplicitUsings>enable</ImplicitUsings>\n    <Nullable>enable</Nullable>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Astra.Mixin\" Version=\"{BuildInfo.Version}\" />\n    {reference}\n  </ItemGroup>\n</Project>");
            Copy(receipt / part / source, example);
            compileExample = Seq(
                "dotnet", "build", csproj, "-c", "Release", "--source", feed, "--disable-build-servers", "-m:1",
                "-warnaserror");
            Run(compileExample);
        }
        options = Seq(
            "--mod", folder / "Rules" / release / "Receipt.Rules.dll", "--point",
            (AsText(folder / "Points" / release / "Receipt.Points.dll") + "::Receipt.Points.NamedLine"));
        Assert(Run(Seq([cli, "run", app, .. options])).Trim() == "total=60 observed=1");

        // Move the chosen literal to the first call. An ordinal-only solution would now charge for paper.
        Value moved = folder / "reordered";
        moved.MakeDirectory();
        Value projectFile = moved / "Receipt.App.csproj";
        projectFile.WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n    <OutputType>Exe</OutputType>\n    <Version>{BuildInfo.Version}</Version>\n    <ImplicitUsings>enable</ImplicitUsings>\n  </PropertyGroup>\n</Project>");
        original = (receipt / "App/Program.cs").ReadText();
        Value changed = original.Replace("Line(2, \"paper\") + Line(3, \"ink\")", "Line(3, \"ink\") + Line(2, \"paper\")");
        Assert(changed != original);
        (moved / "Program.cs").WriteText(changed);
        Run(Seq("dotnet", "build", projectFile, "-c", "Release", "--source", feed, "--disable-build-servers", "-m:1"));
        Value firstLine = moved / release / "Receipt.App.dll";
        Assert(Run(Seq([cli, "run", firstLine, .. options])).Trim() == "total=60 observed=1");
        Value oldPlan = Run(Seq([cli, "plan", app, .. options, "--json"]));
        baseline = folder / "receipt.json";
        baseline.WriteText(oldPlan);
        Value changedReport = ParseJson(Run(Seq([cli, "audit", firstLine, .. options, "--baseline", baseline, "--json"]), success: false));
        Assert((changedReport["Status"] == "Review" && Distinct(changedReport["Findings"].Select(f => f["Code"])).Has("AM164")));
        Log("PASS unchanged selector finds moved product and baseline reports the new offset");
        Value ink = folder / "Rules/Ink.cs";
        ink.WriteText(ink.ReadText().Replace("receipt.named", "Invalid ID"));
        if (!Run(compileExample, success: false).Has("ASA023"))
        {
            throw Failure("Expected ASA023 from the packaged analyzer");
        }
        Log("PASS installed CLI, contract-only selector, independently built rules and ASA023");
    }

    internal static int Start(string[] argv)
    {
        using (var tmp = new Workspace(prefix: "astra-pack-"))
        {
            Verify(FilePath(tmp));
        }
        return 0;
    }
}
