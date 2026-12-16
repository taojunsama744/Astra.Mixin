using System.Diagnostics;
using System.Runtime.InteropServices;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            var cli = CommandLine.Parse(args);
            if (cli == null) return 0;
            string command = cli.Name;
            bool json = cli.Has("--json");
            if (command == "explain")
                return DiagnosticHelp.Show(cli.Operands.FirstOrDefault(), json, cli.Has("--weaver"));
            string? output = cli["--out"];
            var libraries = cli.Values("--lib");
            if (command == "targets")
                return GameTargets.List(cli.Operands[0], libraries, cli["--find"], cli["--calls"], json,
                    cli.Has("--show-strings"), cli["--expressions"]);
            if (command == "new")
            {
                string[]? extraModules = cli.Has("--dynamic") ? cli.Values("--module") : null;
                if (cli.Has("--interactive"))
                {
                    var choice = GameTargets.Prompt(cli["--game"], libraries, cli["--entry"], output, cli.Has("--optional"), extraModules);
                    if (choice == null) return 0;
                    var (modId, selected) = choice.Value;
                    var destination = Path.GetFullPath(output ?? modId);
                    NewDirectory(destination, dir => GameTemplate.Write(dir, modId, selected));
                    Console.WriteLine($"已生成 {selected.Selector} 的 Mod 工程\n{destination}");
                    Console.WriteLine("编辑 Mixin.cs。先用 Check.cmd 确认命中位置，再运行 Start.cmd。");
                    Console.WriteLine(selected.Runnable ? "启动时会同时加载工程 Mods 目录内的 Mod DLL。" :
                        "目标是类库，启动时只检查注入计划。");
                    return 0;
                }
                string id = cli.Operands[0];
                if (!PluginProfile.IsValidId(id))
                    throw new UsageException("Use a lowercase dotted plugin ID, e.g. team.bonus. Start each segment with a letter.", command);
                if (cli["--game"] is { } game)
                {
                    var target = GameTargets.Select(game, libraries, cli["--target"]!,
                        cli["--at"] ?? (cli.Has("--call") ? "before" : "return"), cli["--entry"], cli.Values("--call"), cli.Has("--optional"),
                        cli.Has("--by-id"), cli["--modify-arg"] is { } arg ? int.Parse(arg) : null, extraModules, cli["--expression"]);
                    NewDirectory(output!, folder => GameTemplate.Write(folder, id, target));
                    Console.WriteLine($"Created '{id}' for {target.Selector} in {Path.GetFullPath(output!)}");
                    Console.WriteLine($"Edit Mixin.cs and preview with Check.cmd. Use 'dotnet run -c Release' to {(target.Runnable ? "play" : "check the plan")}.");
                    return 0;
                }
                NewDirectory(output!, folder => PluginTemplate.Write(folder, id));
                Console.WriteLine($"Created '{id}' in {Path.GetFullPath(output!)}");
                Console.WriteLine("Next, open README.md in the new directory for build and run commands.");
                return 0;
            }
            if (command == "resolve")
            {
                var selection = PluginProfile.Resolve(cli.Operands[0]);
                if (json) Console.WriteLine(selection.ToJson());
                else AuditOutput.WriteProfile(selection, Console.Out);
                return 0;
            }
            if (command == "schema") return WriteJson(Formats.Schema(cli.Operands[0]), output);
            if (command == "refmap") return WriteJson(Refmaps.Extract(cli.Operands[0], cli["--environment"]), output);
            string host = cli.Operands[0];
            if (command == "locals") return ShowLocals(host, cli.Operands[1], libraries, json);
            string? baseline = cli["--baseline"], html = cli["--html"];
            var mods = cli.ModPaths();
            using var pointLoader = new PointLoader();
            WeaveRequest request;
            PlanSnapshot? reference;
            try
            {
                reference = baseline == null ? null : PlanSnapshot.Parse(File.ReadAllText(baseline));
                request = new WeaveRequest(host, mods, libraries)
                {
                    HostModules = cli.Values("--module"),
                    ReportSharedWrites = true,
                    StrictReturns = cli.Has("--strict-returns"),
                    StrictExpressions = cli.Has("--strict-expressions"),
                    Environment = new MixinEnvironment(cli["--side"] switch
                    {
                        null or "any" => MixinSide.Any,
                        "client" => MixinSide.Client,
                        "server" => MixinSide.Server,
                        _ => throw new MixinException("AM320", "Use --side any, client or server.")
                    }, cli.Values("--flag")),
                    ConfigPlugins = cli.Values("--config-plugin").Select<string, Func<IMixinConfigPlugin>>(s => () => pointLoader.Plugin(s)).ToArray(),
                    Services = cli.Values("--service").Select<string, Func<IMixinService>>(s => () => pointLoader.Service(s)).ToArray(),
                    ProfilePath = cli["--profile"],
                    MappingEnvironment = cli["--environment"],
                    RefmapPaths = cli.Values("--refmap"),
                    InjectionPoints = cli.Values("--point").Select(pointLoader.Load).ToArray()
                };
            }
            catch (MixinException e) when (command == "audit")
            {
                return AuditOutput.Write(new AuditReport(Path.GetFileNameWithoutExtension(host), 0, [],
                    [new(FindingSeverity.Error, e.Code, e.Message)]), json, html);
            }
            if (command == "audit")
                return AuditOutput.Write(MixinWeaver.Audit(request, reference), json, html);
            var result = MixinWeaver.Weave(request);
            if (result.SharedWrites.Length > 0 && !(command == "plan" && (json || output != null)))
                AuditOutput.WriteSharedWrites(result.SharedWrites, command == "plan" ? Console.Out : Console.Error);
            if (reference != null)
            {
                var check = result.Snapshot().CompareTo(reference);
                if (check.Status != AuditStatus.Ready)
                    return AuditOutput.Write(check, false, null, Console.Error);
            }
            if (command is "run" or "weave")
                foreach (var s in result.Selections.Where(s => s.ExpectationMissed))
                    Console.Error.WriteLine($"AM197: {s.Id} / {s.Selector} expected {s.Expect} candidate(s), found {s.Candidates}.");
            switch (command)
            {
                case "run":
                    if (request.HostModules.Count > 0)
                        return await RunModules(result, request.HostModules, cli.Forwarded);
                    using (var runtime = new MixinRuntime(result)) return await runtime.RunAsync(cli.Forwarded);
                case "weave":
                    Export(result, output!, cli["--verify-il"], request.HostModules);
                    Console.WriteLine($"Wrote {result.Hooks.Count} hooks, {result.Interfaces.Count} interfaces, " +
                        $"{result.Members.Count(m => m.Kind is MemberKind.Overwrite or MemberKind.IntrinsicDisplace)} overwrites to {Path.GetFullPath(output!)}");
                    if (request.HostModules.Count == 0)
                        ModuleLaunch.ShowRuntimeHint(output!, result.Host.Name);
                    break;
                case "plan" when json || output != null:
                    return WriteJson(result.Snapshot().ToJson(), output);
                default:
                    Console.WriteLine($"{result.Host.Name}: {result.Mods.Count} mods, {result.Hooks.Count} hooks");
                    foreach (var d in result.Dependencies)
                        Console.WriteLine($"[{(d.Woven ? "weave" : "copy")}] {d.Image.Name} {d.Version}");
                    AuditOutput.WriteEnvironment(result.Environment, Console.Out);
                    AuditOutput.WriteProfile(result.Profile, Console.Out);
                    AuditOutput.WriteRefmaps(result.Refmaps, Console.Out);
                    AuditOutput.WriteMembers(result.Members, result.Interfaces, Console.Out);
                    AuditOutput.WriteConstructors(result.Constructors, Console.Out);
                    AuditOutput.WriteMixinTargets(result.MixinTargets, Console.Out);
                    AuditOutput.WriteSelections(result.Selections, result.Groups, Console.Out);
                    foreach (var h in result.Hooks)
                    {
                        Console.WriteLine($"[{h.Point} x{h.Sites} P={h.Priority} O={h.Order}] {h.TargetAssembly} / {h.Target} <- {h.Id}: {h.Handler}");
                        if (h.GenericBinding is { } binding)
                            Console.WriteLine($"  Closed {binding.Definition} -> {binding.Helper}");
                        if (h.CallbackId != null)
                            Console.WriteLine($"  Callback id={h.CallbackId} CancelOnSet={h.CancelOnSet}");
                        if (h.CapturedLocals.Length != 0 || h.ModifiedArguments.Length != 0 || h.Shares != null)
                            Console.WriteLine($"  Bindings{(h.CaptureReceiver ? " · receiver" : "")}" +
                                AuditOutput.Bindings(h.CapturedLocals, h.ModifiedArguments, h.Shares));
                        if (h.Slice is { } range)
                            Console.WriteLine($"  Slice IL_{range.StartOffset:X4}..IL_{range.EndOffset:X4}");
                        if (h.ArrayType != null)
                            foreach (int offset in h.Offsets)
                                Console.WriteLine($"  IL_{offset:X4} {h.Operation} {h.ArrayType}" +
                                    (h.ArrayContext ? " (array, index, value)" : ""));
                        if (h.LocalIndex is int slot)
                            foreach (var offset in h.Offsets)
                                Console.WriteLine($"  IL_{offset:X4} {h.LocalAccess} V_{slot}" + AuditOutput.Rank(h.LocalTypeOrdinal) + AuditOutput.Scope(h.LocalSymbol));
                        if (h.Point is HookKind.Jump or HookKind.Constant or HookKind.Multi or HookKind.Tail or HookKind.Return)
                            foreach (var offset in h.Offsets)
                                Console.WriteLine($"  IL_{offset:X4} " + (h.Shift is { } phase ? $"{phase} " : "") + h.Point);
                        for (int i = 0; i < h.Members.Length; i++)
                        {
                            var position = (h.Operation == At.NewObject ? "NewObject " : "") +
                                (h.Shift == null ? "" : $"{h.Shift} ");
                            var access = h.Access == null ? "" : $"{h.Access} ";
                            var arg = h.ArgumentIndex is int n ? $" (argument {n})" : "";
                            if (h.Assignments.Length != 0)
                            {
                                var assignment = h.Assignments[i];
                                position = $"After call IL_{assignment.CallOffset:X4}" +
                                    (assignment.Through == null ? "" : $" → {assignment.Through}") +
                                    (assignment.LocalIndex is int local ? $" → V_{local} " : " ");
                            }
                            Console.WriteLine($"  IL_{h.Offsets[i]:X4} {position}{access}{h.Members[i]}{arg}");
                        }
                    }
                    break;
            }
            return 0;
        }
        catch (UsageException e) { Console.Error.WriteLine(e.Message); return 1; }
        catch (MixinException e)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine($"Try 'astra-mixin explain {e.Code} --weaver'.");
            return 2;
        }
        catch (Exception e) { Console.Error.WriteLine($"{e.GetType().Name}: {e.Message}"); return 1; }
    }

    private static int WriteJson(string json, string? output)
    {
        if (output == null) Console.WriteLine(json);
        else
        {
            // Finish the document before making it visible. Competing writers cannot
            // replace an existing baseline, even if both started before it existed.
            string destination = Path.GetFullPath(output);
            string directory = Path.GetDirectoryName(destination) ?? throw new IOException("Expected a file path.");
            string temporary = Path.Combine(directory, $".astra-{Guid.NewGuid():N}.tmp");
            var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (stream)
                using (var writer = new StreamWriter(stream)) writer.WriteLine(json);
                File.Move(temporary, destination, overwrite: false);
            }
            catch
            {
                File.Delete(temporary);
                throw;
            }
        }
        return 0;
    }

    private static int ShowLocals(string path, string selector, string[] libraries, bool json)
    {
        if (selector.Split("::") is not [string type, string method] ||
            string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(method))
            throw new UsageException("Use Namespace.Type::Method to list locals for all overloads.", "locals");
        var views = LocalInspection.Inspect(path, type, method, libraries);
        if (json)
        {
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(views,
                new System.Text.Json.JsonSerializerOptions
                {
                    WriteIndented = true,
                    Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
                }));
            return 0;
        }
        foreach (var view in views)
        {
            Console.WriteLine($"{view.Assembly} / {view.Method}");
            foreach (var local in view.Locals)
                Console.WriteLine($"  V_{local.Index} {local.Type}{(local.Supported ? "" : " (unsupported)")} stores=" +
                    string.Join(", ", local.Stores.Select(o => $"IL_{o:X4}")) + string.Concat(local.Names.Select(AuditOutput.Scope)));
            foreach (var site in view.Sites)
                Console.WriteLine($"  IL_{site.Offset:X4} {site.Instruction}" +
                    (site.Jump == null ? "" : $"  jump={site.Jump}") +
                    (site.StoredLocal is int slot ? $"  stores=V_{slot}" : "") +
                    (site.LoadedLocal is int loaded ? $"  loads=V_{loaded}" : "") +
                    (site.ArrayType == null ? "" : $" {site.ArrayType}") +
                    "  assigned=[" + string.Join(", ", site.Assigned.Select(i => $"V_{i}")) + "]" +
                    "  live=[" + string.Join(", ", site.Live.Select(i => $"V_{i}")) + "]" +
                    "  liveAfter=[" + string.Join(", ", site.LiveAfter.Select(i => $"V_{i}")) + "]" +
                    (site.Diagnostic == null ? "" : $"  {site.Diagnostic}"));
        }
        return 0;
    }

    private static void VerifyExport(string verifier, string staging)
    {
        // Only run the explicitly supplied local tool. Pass the staging path as data,
        // never as a command string or as the process working directory.
        var tool = Path.GetFullPath(verifier);
        if (!File.Exists(tool)) throw new FileNotFoundException($"ILVerify executable not found: {tool}");
        string files = Path.Combine(staging, "*.dll");
        var start = new ProcessStartInfo(tool)
        {
            UseShellExecute = false,
            ArgumentList = { "-s", "System.Private.CoreLib", "-r",
                Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll"), "-r", files,
                "-c", "--statistics", files }
        };
        using var process = Process.Start(start) ?? throw new IOException($"Could not start ILVerify: {tool}");
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new MixinException("AM230", $"ILVerify exited with code {process.ExitCode}. " +
                "Export stopped. Check the reported assembly, method and IL offset.");
    }

    private static async Task<int> RunModules(WeaveResult result, IReadOnlyList<string> modules, string[] args)
    {
        var root = Directory.CreateTempSubdirectory("astra-play-");
        try
        {
            var directory = Path.Combine(root.FullName, "game");
            Export(result, directory, null, modules);
            return await ModuleLaunch.Run(directory, result.Host.Name, args);
        }
        finally { root.Delete(recursive: true); }
    }

    private static void Export(WeaveResult result, string destination, string? verifier, IReadOnlyList<string> modules) =>
        NewDirectory(destination, staging =>
        {
            foreach (var image in result.Mods.Prepend(result.Host).Concat(result.Dependencies.Select(d => d.Image)))
            {
                if (image.Name.Contains('/') || image.Name.Contains('\\') || image.Name.Contains(':') ||
                    string.IsNullOrWhiteSpace(image.Name))
                    throw new IOException("Invalid assembly file name.");
                File.WriteAllBytes(Path.Combine(staging, image.Name + ".dll"), image.Bytes.Span);
            }
            File.Copy(typeof(CallbackInfo).Assembly.Location, Path.Combine(staging, "Astra.Mixin.dll"));
            string config = Path.ChangeExtension(result.Host.FilePath, ".runtimeconfig.json");
            if (modules.Count > 0)
                ModuleLaunch.Write(staging, result.Host.Name, modules);
            else if (File.Exists(config))
                File.Copy(config, Path.Combine(staging, result.Host.Name + ".runtimeconfig.json"));
            File.WriteAllText(Path.Combine(staging, "astra-plan.json"), result.Snapshot().ToJson());
            if (verifier != null) VerifyExport(verifier, staging);
        });

    private static void NewDirectory(string destination, Action<string> populate)
    {
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (Directory.Exists(folder) || File.Exists(folder))
            throw new IOException($"Output must be a new directory: {folder}");
        string staging = folder + ".stage-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            populate(staging);
            Directory.Move(staging, folder);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }
}
