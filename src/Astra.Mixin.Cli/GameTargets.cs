using System.Text.Json;
using Astra.Mixin.Weaver;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Cli;

// Only plain data leaves the metadata graph. No game assembly is loaded into the CLI.
internal sealed record GameTarget(string Selector, string Owner, string Method, string Result,
    string[] Arguments, string[] ParameterNames, string Point, bool UseNameof, bool Static,
    bool Runnable, string Host, string[] References, string[] Libraries, GameCall[] Calls, bool After,
    string? OptionalAssembly, string MetadataName, bool ById, int? ModifyArgument, string[] Modules,
    ExpressionChoice? Expression = null);

internal static partial class GameTargets
{
    private sealed record Candidate(string Name, string Selector, string ReturnType, bool Static,
        bool HasReturn, string? Reason);

    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["System.Void"] = "void", ["System.Boolean"] = "bool", ["System.Char"] = "char",
        ["System.Byte"] = "byte", ["System.SByte"] = "sbyte", ["System.Int16"] = "short",
        ["System.UInt16"] = "ushort", ["System.Int32"] = "int", ["System.UInt32"] = "uint",
        ["System.Int64"] = "long", ["System.UInt64"] = "ulong", ["System.Single"] = "float",
        ["System.Double"] = "double", ["System.Decimal"] = "decimal", ["System.String"] = "string",
        ["System.Object"] = "object"
    };

    // Metadata names are input, not C# source. Escape keywords, including in namespaces.
    private static bool Identifier(string s) => s.Length > 0 && (s[0] == '_' || char.IsLetter(s[0])) &&
        s.All(c => c == '_' || char.IsLetterOrDigit(c));

    private static readonly HashSet<string> Keywords = new((
        "abstract as base bool break byte case catch char checked class const continue decimal default delegate " +
        "do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface " +
        "internal is lock long namespace new null object operator out override params private protected public readonly " +
        "ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint " +
        "ulong unchecked unsafe ushort using virtual void volatile while __arglist __makeref __reftype __refvalue").Split(' '));

    private static string Escape(string name) => Keywords.Contains(name) ? "@" + name : name;

    private static string? TypeName(TypeReference type, HashSet<string>? scopes = null)
    {
        if (type is ArrayType)
        {
            string ranks = "";
            while (type is ArrayType array)
            {
                if (!array.IsVector && array.Rank is < 2 or > 32) return null;
                ranks += "[" + new string(',', array.Rank - 1) + "]";
                type = array.ElementType;
            }
            return TypeName(type, scopes) is { } item ? item + ranks : null;
        }
        if (type is GenericInstanceType generic)
        {
            if (generic.DeclaringType != null) return null;
            var open = NamedType(generic.ElementType, scopes);
            var args = generic.GenericArguments.Select(t => TypeName(t, scopes)).ToArray();
            return open == null || args.Contains(null) ? null : $"{open}<{string.Join(", ", args)}>";
        }
        if (type is TypeSpecification or GenericParameter || type.HasGenericParameters) return null;
        return NamedType(type, scopes);
    }

    private static string? NamedType(TypeReference type, HashSet<string>? scopes)
    {
        if (type.Scope is AssemblyNameReference scope && AssemblyGraph.IsFramework(scope.Name) &&
            Aliases.TryGetValue(type.FullName, out string? alias)) return alias;
        var def = type.Resolve();
        if (def == null) return null;
        for (var t = def; t != null; t = t.DeclaringType)
            if (!(t.IsPublic || t.IsNestedPublic) || t.DeclaringType?.HasGenericParameters == true) return null;
        var parts = type.FullName.Split('`')[0].Replace('/', '.').Split('.');
        if (!parts.All(Identifier)) return null;
        if (scopes != null) IncludeHierarchy(def, scopes);
        return "global::" + string.Join(".", parts.Select(Escape));
    }

    // C# can need the inherited interfaces even when the handler takes only a receiver.
    private static void IncludeHierarchy(TypeDefinition definition, HashSet<string> scopes)
    {
        var pending = new Stack<TypeReference>();
        var seen = new HashSet<TypeDefinition>();
        pending.Push(definition);
        while (pending.TryPop(out var reference))
        {
            if (reference is GenericParameter) continue;
            if (reference is GenericInstanceType generic)
                foreach (var argument in generic.GenericArguments) pending.Push(argument);
            if (reference.Scope is AssemblyNameReference scope && AssemblyGraph.IsFramework(scope.Name)) continue;
            if (reference.Resolve() is not { } type || !seen.Add(type)) continue;
            scopes.Add(type.Module.Assembly.Name.Name);
            if (type.BaseType != null) pending.Push(type.BaseType);
            foreach (var item in type.Interfaces) pending.Push(item.InterfaceType);
        }
    }

    private static string Display(string type) => type.Replace("global::", "").Replace("@", "");

    private static IEnumerable<MethodDefinition> Methods(AssemblyDefinition assembly) =>
        assembly.MainModule.GetTypes().Where(t => !t.Name.StartsWith('<') && !t.IsInterface && !t.IsValueType)
            .SelectMany(t => t.Methods).Where(m => !m.IsConstructor && !m.Name.StartsWith('<'));

    private static string Name(MethodDefinition m) => m.DeclaringType.FullName.Replace('/', '.') + "::" + m.Name;

    private static Candidate Describe(MethodDefinition m)
    {
        string? reason = null;
        if (m.HasGenericParameters || m.DeclaringType.HasGenericParameters)
            reason = "Generic target. Specify closed types in a handwritten mixin.";
        else if (!Identifier(m.Name) || TypeName(m.DeclaringType) == null)
            reason = "The template needs a public class and a C# method name.";
        else if (!Planner.Supported(m))
            reason = "Use a synchronous IL method without ref/out, pointers or ref-like types.";

        string Format(TypeReference t)
        {
            if (reason == null && TypeName(t) is { } code) return Display(code);
            reason ??= "The signature contains a type the template cannot name in C#.";
            return t.FullName;
        }
        var args = m.Parameters.Select(p => Format(p.ParameterType)).ToArray();
        var result = Format(m.ReturnType);
        string name = Name(m);
        return new(name, $"{name}({string.Join(",", args)})", result, m.IsStatic,
            reason == null && m.Body.Instructions.Any(i => i.OpCode == OpCodes.Ret), reason);
    }

    private static string Line(Candidate c) =>
        $"{c.Selector} -> {c.ReturnType}" + (c.Static ? " [static]" : "") +
        (c.Reason != null ? $" [skip: {c.Reason}]" : c.HasReturn ? "" : " [--at head only]");

    private static AssemblyGraph.Input Open(AssemblyGraph graph, string game)
    {
        var host = graph.Entry(game);
        host.CheckOriginal();
        host.CheckWritable();
        return host;
    }

    private static void Discover(AssemblyGraph graph, AssemblyGraph.Input host, string[] libraries, string? entry)
    {
        // Game assemblies and their dependencies can be deployed next to the launcher.
        if (entry != null) libraries = [.. libraries, Path.GetDirectoryName(Path.GetFullPath(entry))!];
        graph.Discover(host, [], libraries);
    }

    private static Candidate[] Search(AssemblyDefinition assembly, string? filter, int limit = int.MaxValue)
    {
        var parts = filter?.Split("::", 2);
        bool Match(MethodDefinition method)
        {
            const StringComparison mode = StringComparison.OrdinalIgnoreCase;
            if (parts is not [var owner, var member] || owner.Length == 0)
                return filter == null || Name(method).Contains(filter, mode);
            string type = method.DeclaringType.FullName.Replace('/', '.');
            return (type.Equals(owner, mode) || type.EndsWith("." + owner, mode)) && method.Name.StartsWith(member, mode);
        }
        return Methods(assembly).Where(Match).Take(limit).Select(Describe)
            .OrderBy(m => m.Selector, StringComparer.Ordinal).ToArray();
    }

    public static int List(string game, string[] libraries, string? filter, string? calls, bool json, bool showStrings,
        string? expressions)
    {
        using var graph = new AssemblyGraph();
        var host = Open(graph, game);
        Discover(graph, host, libraries, null);
        if (expressions != null)
        {
            WriteExpressions(graph, Resolve(host, expressions, "targets").Method, json);
            return 0;
        }
        if (calls != null)
        {
            var selected = Resolve(host, calls, "targets");
            WriteCalls(Calls(selected.Method, showStrings), json, showStrings);
            return 0;
        }
        var items = Search(host.Definition, filter);
        if (json) Console.WriteLine(JsonSerializer.Serialize(items, new JsonSerializerOptions { WriteIndented = true }));
        else if (items.Length == 0) Console.WriteLine("No matching methods. Try a shorter --find filter.");
        else foreach (var item in items) Console.WriteLine(Line(item));
        return 0;
    }

    public static (string Id, GameTarget Target)? Prompt(string? game, string[] libraries, string? entry, string? output,
        bool optional, string[]? extraModules)
    {
        static string? Ask(string label)
        {
            Console.Write(label + "  ");
            string? input = Console.ReadLine()?.Trim();
            return input == ":q" ? null : input;
        }
        Console.WriteLine("Astra Mixin · 创建游戏 Mod    输入 :q 退出");
        string sample = File.Exists("demo/orchard/Orchard.dll") ? "demo/orchard/Orchard.dll" :
            "samples/Orchard/bin/Release/net11.0/Orchard.dll";
        bool example = false;
        if (game == null)
        {
            var path = Ask("游戏 DLL 路径" + (File.Exists(sample) ? "（回车体验果园）" : ""));
            if (path == null) return null;
            example = path.Length == 0 && File.Exists(sample);
            game = example ? sample : path.Trim('"');
            if (game.Length == 0) throw new UsageException("请输入游戏 DLL 的路径。", "new");
        }
        using var graph = new AssemblyGraph();
        var host = Open(graph, game);
        Console.WriteLine($"已读取 {host.Name}。选择目标时不会启动游戏。");
        if (host.Definition.EntryPoint == null)
        {
            while (true)
            {
                if (entry == null)
                {
                    var path = Ask("这是类库。输入游戏入口 DLL 的路径，或回车只检查注入计划");
                    if (path == null) return null;
                    if (path.Length == 0) break;
                    entry = path.Trim('"');
                }

                // Check the relationship before the user spends time choosing a hook.
                // A missing static reference alone never enables a dynamic target.
                if (extraModules == null && !ReferencesTarget(host, entry, libraries, []))
                {
                    Console.WriteLine($"{Path.GetFileName(entry)} 没有静态引用 {host.Name}.dll。");
                    var mode = Ask("游戏按文件名加载此 DLL 时选 1，换入口选 2，回车只检查计划");
                    if (mode == null) return null;
                    if (mode == "") { entry = null; break; }
                    if (mode == "2") { entry = null; continue; }
                    if (mode != "1") continue;
                    var modules = new List<string>();
                    while (true)
                    {
                        var file = Ask("其他按文件名加载的 DLL（逐个输入路径，回车结束）");
                        if (file == null) return null;
                        if (file == "") break;
                        modules.Add(file.Trim('"'));
                    }
                    extraModules = modules.ToArray();
                }
                if (extraModules != null)
                {
                    ReferencesTarget(host, entry, libraries, [host.Image.FilePath, .. extraModules]);
                    Console.WriteLine($"文件加载模式 · {Path.GetFileName(entry)} → {host.Name}.dll，其他模块 {extraModules.Length} 个。");
                }
                else Console.WriteLine($"已确认 {Path.GetFileName(entry)} 静态引用 {host.Name}.dll。");
                break;
            }
            if (entry == null) Console.WriteLine("仅检查计划。不会启动游戏。");
        }
        Discover(graph, host, libraries, entry);
        Candidate picked;
        while (true)
        {
            var query = Ask(example ? "输入类名或方法名（回车查看 Harvest）" : "输入类名或方法名的一部分");
            if (query == null) return null;
            if (query.Length == 0 && !example) continue;
            var list = Search(host.Definition, query.Length == 0 ? "Harvest" : query, 31);
            if (list.Length == 0) { Console.WriteLine("没有找到方法，请缩短关键词。"); continue; }
            if (list.Length > 30) { Console.WriteLine("超过 30 个结果，请缩小范围，例如 AppleTree::Harvest。"); continue; }
            for (int i = 0; i < list.Length; i++) Console.WriteLine($"  {i + 1}. {Line(list[i])}");
            int index;
            while (true)
            {
                var number = Ask("输入方法编号，回车重新搜索");
                if (number == null) return null;
                if (number == "") { index = 0; break; }
                if (int.TryParse(number, out index) && index >= 1 && index <= list.Length)
                {
                    if (list[index - 1].Reason == null) break;
                    Console.WriteLine($"该方法无法自动生成模板。{list[index - 1].Reason}");
                }
                else Console.WriteLine($"请输入 1 到 {list.Length} 之间的编号。");
            }
            if (index == 0) continue;
            picked = list[index - 1];
            break;
        }
        var resolved = Resolve(host, picked.Selector, "new");
        string point;
        (TypeReference Type, ExpressionChoice Choice)? expression = null;
        string[] choices = [];
        int? modifyArgument = null;
        bool byId = false;
        bool value = picked.HasReturn && resolved.Method.ReturnType.MetadataType != MetadataType.Void;
        while (true)
        {
            var location = Ask((picked.HasReturn ? "1 正常返回时（默认）   2 方法开头   3 最后一处返回" :
                "2 方法开头（默认）") + (optional ? "" : "   4 调用前   5 调用后   6 修改调用参数（显示固定字符串）") +
                (value ? "   7 直接修改返回值" : "") + (optional ? "" : "   8 按条件执行 void 调用（显示固定字符串）   9 修改表达式结果"));
            if (location == null) return null;
            if (location == "") location = picked.HasReturn ? "1" : "2";
            if (value && location == "7") { point = "value"; break; }
            if (!optional && location == "9")
            {
                var expressions = WriteExpressions(graph, resolved.Method, false);
                if (expressions.Length == 0) continue;
                var number = Ask("选择一条表达式，回车返回上一步");
                if (number == null) return null;
                if (number == "") continue;
                if (!int.TryParse(number, out int index) || index < 1 || index > expressions.Length)
                {
                    Console.WriteLine("请输入列表中的表达式编号。");
                    continue;
                }
                var item = expressions[index - 1];
                var match = BindExpression(graph, resolved.Method, item.Pattern, item.Offset);
                if (match.Choice is { Count: > 1 } choice)
                {
                    Console.WriteLine($"AM131 · {item.Pattern} 共匹配 {choice.Count} 处。所选为第 {choice.Ordinal + 1} 处 IL_{item.Offset:X4}。");
                    if (choice.Context != null)
                        Console.WriteLine($"输入 c 使用唯一上下文 {choice.Context}，可避免同类运算调换顺序后选错。");
                    var answer = Ask($"按出现顺序定位（Require = {choice.Count}, Ordinal = {choice.Ordinal}），游戏更新后需复核。输入 y 确认，回车返回");
                    if (answer == null) return null;
                    if (choice.Context != null && answer.Equals("c", StringComparison.OrdinalIgnoreCase))
                        match = BindExpression(graph, resolved.Method, choice.Context);
                    else if (!answer.Equals("y", StringComparison.OrdinalIgnoreCase)) continue;
                }
                expression = match;
                point = "expression";
                break;
            }
            if (!optional && location is "6" or "8")
            {
                bool condition = location == "8";
                var calls = Calls(resolved.Method, readStrings: true);
                WriteCalls(calls, false, showStrings: true);
                if (calls.Length == 0) continue;
                var number = Ask("选择一个调用编号，回车返回上一步");
                if (number == null) return null;
                if (number == "") continue;
                if (!TryChoose(calls, [number], out var chosen) ||
                    (condition ? !chosen[0].ReturnsVoid : chosen[0].Arguments.Length == 0))
                {
                    Console.WriteLine(condition ? "请选择标有 void 的调用。" : "请选择列表中有参数的调用。");
                    continue;
                }
                var call = chosen[0];
                int index = 0;
                if (!condition)
                {
                    for (int i = 0; i < call.Arguments.Length; i++)
                        Console.WriteLine($"  [{i}] {Display(call.Arguments[i])}");
                    var arg = Ask("修改哪个参数？下标从 0 开始，不计实例本身");
                    if (arg == null) return null;
                    if (!int.TryParse(arg, out index) || (uint)index >= call.Arguments.Length)
                    {
                        Console.WriteLine("参数下标超出范围，请重新选择。");
                        continue;
                    }
                }
                if (call.UniqueLiteral)
                    Console.WriteLine($"已按 ID {QuoteLiteral(call.Literal!)} 定位，同名调用调换顺序后仍会匹配。");
                else
                {
                    var answer = Ask("没有可唯一识别的固定字符串。是否改按调用顺序定位？输入 y 确认，回车返回");
                    if (answer == null) return null;
                    if (!answer.Equals("y", StringComparison.OrdinalIgnoreCase)) continue;
                }
                byId = call.UniqueLiteral;
                choices = [number];
                modifyArgument = condition ? null : index;
                point = condition ? "condition" : "before";
                break;
            }
            if (!optional && location is "4" or "5")
            {
                var calls = Calls(resolved.Method);
                WriteCalls(calls, false);
                if (calls.Length == 0) continue;
                var numbers = Ask("选择调用编号，可用逗号多选，例如 2,5。回车返回上一步");
                if (numbers == null) return null;
                if (numbers == "") continue;
                choices = numbers.Split([',', '，'], StringSplitOptions.TrimEntries);
                if (!TryChoose(calls, choices, out _))
                {
                    Console.WriteLine("请输入列表中不重复的调用编号。");
                    choices = [];
                    continue;
                }
                point = location == "4" ? "before" : "after";
                break;
            }
            if (location != "2" && !(picked.HasReturn && location is "1" or "3")) continue;
            point = location switch { "2" => "head", "3" => "tail", _ => "return" };
            break;
        }
        while (true)
        {
            var id = Ask("Mod ID（例如 farm.harvest，默认 my.mod）");
            if (id == null) return null;
            if (id.Length == 0) id = "my.mod";
            if (output == null && PluginProfile.IsValidId(id) && Path.Exists(id))
            {
                Console.WriteLine($"已保留现有的 {id}，请换一个 Mod ID。");
                continue;
            }
            if (PluginProfile.IsValidId(id)) return (id, Select(graph, host, resolved, point, libraries, entry, choices, optional,
                byId, modifyArgument, extraModules, expression));
            Console.WriteLine("用点号分隔各段，以小写字母开头，可包含小写字母、数字和短横线。");
        }
    }

    public static GameTarget Select(string game, string[] libraries, string selector, string point, string? entry, string[] choices,
        bool optional, bool byId, int? modifyArgument, string[]? extraModules, string? expression)
    {
        using var graph = new AssemblyGraph();
        var host = Open(graph, game);
        Discover(graph, host, libraries, entry);
        var resolved = Resolve(host, selector, "new");
        return Select(graph, host, resolved, expression != null ? "expression" : point,
            libraries, entry, choices, optional, byId, modifyArgument, extraModules,
            expression == null ? null : BindExpression(graph, resolved.Method, expression));
    }

    private static (MethodDefinition Method, Candidate View) Resolve(AssemblyGraph.Input host, string selector, string command)
    {
        string key = selector.Split('(')[0].Trim();
        if (key.Split("::") is not [var owner, var member] ||
            string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(member))
            throw new UsageException("Use \"Namespace.Type::Method\" or copy a full selector from targets.", command);
        // Resolve a short class name only when it identifies exactly one declaring
        // type. Never select a namespace by enumeration order or signature alone.
        var candidates = Methods(host.Definition).Where(m => m.Name == member).ToArray();
        var exact = candidates.Where(m => Name(m) == key).ToArray();
        if (exact.Length == 0 && !owner.Contains('.'))
        {
            exact = candidates.Where(m => m.DeclaringType.Name == owner).ToArray();
            if (exact.Select(m => m.DeclaringType).Distinct().Take(2).Count() > 1)
                throw new UsageException($"Ambiguous type '{owner}'. Use the full selector:\n" +
                    string.Join("\n", exact.Take(10).Select(Describe).Select(Line)), command);
        }
        var methods = exact
            .Select(m => (Method: m, View: Describe(m))).ToArray();
        static string Compact(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c)));
        var matches = methods.Where(pair => selector.Trim() == key ||
            Compact(key + pair.View.Selector[pair.View.Name.Length..]) == Compact(selector) ||
            Compact($"{key}({string.Join(",", pair.Method.Parameters.Select(p => p.ParameterType.FullName))})") == Compact(selector))
            .ToArray();
        if (matches.Length != 1)
        {
            var hints = methods.Length == 0
                ? Methods(host.Definition).Where(m => m.Name.Equals(member, StringComparison.OrdinalIgnoreCase) ||
                    m.DeclaringType.FullName.Replace('/', '.').Equals(owner, StringComparison.OrdinalIgnoreCase)).Take(10).Select(Describe)
                : methods.Select(p => p.View);
            throw new UsageException($"Expected one method for '{selector}', matched {matches.Length}. " +
                "Copy the exact selector from targets, including parameters for overloads.\n" +
                string.Join("\n", hints.Select(Line)), command);
        }
        if (matches[0].View.Reason is { } reason) throw new UsageException($"{selector}: {reason}", command);
        return matches[0];
    }

    private static bool ReferencesTarget(AssemblyGraph.Input host, string entry, string[] libraries, string[] modules)
    {
        if (host.Definition.EntryPoint != null)
            throw new UsageException("--game already has an entry point. Omit --entry.", "new");
        using var app = new AssemblyGraph();
        var main = app.Entry(entry);
        main.CheckOriginal();
        if (main.Definition.EntryPoint == null)
            throw new UsageException("--entry must be a managed application with an entry point.", "new");
        app.Discover(main, [], [.. libraries, Path.GetDirectoryName(host.Image.FilePath)!], modules);
        return app.Dependencies.Any(d => d.Name == host.Name && d.Image.Bytes.Span.SequenceEqual(host.Image.Bytes.Span));
    }

    private static GameTarget Select(AssemblyGraph graph, AssemblyGraph.Input host, (MethodDefinition Method, Candidate View) resolved,
        string point, string[] libraries, string? entry, string[] choices, bool optional, bool byId, int? modifyArgument,
        string[]? extraModules, (TypeReference Type, ExpressionChoice Choice)? expression)
    {
        var (method, view) = resolved;
        if (!view.HasReturn && point is "return" or "tail" or "value")
            throw new UsageException($"{view.Selector} has no normal return. Use --at head.", "new");
        if (point == "value" && method.ReturnType.MetadataType == MetadataType.Void)
            throw new UsageException($"{view.Selector} returns void. Use --at return for a callback.", "new");

        // Use the same graph rules as run, and reject a different revision of the target library.
        string[] modules = extraModules == null ? [] : [host.Image.FilePath, .. extraModules.Select(Path.GetFullPath)];
        if (entry != null)
        {
            if (!ReferencesTarget(host, entry, libraries, modules))
                throw new UsageException($"--entry does not reference the selected {host.Name} DLL. " +
                    "If the game loads it by filename from its binary folder, use --dynamic.", "new");
            libraries = [.. libraries, Path.GetDirectoryName(host.Image.FilePath)!];
            entry = Path.GetFullPath(entry);
        }

        var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        GameCall[] calls = [];
        if (choices.Length != 0)
        {
            var options = Calls(method, byId);
            if (!TryChoose(options, choices, out calls))
                throw new UsageException($"Use distinct --call numbers from targets --calls \"{view.Selector}\".", "new");
            if (point == "condition" && (calls.Length != 1 || !calls[0].ReturnsVoid))
                throw new UsageException("--at condition requires a single void call. Use --at before or after for other calls.", "new");
            if (byId && calls.Any(c => !c.UniqueLiteral))
                throw new UsageException("--by-id needs a unique literal in a single string parameter. Check --calls with --show-strings.", "new");
            if (modifyArgument is int index && (uint)index >= calls[0].Arguments.Length)
                throw new UsageException($"--modify-arg index {index} is outside this call's {calls[0].Arguments.Length} arguments.", "new");
            foreach (var call in calls) scopes.UnionWith(call.Scopes);
        }
        string[] args = method.Parameters.Select(p => TypeName(p.ParameterType, scopes)!).ToArray();
        string result = TypeName(expression?.Type ?? method.ReturnType, scopes)
            ?? throw new UsageException("The result type is not accessible from a generated C# mod.", "new");
        string metadataName = method.DeclaringType.FullName.Replace('/', '+');
        if (optional && (calls.Length != 0 || scopes.Any(s => !AssemblyGraph.IsFramework(s)) ||
                         !OptionalTargetName.Valid(host.Name, metadataName)))
            throw new UsageException("--optional templates require Head, Return, Tail or value and a signature using only framework types.", "new");
        if (!optional) IncludeHierarchy(method.DeclaringType, scopes);
        var references = graph.Dependencies.Where(d => scopes.Contains(d.Name)).Select(d => d.Image.FilePath);
        var reserved = new HashSet<string>(StringComparer.Ordinal) { "self", "callback" };
        if (point is "value" or "expression") reserved.Add("current");
        string ParameterName(ParameterDefinition parameter)
        {
            string name = Identifier(parameter.Name) ? parameter.Name : $"arg{parameter.Index}";
            while (!reserved.Add(name)) name += "_";
            return Escape(name);
        }
        bool useNameof = !optional && method.IsPublic && !method.IsSpecialName;
        return new(view.Selector, TypeName(method.DeclaringType)!, useNameof ? Escape(method.Name) : method.Name, result,
            args, method.Parameters.Select(ParameterName).ToArray(),
            point switch { "head" => "Head", "tail" => "Tail", "before" or "after" => "Invoke",
                "expression" => "ModifyExpressionValue",
                "value" => "ModifyReturnValue", "condition" => "WrapWithCondition", _ => "Return" },
            useNameof, method.IsStatic, entry != null || host.Definition.EntryPoint != null,
            entry ?? host.Image.FilePath, optional ? [] : [host.Image.FilePath, .. references], libraries, calls, point == "after",
            optional ? host.Name : null, metadataName, byId, modifyArgument, modules, expression?.Choice);
    }
}
