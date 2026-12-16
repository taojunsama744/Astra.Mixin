using System.Reflection;

namespace Astra.Mixin.Cli;

internal sealed class UsageException(string message, string? command = null)
    : Exception($"{message} Try 'astra-mixin {((command == null) ? "" : command + " ")}--help'.");

// Validate every argument before opening inputs, creating output directories or loading providers.
internal sealed class CommandLine
{
    private sealed record Option(string Name, string Description, string? Value = null, bool Repeat = false, bool Required = false);
    private sealed record Command(string Name, string Operands, string Description, string Example, Option[] Options);

    internal static readonly string Version = typeof(CommandLine).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    private static readonly Option Json = new("--json", "Write machine-readable JSON to stdout.");
    private static readonly Option Output = new("--out", "Create a new directory. Existing files are never replaced.", "NEW_DIRECTORY", Required: true);
    private static readonly Option Environment = new("--environment", "Select embedded name mappings.", "NAME");
    private static readonly Option Library = new("--lib", "Search a managed dependency directory.", "DIRECTORY", Repeat: true);
    private static readonly Option Module = new("--module", "Include a game library loaded by filename. Run uses a temporary .NET 11 process.", "GameModule.dll", Repeat: true);
    private static readonly Option Baseline = new("--baseline", "Compare with a saved plan. Review blocks run and weave.", "PLAN.json");
    private static readonly Option[] Planning =
    [
        new("--profile", "Select and order plugins. Excludes --mod and --mods.", "PROFILE.json"),
        new("--mod", "Use a single plugin.", "PLUGIN.dll", Repeat: true),
        new("--mods", "Treat every DLL directly in this directory as a plugin.", "DIRECTORY", Repeat: true),
        Library, Module, Environment,
        new("--strict-returns", "Block overlapping Return/Tail result changes from different mod assemblies."),
        new("--strict-expressions", "Block cross-mod edits to the same expression result or operation."),
        new("--refmap", "Override one plugin map and select its environment.", "FILE", Repeat: true),
        new("--side", "Default any skips side-specific mixins.", "any|client|server"),
        new("--flag", "Enable a request-local flag, independent of profile features.", "ID", Repeat: true),
        new("--point", "Register a trusted injection point.", "DLL::Type", Repeat: true),
        new("--config-plugin", "Load a trusted configuration plugin.", "DLL::Type", Repeat: true),
        new("--service", "Load a trusted planning service.", "DLL::Type", Repeat: true)
    ];

    private static readonly Command[] Commands =
    [
        new("targets", "Game.dll", "Find methods in the original managed game DLL without running it. Copy a selector into new --target.",
            "Orchard.dll --find Harvest", [new("--find", "Search by substring, or Type::Prefix for an exact class name.", "TEXT"),
             new("--calls", "List selectable calls inside a method for new --call.", "Type::Method"),
             new("--expressions", "List proven expressions with result types and original offsets.", "Type::Method"),
             new("--show-strings", "Show proven literal arguments on this local call list."), Library, Json]),
        new("new", "plugin.id", "Generate a mod for an existing game. Omit --game and --target for the standalone tutorial.",
            "team.harvest --game Orchard.dll --target \"Orchard.AppleTree::Harvest()\" --out MyMod",
            [Output, new("--interactive", "Use new --interactive [--game Game.dll] to pick a method and Mod ID."),
             new("--game", "Reference this game assembly without copying it.", "Game.dll"),
             new("--entry", "Launch this managed app when --game is one of its libraries.", "App.dll"),
             new("--dynamic", "The entry loads --game by filename. List any other file-loaded libraries with --module."),
             Module,
             new("--target", "Choose a method listed by targets. A unique short class name works. Include parameters for overloads.", "Type::Method"),
             new("--expression", "Generate a value transform for one expression from targets --expressions.", "PATTERN"),
             new("--optional", "Skip a missing class. Generate a named target without a game assembly reference."),
             new("--at", "Choose a callback, transform the return value, or guard a void --call.", "head|return|tail|value|before|after|condition"),
             new("--call", "One-based number from targets --calls. Default before.", "NUMBER", Repeat: true),
             new("--by-id", "Bind by the selected call's unique literal string argument, not its position."),
             new("--modify-arg", "Generate a ModifyArg transform for one --call. The argument index starts at zero.", "INDEX"), Library]),
        new("resolve", "profile.json", "Check plugin manifests and load order without opening DLLs.",
            "profile.json --json", [Json]),
        new("plan", "Host.dll", "Validate and weave in memory without executing the host or its handlers.",
            "Host.dll --mod Plugin.dll --out plan.json",
            [.. Planning, Json, new("--out", "Write a UTF-8 JSON plan to a new file instead of stdout. Never replaces a baseline.", "NEW_FILE")]),
        new("audit", "Host.dll", "Inspect bindings and conflicts. Exit 0 ready, 3 review, 2 blocked, 1 usage or file error.",
            "Host.dll --mod Plugin.dll --baseline plan.json --html report.html",
            [.. Planning, Baseline, Json, new("--html", "Save an offline audit report.", "NEW_FILE")]),
        new("run", "Host.dll", "Run in a fresh load context. Place host arguments after --, including --help.",
            "Host.dll --mod Plugin.dll -- --help", [.. Planning, Baseline]),
        new("weave", "Host.dll", "Export the selected managed dependencies to a new flat directory.",
            "Host.dll --mod Plugin.dll --out woven",
            [.. Planning, Baseline, new("--verify-il", "Run trusted ILVerify on every staged DLL before publishing.", "PATH"), Output]),
        new("refmap", "Plugin.dll", "Extract a compiled plugin map as JSON. Without --out it goes to stdout.",
            "Plugin.dll --environment production --out map.json", [Environment, new("--out", "Save the JSON map.", "NEW_FILE"), Json]),
        new("locals", "Host.dll Namespace.Type::Method", "Inspect original slots and proven assignments for each overload.",
            "Host.dll Example.Counter::Add --json", [Library, Json]),
        new("schema", "NAME", "Export an offline JSON Schema for profile, manifest, mapping, refmap, plan, audit or resolve.",
            "manifest --out plugin.schema.json", [new("--out", "Save the schema instead of writing to stdout.", "NEW_FILE")]),
        new("explain", "[CODE]", "Look up a compiler check or related weaver diagnostic offline.",
            "AM134 --weaver", [new("--weaver", "Show direct AM guidance, including codes with related compiler checks."), Json])
    ];

