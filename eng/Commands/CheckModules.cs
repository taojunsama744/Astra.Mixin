namespace Astra.Build;

internal static class CheckModules
{
    internal const string Description = "Test filename-based loading without collecting or downloading third-party game files.";

    internal static void Exercise(Value work, Value options)
    {
        Value release = BuildInfo.Release;
        Value cli = work / "cli/Astra.Mixin.Cli.dll";
        CopyTree(Root / (options["bundle"].HasValue ? "cli" : Val("src/Astra.Mixin.Cli") / release / "publish"), cli.Parent);
        Value feed = work / "packages";
        feed.MakeDirectory();
        Copy(Root / (options["bundle"].HasValue ? "packages" : "artifacts/packages") / $"Astra.Mixin.{BuildInfo.Version}.nupkg", feed);
        Value scratch = work / "tmp";
        scratch.MakeDirectory();
        Value env = Merge(Variables(),
            Map(
                ("DOTNET_CLI_HOME", AsText(work / "home")), ("NUGET_PACKAGES", AsText(work / "cache")),
                ("TMP", AsText(scratch)), ("TMPDIR", AsText(scratch)), ("TEMP", AsText(scratch)), ("DOTNET_NOLOGO", "1"),
                ("NuGetAudit", "false"), ("DOTNET_GENERATE_ASPNET_CERTIFICATE", "false"),
                ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "1"), ("UseSharedCompilation", "false"),
                ("MSBUILDDISABLENODEREUSE", "1")));

        Value Dotnet(Value args, Value cwd = default, Value code = default, Value answers = default)
        {
            if (cwd.IsNull) cwd = work;
            if (code.IsNull) code = 0;
            if (answers.IsNull) answers = "";
            Value p = Execute(Seq(["dotnet", .. args]), cwd: cwd, env: env, input: answers, timeout: 150);
            Require(p["returncode"] == code,
                $"{args} exited {p["returncode"]}\n{p["stdout"].Slice(-1300, Nil)}\n{p["stderr"].Slice(-1300, Nil)}");
            return ((p["stdout"] + p["stderr"])).Trim();
        }

        Value Project(Value name, Value source, Value reference = default, Value executable = default)
        {
            if (executable.IsNull) executable = false;
            Value folder = work / name;
            folder.MakeDirectory();
            Value kind = (executable.HasValue ? "Exe" : "Library");
            Value item = (reference.HasValue ? $"<ProjectReference Include=\"../{reference}/{reference}.csproj\" />" : "");
            (folder / (name + ".csproj")).WriteText($"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup><OutputType>{kind}</OutputType><TargetFramework>net11.0</TargetFramework>\n    <UseAppHost>false</UseAppHost></PropertyGroup>\n  <ItemGroup>{item}</ItemGroup>\n</Project>");
            (folder / "Source.cs").WriteText(source);
            return folder / release / (name + ".dll");
        }

