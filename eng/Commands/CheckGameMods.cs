namespace Astra.Build;

internal static class CheckGameMods
{
    internal const string Description = "Create real mods against binary-only game inputs, with a fresh offline NuGet cache.";

    internal static void Exercise(Value work, Value bundle)
    {
        Value env = Merge(Variables(),
            Map(
                ("DOTNET_CLI_HOME", AsText(work / "home")), ("NUGET_PACKAGES", AsText(work / "cache")),
                ("DOTNET_NOLOGO", "1"), ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"),
                ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "1"), ("DOTNET_GENERATE_ASPNET_CERTIFICATE", "false"),
                ("UseSharedCompilation", "false"), ("MSBUILDDISABLENODEREUSE", "1")));
        Value kit = work / "果园 & mods";
        Value cli = FilePath("cli/Astra.Mixin.Cli.dll");
        Value orchard = FilePath("demo/orchard/Orchard.dll");
        CopyTree(Root / (bundle.HasValue ? "cli" : Val("src/Astra.Mixin.Cli") / BuildInfo.Release / "publish"), kit / "cli");
        Copy(Root / "New-Mod.cmd", kit);
        Value feed = Root / (bundle.HasValue ? "packages" : "artifacts/packages");
        (kit / "packages").MakeDirectory();
        Copy(feed / $"Astra.Mixin.{BuildInfo.Version}.nupkg", kit / "packages");
        Value game = Root / (bundle.HasValue ? "demo/orchard" : Val("samples/Orchard") / BuildInfo.Release);
        (kit / orchard.Parent).MakeDirectory(parents: true);
        foreach (var ext in Seq(".dll", ".runtimeconfig.json", ".deps.json"))
        {
            Copy(game / ("Orchard" + ext), kit / orchard.Parent);
        }
        Value before = Hash((kit / orchard).ReadBytes());

        Value Run(Value args, Value cwd = default, Value status = default, Value inputText = default, Value cmd = default)
        {
            if (status.IsNull) status = 0;
            if (inputText.IsNull) inputText = "";
            if (cmd.IsNull) cmd = false;
            Value result = Execute(
                Seq([.. (cmd.HasValue ? Seq(Variables()["COMSPEC"], "/d", "/c") : Seq("dotnet")), .. args]), env: env,
                cwd: Fallback(cwd, kit), input: inputText, timeout: 180);
            Require(result["returncode"] == status,
                $"{args} exited {result["returncode"]}\n{result["stdout"].Slice(-2000, Nil)}\n{result["stderr"].Slice(-1200, Nil)}");
            return (!status.HasValue ? result["stdout"].Trim() : result["stderr"]);
        }

        Value Reject(Value args, Value match)
        {
            Value message = Run(Seq([cli, "new", "farm.bad", "--out", "unwritten", .. args]), status: 1);
            Require((message.Has(match) && !Truthy(Collect(kit.Glob("unwritten*")))), message);
            return message;
        }

        Value hits = ParseJson(Run(Seq(cli, "targets", orchard, "--find", "harVEST", "--json")));
        Require(Collect(hits.Select(x => x["Selector"])) == Seq("Orchard.AppleTree::Harvest()", "Orchard.PearTree::Harvest()"), hits);
        foreach (var incomplete in Seq(Seq("--game", orchard), Seq("--target", hits[0]["Selector"])))
        {
            Reject(incomplete, match: "--game");
        }
        Reject(Seq("--game", orchard, "--target", hits[0]["Selector"], "--at", "unknown"), match: "--at");
        Reject(Seq("--game", orchard, "--target", "Orchard.AppleTree::Missing"), match: hits[0]["Selector"]);
        Run(Seq(cli, "new", "--interactive"), inputText: ":q\n");
        Require(!(kit / "my.mod").Exists(), "cancel created a project");
        Value answers = "\nmissing\nHarvest\n9\n1\n\ninvalid id\ndemo\nfarm.double\n";
        if (OsName == "nt")
        {
            Run(Seq("New-Mod.cmd", "--no-pause"), inputText: answers, cmd: true);
        }
        else
        {
            Run(Seq(cli, "new", "--interactive"), inputText: answers);
        }
        Value project = kit / "farm.double";
        Value @file = project / "Mixin.cs";
        Value body = @file.ReadText();
        if (BuildInfo.Version != CheckFreeze.BASELINE["reference"])
        {
            Value guide = (project / "README.md").ReadText();
            Require(
                (guide.Has("## English") && guide.Has("## 中文") && guide.Has("AstraCheck=true") &&
                    body.Has("Uncomment the next line") &&
                    body.Has("取消下一行注释")),
                "Missing bilingual template instructions");
        }
        Require((body.Has("CaptureInstance = true") && body.Has("CallbackInfo<int>") && body.Has("GameType.Harvest")), body);
        Require(project.Recursive("*").Where(p => p.IsFile()).All(p => (!p.ReadText().Has(AsText(work)) && !p.ReadText().Has(".stage-"))),
            "project is tied to the staging directory");
        Require(Run(Seq("run", "-c", "Release"), cwd: project).Has("苹果 +3"), "default mod changed gameplay");
        @file.WriteText(body.Replace("// callback.ReturnValue *= 2;", "callback.ReturnValue *= 2;"));
        Run(Seq(cli, "new", "farm.bad", "--game", orchard, "--target", hits[0]["Selector"], "--out", project), status: 1);
        Value actual = default;
        if (OsName == "nt")
        {
            actual = Run(Seq("Start.cmd", "--no-pause"), cwd: project, cmd: true);
        }
        else
        {
            actual = Run(Seq("run", "-c", "Release"), cwd: project);
        }
        Require((actual.Has("苹果 +6") && actual.Has("再摘同一棵树 +0") && actual.Has("梨 +2")), actual);
        Require(before == Hash((kit / orchard).ReadBytes()), "modified game input");
        if (OsName == "nt")
        {
            Run(Seq("New-Mod.cmd", orchard, "--no-pause"), inputText: "PearTree\n1\n1\nfarm.pear\n", cmd: true);
            Require((kit / "farm.pear/Mixin.cs").ReadText().Has("Orchard.PearTree"), "dropped DLL");
        }
        Log("PASS guided mod, binary-only game, safe edit, empty tree, unrelated target and no overwrite");