    private static Command Find(string name) => Commands.FirstOrDefault(c => c.Name == name)
        ?? throw new UsageException($"Unknown command '{name}'.");

    private static void Help(Command? command)
    {
        Console.WriteLine($"Astra Mixin {Version}  |  .NET 11");
        if (command == null)
        {
            foreach (var item in Commands)
                Console.WriteLine($"  astra-mixin {item.Name} {item.Operands}{(item.Options.Contains(Output) ? " --out NEW_DIRECTORY" : "")} [options]");
            Console.WriteLine("Use astra-mixin <command> --help for options and an example. Use --version [--json] for version details.");
            Console.WriteLine("Use trusted managed assemblies only. Explicit providers run code during planning, including audit.");
            return;
        }
        string suffix = command.Name == "run" ? " [-- args...]" : "";
        Console.WriteLine($"astra-mixin {command.Name} {command.Operands} [options]{suffix}");
        if (command.Name == "new")
            Console.WriteLine("astra-mixin new --interactive [--game Game.dll] [--entry App.dll] [--out NEW_DIRECTORY]");
        Console.WriteLine(command.Description);
        foreach (var option in command.Options)
        {
            string spec = option.Name + (option.Value == null ? "" : " " + option.Value);
            string note = option.Repeat ? " Repeatable." : !option.Required ? "" :
                command.Name == "new" ? " Required unless interactive." : " Required.";
            Console.WriteLine($"  {spec,-28} {option.Description}{note}");
        }
        if (command.Name is "plan" or "audit" or "run" or "weave")
            Console.WriteLine("Use trusted assemblies only. Explicit providers execute code even during plan and audit.");
        Console.WriteLine($"Example: astra-mixin {command.Name} {command.Example}");
    }

    public string Name { get; }
    public string[] Operands { get; }
    public string[] Forwarded { get; }
    private readonly List<(string Name, string Value)> _options = [];
    public bool Has(string name) => _options.Any(item => item.Name == name);
    public string? this[string name] => _options.FirstOrDefault(item => item.Name == name).Value;
    public string[] Values(string name) => _options.Where(item => item.Name == name).Select(item => item.Value).ToArray();

    public List<string> ModPaths()
    {
        List<string> paths = [];
        foreach (var (name, value) in _options)
            if (name == "--mod") paths.Add(value);
            else if (name == "--mods")
                paths.AddRange(Directory.EnumerateFiles(value)
                    .Where(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal));
        return paths;
    }