        Project("Traits", "public interface IStore {}");
        Project("BaseGame", "public abstract class StoreBase : IStore {}", "Traits");
        Value module = Project(
            "Rules",
            """
            namespace Economy;
            public class Store : StoreBase {
                public int Receive() => 7;
                public int Split(int n) { if (n < 0) return -1; return n; }
                public void Notify() { }
            }
            public class OtherStore { public int Receive() => 8; }
            public class East { public class Basket { public int Price() => 5; } }
            public class West { public class Basket { public int Price(int n) => n; } }

            """,
            "BaseGame");
        Value entry = Project(
            "Launcher",
            """
            using System;
            using System.IO;
            using System.Runtime.Loader;
            File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "game-started.txt"), "started");
            var location = AppContext.BaseDirectory;
            var game = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(location, "Rules.dll"));
            var store = game.GetType("Economy.Store", true);
            Console.WriteLine(store.GetMethod("Receive").Invoke(Activator.CreateInstance(store), null));
            Console.WriteLine(string.Join("|", args));
            return args.Length > 0 ? 17 : 0;

            """,
            executable: true);
        foreach (var name in Seq("Launcher", "Rules"))
        {
            Dotnet(Seq("build", name, "--source", feed, "-c", "Release", "--disable-build-servers", "-m:1"));
        }
        Value originals = FromPairs(Seq(entry, module).Select(p => Seq(p, p.ReadBytes())));
        Value hits = ParseJson(Dotnet(Seq(cli, "targets", module, "--find", "store::REC", "--json")));
        Require(Collect(hits.Select(h => h["Selector"])) == Seq("Economy.Store::Receive()"), hits);
        Value projectDir = work / "MyMod";
        Value @new = Seq(cli, "new", "food.double", "--game", module, "--target", hits[0]["Selector"], "--out", projectDir);
        foreach (var flags in Seq(Seq("--dynamic"), Seq("--entry", entry), Seq("--entry", entry, "--module", module)))
        {
            Require((Dotnet(Seq([.. @new, .. flags]), code: 1).Has("--dynamic") && !projectDir.Exists()), flags);
        }
        Value problem = Dotnet(Seq(cli, "new", "food.bad", "--game", module, "--target", "Basket::Price(int)", "--out", projectDir),
            code: 1);
        Require((problem.Has("East.Basket::Price()") && problem.Has("West.Basket::Price(int)") && !projectDir.Exists()), problem);
        Value guided = Seq(cli, "new", "--interactive", "--game", module, "--entry", entry);
        Value result = Dotnet(guided, answers: "1\n:q\n");
        Require((result.Has("没有静态引用") && !(work / "my.mod").Exists()), result);
        result = Dotnet(guided, answers: "\nStore::Rec\n1\n\nfood.preview\n");
        Require((result.Has("仅检查计划") && !(work / "food.preview/Mod.csproj").ReadText().Has("--module")), result);
        result = Dotnet(guided, answers: "1\n\nStore::Rec\n1\n\nfood.test\n");
        Require((result.Has("文件加载模式") && (work / "food.test/Mod.csproj").ReadText().Has("--module")), result);
        Value @short = Collect(@new);
        @short.Set(@short.IndexOf(hits[0]["Selector"]), "Store::Receive()");
        Dotnet(Seq([.. @short, "--entry", entry, "--dynamic"]));
        Value template = (projectDir / "Mod.csproj").ReadText();
        Require(Seq("--module", "BaseGame.dll", "Traits.dll").All(word => template.Has(word)), template);
        Value source = projectDir / "Mixin.cs";
        source.WriteText(source.ReadText().Replace("// callback.ReturnValue", "callback.ReturnValue"));
        Value preview = Dotnet(Seq("run", "-c", "Release", "--property:AstraCheck=true"), cwd: projectDir);
        Require((preview.Has("Economy.Store::Receive") && !Truthy(Collect(work.Recursive("game-started.txt")))), preview);
        if (OsName == "nt")
        {
            Value check = Execute(Seq(Variables()["COMSPEC"], "/d", "/c", "Check.cmd", "--no-pause"), cwd: projectDir, env: env, timeout: 150);
            Require((check["returncode"] == 0 && check["stdout"].Has("Economy.Store::Receive") &&
                    !Truthy(Collect(work.Recursive("game-started.txt")))),
                (check["stdout"] + check["stderr"]));
        }
        Log("PASS guided mode selection, cancellation, short selectors, ambiguity and preview without launching");

        // Strict checks must stop before even the first invocation of the launcher.
        Value second = work / "food.test";
        Value source2 = second / "Mixin.cs";
        Value originalSource = source2.ReadText();
        Value plugin = projectDir / release / "AstraPlugin.food.double.dll";
        Value Companion(Value body)
        {
            source2.WriteText(originalSource.Replace("// callback.ReturnValue *= 2;", body));
            Dotnet(Seq("build", "-c", "Release", "--disable-build-servers", "-v:q"), cwd: second);
            return Copy(second / release / "AstraPlugin.food.test.dll", projectDir / "Mods");
        }

        Value other = FilePath(Companion("callback.ReturnValue += 3;"));
        Value both = Seq(entry, "--module", module, "--mod", other, "--mod", plugin);
        Value normal = ParseJson(Dotnet(Seq([cli, "audit", .. both, "--json"])));
        Value strict = ParseJson(Dotnet(Seq([cli, "audit", .. both, "--strict-returns", "--json"]), code: 2));
        foreach (var (report, blocked) in Seq(Seq(normal, false), Seq(strict, true)))
        {
            Value issue = report["Findings"].Single();
            Require(
                (issue["Code"] == "AM187" && issue["Offset"] == report["Sites"][0]["Offset"] &&
                    Collect(issue["Participants"].Select(p => p["Id"])) == Seq("food.double", "food.test")),
                issue);
            Require((report["Status"] == (blocked.HasValue ? "Blocked" : "Ready") && report["Sites"][0]["Conflict"] == blocked), report);
        }
        Require(Dotnet(Seq([cli, "run", .. both, "--strict-returns"]), code: 2).Has("AM187"), "strict run");
        Require(
            (Dotnet(Seq([cli, "weave", .. both, "--strict-returns", "--out", work / "blocked"]), code: 2).Has("AM187") &&
                !Truthy(Collect(work.Glob("blocked*")))),
            "strict export");
        Require(Dotnet(Seq("run", "-c", "Release", "--property:AstraCheck=true"), cwd: projectDir).Has("AM187"),
            "normal preview missed the shared price");
        Require(Dotnet(Seq("run", "-c", "Release", "--property:AstraStrictReturns=true"), cwd: projectDir, code: 2).Has("AM187"),
            "strict template launch");
        if (OsName == "nt")
        {
            Value check = Execute(
                Seq(Variables()["COMSPEC"], "/d", "/c", "Check-Strict.cmd", "--no-pause"), cwd: projectDir, env: env,
                timeout: 150);
            Require((check["returncode"] == 2 && check["stderr"].Has("AM187")), (check["stdout"] + check["stderr"]));
        }
        Companion("System.Console.WriteLine(callback.ReturnValue);");
        preview = ParseJson(Dotnet(Seq([cli, "audit", .. both, "--json", "--strict-returns"])));
        Require((!preview["Findings"].HasValue && !Truthy(Collect(work.Recursive("game-started.txt")))), preview);
        other.Rename(work / "disabled.dll");
        Log("PASS shared writers, read-only observer, strict run, checks and atomic refusal");
        Value Branch(Value folder, Value body)
        {
            Value path = work / folder;
            (path / "Mixin.cs").WriteText($"using Astra.Mixin;\n[Mixin(typeof(Economy.Store), Id=\"{folder}\")]\npublic static class ExitRule {{\n    [Inject(\"Notify\", At.Return)] public static void See(CallbackInfo cb) {{ }}\n    {body}\n}}");
            Dotnet(Seq("build", "-c", "Release", "--disable-build-servers", "-v:q"), cwd: path);
            return path / release / (("AstraPlugin." + folder) + ".dll");
        }