        // Test the workflow of a player adding and removing a second, independently built mod.
        Value extra = kit / "extra";
        Run(Seq(cli, "new", "farm.extra", "--game", orchard, "--target", hits[0]["Selector"], "--out", extra));
        Value other = extra / "Mixin.cs";
        other.WriteText(other.ReadText().Replace("// callback.ReturnValue *= 2;", "if (callback.ReturnValue > 0) callback.ReturnValue++;"));
        Require(Run(Seq("run", "-c", "Release"), cwd: extra).Has("苹果 +4"), "second mod should add one");
        Value entry = extra / BuildInfo.Release / "AstraPlugin.farm.extra.dll";
        Copy(entry, project / "Mods");
        foreach (var (selection, expected) in Seq(Seq(true, 7), Seq(false, 6)))
        {
            if (!selection.HasValue)
            {
                (project / "Mods" / entry.Name).Delete();
            }
            actual = Run(Seq("run", "-c", "Release", "--no-build"), cwd: project);
            Require((actual.Has($"苹果 +{expected} ") && actual.Has("再摘同一棵树 +0") && actual.Has("梨 +2")), actual);
        }
        Require(before == Hash((kit / orchard).ReadBytes()), "coexistence modified game input");
        Log("PASS drop-in second mod: 3 -> 6 -> 7 -> 6 without rebuilding or copying the game");

        Value basket = "Orchard.Basket::Collect(int)";
        Value calls = ParseJson(Run(Seq(cli, "targets", orchard, "--calls", basket, "--json")));
        Require(Collect(calls.Slice(Nil, 5).Select(c => Seq(c["Number"], c["AtOrdinal"]))) == Seq(Seq(1, 0), Seq(2, 0), Seq(3, 1), Seq(4, 1), Seq(5, 2)),
            calls);
        Require((calls[1]["Call"].Has("PickPear") && calls[4]["Call"].Has("PickApple")), calls);
        Value create = Seq("--game", orchard, "--target", basket);
        Reject(Seq([.. create, "--call", "2", "--call", "2"]), match: "distinct");
        Reject(Seq([.. create, "--call", "0"]), match: "distinct");
        Reject(Seq([.. create, "--at", "before"]), match: "--call");
        Reject(Seq([.. create, "--at", "tail", "--call", "2"]), match: "--call");
        Run(Seq(cli, "new", "--interactive", "--game", orchard), inputText: "Collect\n1\n5\n2,5\nfarm.mark\n");
        Value marks = kit / "farm.mark/Mixin.cs";
        Value src = marks.ReadText();
        Require(
            (src.Has("Member = \"PickPear\"") && src.Has("Member = \"PickApple\"") && src.Has("AtOrdinal = 0") &&
                src.Has("AtOrdinal = 2") &&
                src.Has("Require = 2")),
            src);
        marks.WriteText(src.Replace("// ", "self.MarkLast(); // ", 1));
        actual = Run(Seq("run", "-c", "Release", "--", "round"), cwd: marks.Parent);
        Require(actual.Occurrences("标记 25") == 2, actual);
        Run(Seq([cli, "new", "farm.limit", .. create, "--call", "3", "--out", "limit"]));
        Value guard = kit / "limit/Mixin.cs";
        guard.WriteText(guard.ReadText().Replace("// ", "if (self.Picked >= capacity) callback.CancelWith(self.Picked); // ", 1));
        Copy(marks.Parent / BuildInfo.Release / "AstraPlugin.farm.mark.dll", guard.Parent / "Mods");
        actual = Run(Seq("run", "-c", "Release", "--", "round"), cwd: guard.Parent);
        Require((actual.Has("容量 2    收获 2    采摘顺序 12    标记 2    已关门 True") &&
                actual.Has("容量 6    收获 5    采摘顺序 12345    标记 25    已关门 True")),
            actual);
        Log("PASS independent call ordinals, guided multi-select and cancellable Before with finally cleanup");