    public static CommandLine? Parse(string[] args)
    {
        if (args is ["--version", "--json"]) { Console.WriteLine(Formats.VersionJson()); return null; }
        if (args is ["--version"]) { Console.WriteLine(Version); return null; }
        if (args is [] or ["--help"] or ["-h"] or ["help"]) { Help(null); return null; }
        if (args is ["help", var topic]) { Help(Find(topic)); return null; }
        var command = Find(args[0]);
        int end = command.Name == "run" ? Array.IndexOf(args, "--", 1) : -1;
        if (end < 0) end = args.Length;
        if (args.AsSpan(1, end - 1).Contains("--help") || args.AsSpan(1, end - 1).Contains("-h"))
        {
            Help(command);
            return null;
        }
        return new(command, args[1..end], end == args.Length ? [] : args[(end + 1)..]);
    }

    private CommandLine(Command command, string[] args, string[] forwarded)
    {
        Name = command.Name;
        Forwarded = forwarded;
        static bool IsValue(string arg) => !string.IsNullOrWhiteSpace(arg) && !arg.StartsWith('-');
        string[] operands = command.Operands.Split(' ');
        bool guided = Name == "new" && args.Contains("--interactive");
        int count = guided || Name == "explain" && (args.Length == 0 || !IsValue(args[0])) ? 0 : operands.Length;
        for (int i = 0; i < count; i++)
            if (i >= args.Length || !IsValue(args[i]))
                throw new UsageException($"Expected {operands[i]} for '{Name}'.", Name);
        Operands = args[..count];
        for (int i = count; i < args.Length; i++)
        {
            var token = args[i];
            var option = command.Options.FirstOrDefault(o => o.Name == token)
                ?? throw new UsageException($"Unexpected argument '{token}' for '{Name}'." +
                    (Name == "run" ? " Use -- before host arguments." : ""), Name);
            if (!option.Repeat && Has(token)) throw new UsageException($"Duplicate option '{token}'.", Name);
            if (option.Value == null) _options.Add((token, ""));
            else if (++i >= args.Length || !IsValue(args[i]) &&
                !(token == "--expression" && args[i].StartsWith('-') && !args[i].StartsWith("--", StringComparison.Ordinal)))
                throw new UsageException($"Missing value for {token}. Expected {option.Value}.", Name);
            else _options.Add((token, args[i]));
        }
        foreach (var option in command.Options)
            if (option.Required && !Has(option.Name) && !guided)
                throw new UsageException($"Specify {option.Name} {option.Value}.", Name);
        if (Has("--profile") && (Has("--mod") || Has("--mods")))
            throw new UsageException("--profile cannot be combined with --mod or --mods.", Name);
        if (Has("--find") && Has("--calls") || Has("--expressions") && (Has("--find") || Has("--calls")))
            throw new UsageException("Choose one of --find, --calls or --expressions.", Name);
        if (Has("--expression") && (!Has("--game") || !Has("--target") || Has("--interactive") || Has("--call") ||
            Has("--at") || Has("--modify-arg") || Has("--by-id") || Has("--optional")))
            throw new UsageException("Use --expression with --game and --target, without other patch selectors or --optional.", Name);
        if (Has("--show-strings") && !Has("--calls"))
            throw new UsageException("Use --show-strings with --calls.", Name);
        if (Name == "new" && (Has("--module") && !Has("--dynamic") || Has("--dynamic") && !Has("--entry")))
            throw new UsageException("Use --entry App.dll --dynamic when the game loads the target library by filename.", Name);
        if (guided)
        {
            if (Has("--at") || Has("--target") || Has("--call") || Has("--by-id") || Has("--modify-arg"))
                throw new UsageException("Choose the method and callback location interactively, or omit --interactive.", Name);
        }
        else if (Name == "new")
        {
            if (Has("--by-id") && !Has("--call"))
                throw new UsageException("--by-id requires --call NUMBER.", Name);
            if (Has("--modify-arg") && (Has("--at") || Values("--call").Length != 1 ||
                !int.TryParse(this["--modify-arg"], out int index) || index < 0))
                throw new UsageException("--modify-arg needs a zero-based index, one --call and no --at.", Name);
            if (Has("--game") != Has("--target") || !Has("--game") && (Has("--at") || Has("--lib") || Has("--entry") || Has("--call") || Has("--optional")))
                throw new UsageException("Use --game and --target together. Find a method with 'astra-mixin targets Game.dll'.", Name);
            if (this["--at"] == "condition" && Values("--call").Length != 1)
                throw new UsageException("--at condition requires exactly one void --call NUMBER.", Name);
            if (Has("--call") ? this["--at"] is not (null or "before" or "after" or "condition") :
                this["--at"] is not (null or "head" or "return" or "tail" or "value"))
                throw new UsageException("Choose --at head, return, tail or value. Use --call NUMBER with --at before, after or condition.", Name);
        }
    }
}