        Value tail = Branch("food.test",
            "[Inject(\"Split\", At.Tail)] public static void Change(CallbackRef<int> cb) => cb.ReturnValue++;");
        Value first = Branch("food.preview",
            "[Inject(\"Split\", At.Return, Ordinal = 0)] public static void Scale(CallbackInfo<int> cb) => cb.ReturnValue *= 2;");
        Value compare = Seq(cli, "audit", entry, "--module", module, "--mod", first, "--mod", tail, "--json", "--strict-returns");
        Value separate = ParseJson(Dotnet(compare));
        Require(
            (separate["Status"] == "Ready" && !separate["Findings"].HasValue &&
                Collect(separate["Sites"].Where(s => s["Target"].Has("::Split("))).Length == 2),
            separate);
        Branch("food.preview", "[ModifyReturnValue(\"Split\")] public static int Scale(int n) => n * 2;");
        Value overlap = ParseJson(Dotnet(compare, code: 2));
        Value finding = overlap["Findings"].Single();
        Require(
            (finding["Code"] == "AM187" && finding["Target"].Has("::Split(") &&
                Collect(finding["Participants"].Select(p => p["Role"])) == Seq("ModifyReturnValue", "Tail") &&
                Total(Collect(overlap["Sites"].Select(s => s["Conflict"]))) == 1),
            overlap);
        Log("PASS disjoint physical returns, void observers, Tail and ModifyReturnValue overlap");
        Require(Truthy(Dotnet(Seq("run", "-c", "Release"), cwd: projectDir).EndsWith("14")), "generated mod not applied");
        Require((entry.Parent / "game-started.txt").IsFile(), "launcher marker missing");
        Log("PASS exact short type filter, indirect references and generated dynamic-module project");
        plugin = projectDir / release / "AstraPlugin.food.double.dll";
        Value args = Seq(entry, "--module", module, "--mod", plugin);
        Value baseline = work / "plan.json";
        Dotnet(Seq([cli, "plan", .. args, "--out", baseline]));
        Value audit = ParseJson(Dotnet(Seq([cli, "audit", .. args, "--baseline", baseline, "--json"])));
        Require((audit["Status"] == "Ready" && audit["ComparedToBaseline"].HasValue), audit);
        Value output = Dotnet(Seq([cli, "run", .. args, "--", "a b", "", "--flag"]), code: 17);
        Require(output.Lines() == Seq("14", "a b||--flag"), output);
        Require(!Truthy(Collect(scratch.Glob("astra-play-*"))), "run leaked staging directory");
        Value export = work / "export";
        Value verify = (options["verifier"].HasValue ? Seq("--verify-il", options["verifier"].Resolve()) : Seq());
        Dotnet(Seq([cli, "weave", .. args, "--out", export, .. verify]));
        Value deps = (export / "Launcher.deps.json").ReadText();
        Require((!deps.Has("Rules.dll") && deps.Has("Traits.dll")), "game module must remain file-loaded");
        Require(Dotnet(Seq(export / "Launcher.dll")) == "14", "standalone output mismatch");
        Log("PASS plan, audit, forwarded arguments, child exit, cleanup and standalone export");
        Value renamed = work / "Bad.dll";
        Copy(module, renamed);
        foreach (var (paths, diagnostic) in Seq(
            Seq(Seq(renamed), "AM153"), Seq(Seq(entry), "AM153"), Seq(Seq(module, module), "AM102"),
            Seq(Seq(export / module.Name), "AM105")))
        {
            Value flags = Collect(paths.SelectMany(path => Seq("--module", path)));
            Value error = Dotnet(Seq([cli, "plan", entry, .. flags]), code: 2);
            Require(error.Has(diagnostic), error);
        }
        Require(Dotnet(Seq(cli, "plan", module, "--module", entry), code: 2).Has("AM201"), "library accepted as launcher");
        Require(originals.Items().All(pair0 => pair0[0].ReadBytes() == pair0[1]), "changed game inputs");
        Log("PASS duplicate, renamed, executable, already woven and non-entry rejection with inputs unchanged");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--bundle", flag: true);
        parser.Add("--verifier");
        using (var folder = new Workspace(prefix: "astra modules "))
        {
            Exercise(FilePath(folder).Resolve(), parser.Parse(argv));
        }
        return 0;
    }
}