        Run(Seq(cli, "new", "farm.gift", "--game", orchard, "--target", "Orchard.Festival::Reward", "--optional", "--out", "gift"));
        Value gift = kit / "gift";
        Require(!Truthy(ReadXml(gift / "Mod.csproj").FindAll(".//Reference")), "optional mod references the game");
        Value code = gift / "Mixin.cs";
        code.WriteText(code.ReadText().Replace("// callback.ReturnValue", "callback.ReturnValue"));
        actual = Run(Seq("run", "-c", "Release", "--", "round"), cwd: gift);
        Require(actual.Has("节庆奖励 +2"), actual);
        Value active = ParseJson(Run(Seq(cli, "plan", orchard, "--mod", gift / BuildInfo.Release / "AstraPlugin.farm.gift.dll", "--json")));
        Require((active["Hooks"].Length == 1 && Truthy(active["Environment"]["Decisions"][0]["Apply"])), active);
        Require(before == Hash((kit / orchard).ReadBytes()), "game changed");
        Log("PASS optional named target compiled without a game reference");

        // Build the second game outside the kit. No source or project reference is available to the mod.
        Value source = work / "fixture";
        source.MakeDirectory();
        (source / "Game.csproj").WriteText(
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
            </Project>
            """);
        (source / "Program.cs").WriteText(
            """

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
            }
            """);
        Run(Seq(
                "build", source, "-c", "Release", "--source", kit / "packages", "-o", kit / "Game files",
                "-p:UseAppHost=false", "--disable-build-servers", "-m:1"));
        game = FilePath("Game files/Game.dll");
        Value absent = ParseJson(Run(Seq(cli, "plan", game, "--mod", gift / BuildInfo.Release / "AstraPlugin.farm.gift.dll", "--json")));
        Require((!absent["Hooks"].HasValue && absent["Environment"]["Decisions"][0]["Votes"][0]["Plugin"] == "$optional"),
            "missing optional assembly was not skipped");
        Value @new = Seq("--game", game, "--target");
        Value message = Reject(Seq([.. @new, "Farm.Craft::Yield"]), match: "Yield(int)");
        Require(message.Has("Yield(string)"), message);
        Reject(Seq([.. @new, "Farm.Craft::Keep"]), match: "Generic");
        Reject(Seq([.. @new, "Farm.Craft::Read"]), match: "ref/out");
        Reject(Seq([.. @new, "Farm.Craft::Fail"]), match: "--at head");
        Reject(Seq([.. @new, "Farm.Craft::Reset", "--at", "value"]), match: "returns void");
        Reject(Seq([.. @new, "Farm.Craft::Price", "--at", "condition", "--call", "1"]), match: "void");
        Reject(Seq([.. @new, "Farm.Craft::Cart", "--at", "condition", "--call", "1", "--call", "2"]), match: "exactly one");
        Reject(Seq([.. @new, "Farm.Craft::Cart", "--at", "condition"]), match: "--call");
        Run(Seq([cli, "new", "farm.value", .. @new, "Farm.Craft::Cart", "--at", "value", "--optional", "--out", "value"]));
        Run(Seq([cli, "new", "farm.guard", .. @new, "Farm.Craft::Cart", "--at", "condition", "--call", "2", "--by-id", "--out", "guard"]));
        foreach (var (number, follow) in Seq(Seq(7, ""), Seq(8, "2\n")))
        {
            Run(Seq(cli, "new", "--game", game, "--interactive"), inputText: $"Cart\n1\n{number}\n{follow}farm.menu{number}\n");
        }
        Require((kit / "farm.menu7/Mixin.cs").ReadText().Has("ModifyReturnValue"), "interactive result");
        Require((kit / "farm.menu8/Mixin.cs").ReadText().Replace("farm.menu8", "farm.guard") == (kit / "guard/Mixin.cs").ReadText(),
            "interactive guard differs");
        foreach (var (mod, method, point) in Seq(
            Seq("farm.stop", "Yield(int)", "head"), Seq("farm.fee", "Fee", "tail"), Seq("farm.reset", "Reset", "head"),
            Seq("farm.list", "List", "return")))
        {
            Run(Seq([cli, "new", mod, .. @new, ("Farm.Craft::" + method), "--at", point, "--out", mod]));
        }
        Require(!Truthy(Collect(kit.Recursive("started.txt"))), "search or generation executed game code");
        @file = kit / "farm.stop/Mixin.cs";
        code = @file.ReadText();
        Require((code.Has("ref int @class") && code.Has("Cancellable = true")), code);
        @file.WriteText(code.Replace("// ", "if (@class == 3) callback.CancelWith(42); // ", 1));
        actual = Run(Seq("run", "-c", "Release", "--", "two words", "--help"), cwd: @file.Parent);
        Require(actual.Has("42 pear 4 two words,--help"), actual);
        Require((kit / game.Parent / "started.txt").IsFile(), "relative game content resolved outside the game folder");
        @file = kit / "farm.fee/Mixin.cs";
        code = @file.ReadText();
        Require(code.Has("Inject(\"Fee\", At.Tail"), code);
        @file.WriteText(code.Replace("// callback.ReturnValue", "callback.ReturnValue"));
        Require(Run(Seq("run", "-c", "Release"), cwd: @file.Parent).Has("6 pear 8"), "private method not patched");
        foreach (var mod in Seq("farm.reset", "farm.list"))
        {
            Require(Run(Seq("run", "-c", "Release"), cwd: kit / mod).Has("6 pear 4"), mod);
        }
        Log("PASS exact overload, Head cancellation, forwarded args, private Tail, void and typed collection");
        foreach (var (folder, old, edit, expected) in Seq(Seq("value", "return current;", "return current + current_;", "orders=15"),
            Seq("guard", "return true;", "return arg1 < 9;", "orders=3")))
        {
            @file = kit / folder / "Mixin.cs";
            code = @file.ReadText();
            Require((code.Has(old) && !code.Has("CallbackInfo")), code);
            if (folder == "guard")
            {
                Require((code.Has("StringArg = \"pear\"") && code.Has("Basket receiver")), code);
            }
            Require(Run(Seq("run", "-c", "Release"), cwd: @file.Parent).Has("orders=12"), "template changed gameplay");
            @file.WriteText(code.Replace(old, edit));
            Require(Run(Seq("run", "-c", "Release"), cwd: @file.Parent).Has(expected), "template edit failed");
        }
        Log("PASS guided and CLI direct results and guarded calls, no-op defaults and actual edits");

        Value market = Root / (bundle.HasValue ? "demo/market" : Val("samples/Market/App") / BuildInfo.Release);
        (kit / "deps").MakeDirectory();
        Copy(market / "Market.Pricing.dll", kit);
        Copy(market / "Market.Catalog.dll", kit / "deps");
        Run(Seq(
                cli, "new", "farm.cost", "--game", "Market.Pricing.dll", "--target", "Market.Pricing::Subtotal", "--lib",
                "deps", "--out", "cost"));
        actual = Run(Seq("run", "-c", "Release"), cwd: kit / "cost");
        Require((actual.Has("1 mods, 1 hooks") && actual.Has("Market.Pricing::Subtotal")), actual);
        Value args = Seq("--game", "Market.Pricing.dll", "--target", "Market.Pricing::Subtotal", "--lib", "deps");
        Reject(Seq([.. args, "--entry", orchard]), match: "does not reference");
        (kit / "entry").MakeDirectory();
        foreach (var suffix in Seq(".dll", ".deps.json", ".runtimeconfig.json"))
        {
            Copy(market / ("Market.App" + suffix), kit / "entry");
        }
        Run(Seq([cli, "new", "farm.price", .. args, "--entry", "entry/Market.App.dll", "--out", "price"]));
        @file = kit / "price/Mixin.cs";
        @file.WriteText(@file.ReadText().Replace("// callback.ReturnValue", "callback.ReturnValue"));
        actual = Run(Seq("run", "-c", "Release", "--", "7"), cwd: @file.Parent);
        Require(actual.Has("units=7 total=70"), actual);
        Copy(kit / "deps/Market.Catalog.dll", kit / "entry");
        Run(Seq(
                cli, "new", "farm.entry", "--game", "Market.Pricing.dll", "--target", "Market.Pricing::Subtotal",
                "--entry", "entry/Market.App.dll", "--out", "beside"));
        Require(Run(Seq("run", "-c", "Release"), cwd: kit / "beside").Has("units=4 total=20"), "entry-local dependency");
        Log("PASS class library alone, split entry point, separate dependencies and unrelated launcher rejection");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", flag: true);
        using (var temp = new Workspace(prefix: "astra-game-"))
        {
            Exercise(FilePath(temp).Resolve(), parser.Parse(argv)["bundle"]);
        }
        return 0;
    }
}
