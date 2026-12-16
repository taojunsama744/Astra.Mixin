using System.Xml.Linq;

namespace Astra.Mixin.Cli;

internal static class GameTemplate
{
    public static void Write(string folder, string id, GameTarget target)
    {
        string Relative(string path)
        {
            string relative = Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/');
            // The path participates in MSBuild evaluation as well as XML serialization.
            if (relative.Any(char.IsControl) || relative.IndexOfAny(['"', ';', '%', '*', '?', '\\']) >= 0 ||
                relative.Contains("$(") || relative.Contains("@("))
                throw new UsageException($"Choose a plain project, SDK or game path without MSBuild expressions: {path}", "new");
            return relative;
        }

        void Save(string file, string content) =>
            File.WriteAllText(Path.Combine(folder, file), content.TrimEnd() + "\n");

        // Run from the game's folder so that relative content paths still resolve.
        // Keep all references relative to the mod project so the kit can move as a unit.
        string ProjectPath(string path)
        {
            var relative = Relative(path);
            return Path.IsPathRooted(relative) ? relative : "$(MSBuildProjectDirectory)/" + relative;
        }

        string assembly = "AstraPlugin." + id;
        string game = ProjectPath(target.Host);
        string tool = ProjectPath(typeof(GameTemplate).Assembly.Location);
        string args = $"\"{game}\" --mod \"$(MSBuildProjectDirectory)/bin/$(Configuration)/net11.0/{assembly}.dll\" $(AstraTestMods)";
        foreach (var path in target.Libraries) args += $" --lib \"{ProjectPath(path)}\"";
        foreach (var path in target.Modules) args += $" --module \"{ProjectPath(path)}\"";
        args += " $(AstraReturnPolicy) $(AstraExpressionPolicy)";
        string preview = $"\"{tool}\" plan {args}";
        string launch = $"\"{tool}\" run {args} --";
        if (target.Modules.Length > 0) launch += " $(AstraGameArguments)";

        var references = new XElement("ItemGroup",
            new XElement("PackageReference", new XAttribute("Include", "Astra.Mixin"),
                new XAttribute("Version", $"[{CommandLine.Version}]")));
        foreach (string path in target.References)
        {
            string hint = Relative(path);
            references.Add(new XElement("Reference", new XAttribute("Include", Path.GetFileNameWithoutExtension(hint)),
                new XAttribute("HintPath", hint), new XAttribute("Private", "false")));
        }
        var properties = new XElement("PropertyGroup",
            new XElement("AstraReturnPolicy", new XAttribute("Condition", "'$(AstraStrictReturns)' == 'true'"), "--strict-returns"),
            new XElement("AstraExpressionPolicy", new XAttribute("Condition", "'$(AstraStrictExpressions)' == 'true'"), "--strict-expressions"),
            new XElement("TargetFramework", "net11.0"),
            new XElement("AssemblyName", assembly),
            new XElement("DefaultItemExcludes", "$(DefaultItemExcludes);Mods/**"),
            new XElement("AstraTestMods", new XAttribute("Condition", "Exists('Mods')"),
                "--mods \"$(MSBuildProjectDirectory)/Mods\""),
            new XElement("RunCommand", "dotnet"),
            new XElement("RunWorkingDirectory", ProjectPath(Path.GetDirectoryName(target.Host)!)),
            new XElement("RunArguments", target.Runnable ? launch : preview));
        if (target.Runnable)
            properties.Add(new XElement("RunArguments", new XAttribute("Condition", "'$(AstraCheck)' == 'true'"), preview));
        var feed = PluginTemplate.LocalFeed();
        if (feed != null)
            properties.Add(new XElement("RestoreSources", ProjectPath(feed)));
        Save("Mod.csproj", new XElement("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk"), properties, references).ToString());
        Save("Mixin.cs", Source(id, target));
        Directory.CreateDirectory(Path.Combine(folder, "Mods"));
        Save("Mods/README.md", """
            Put other trusted mod entry DLLs here. This project loads automatically. Keep game and framework DLLs outside this folder.

            把要一起测试的其他 Mod 入口 DLL 放在这里。只放可信文件。不要放本工程自己的 DLL、游戏或框架 DLL。
            """);
        static string Script(string options) => $$"""
            @echo off
            setlocal EnableExtensions DisableDelayedExpansion
            pushd "%~dp0" || exit /b 1
            if defined DOTNET_ROOT set "PATH=%DOTNET_ROOT%;%PATH%"
            if exist "%ProgramFiles%\dotnet\dotnet.exe" set "PATH=%ProgramFiles%\dotnet;%PATH%"
            if defined ProgramW6432 if exist "%ProgramW6432%\dotnet\dotnet.exe" set "PATH=%ProgramW6432%\dotnet;%PATH%"
            dotnet run --project Mod.csproj -c Release{{options}}
            set "STATUS=%errorlevel%"
            popd
            if /i not "%~1"=="--no-pause" pause
            exit /b %STATUS%
            """;
        Save("Start.cmd", Script(""));
        Save("Check.cmd", Script(" --property:AstraCheck=true"));
        Save("Check-Strict.cmd", Script(" --property:AstraCheck=true --property:AstraStrictReturns=true --property:AstraStrictExpressions=true"));
        string behavior = target.Modules.Length > 0
            ? "在单独的 .NET 11 进程中启动。游戏的二进制目录是临时副本，退出即清理。请在启动前配置独立的存档目录和资源路径。"
            : target.Runnable
            ? "启动游戏并加载这个 Mod。游戏参数可以写在命令末尾的 -- 之后。"
            : "检查这个类库的织入计划。要运行游戏，请在创建工程时用 --entry 指定引用此类库的游戏入口，或使用已接入 Astra 的游戏加载器。";
        string selection = target.Expression != null ? $"修改表达式 `{target.Expression.Pattern}` 的结果。返回 current 可保留此前的计算和其他模组的修改。" +
            (target.Expression is { Count: > 1 } e ? $" 选中 {e.Count} 处中的第 {e.Ordinal + 1} 处，游戏更新后请复核顺序。" : "") :
            target.Calls.Length == 0 ? "" :
            (target.ById ? "按固定字符串定位，更新游戏后请核对 ID。" : "按同一重载的出现顺序定位，更新游戏后请核对位置。") +
            "\n\n" + string.Join("\n", target.Calls.Select(c => $"- {c.Number}. `{c.Owner.Replace("global::", "")}::{c.Member}` 第 {c.AtOrdinal + 1} 次")) +
            (target.ModifyArgument is int index ? $"\n\n修改参数下标 {index}，从 0 开始。返回原值会保留原来的玩法。" :
             target.Point == "WrapWithCondition" ? "\n\n返回 false 只跳过此调用，外层方法仍会继续。调用参数已经求值。" :
             $"\n\n在{(target.After ? "调用完成后" : "调用前")}触发。此处 callback.ReturnValue 代表外层返回值，赋值即取消。");
        string patch = target.ModifyArgument != null ? "ModifyArg" :
            target.Point is "ModifyReturnValue" or "ModifyExpressionValue" or "WrapWithCondition" ? target.Point : "At." + target.Point;
        string launchNote = target.Modules.Length > 0
            ? "The game runs in a separate .NET 11 process using a temporary copy. Configure a separate save directory and the asset paths first."
            : target.Runnable
            ? "This starts the game with your mod. Pass game arguments after --."
            : "This library has no entry point. Start checks the plan only. Supply --entry when generating a project for a playable host.";
        string edit = target.ModifyArgument is int argIndex
            ? $"Change argument {argIndex} (zero-based, excluding the receiver). Return `value` unchanged to preserve the original behavior."
            : target.Point switch
            {
                "WrapWithCondition" => "Return false to skip this call. Inputs have already been evaluated and the enclosing method continues.",
                "ModifyReturnValue" => "Use current as the starting value. It includes changes from earlier mods.",
                "ModifyExpressionValue" => $"Change the result of `{target.Expression!.Pattern}`. Return current to preserve earlier edits." +
                    (target.Expression is { Count: > 1 } choice ? $" Selected occurrence {choice.Ordinal + 1} of {choice.Count}. Recheck the order after game updates." : ""),
                "Invoke" => $"The callback runs {(target.After ? "after" : "before")} the selected call. Cancelling exits the enclosing method.",
                "Head" => "Edit ref parameters to change inputs. Cancel only when you want the method to return early.",
                "Tail" => "This callback runs only at the last return instruction. Earlier exits can bypass it.",
                _ => "Runs on a normal return. An uncaught exception bypasses the callback."
            };
        Save("README.md", $$"""
            # {{id}}

            ## English

            Edit `Mixin.cs` to change `{{target.Selector}}` with `{{patch}}`. {{edit}}
            {{(target.Calls.Length == 0 ? "" : target.ById ? "The call is selected by a literal string. Check its ID after a game update." : "The call is selected by occurrence within an overload. Recheck the order after a game update.")}}

            1. Run `dotnet run -c Release --property:AstraCheck=true` or `Check.cmd` to build and preview the plan without starting the game.
            2. If AM187 lists multiple writers, check their order. Use `Check-Strict.cmd` or add `--property:AstraStrictReturns=true` to block shared return writes. Exclusive conflicts always block.
               AM188 identifies shared expressions. `Check-Strict.cmd` checks both. Use `--property:AstraStrictExpressions=true` for expressions alone.
            3. Run `dotnet run -c Release` or `Start.cmd`. {{launchNote}}

            Build only with `dotnet build -c Release`. The output is `bin/Release/net11.0/{{assembly}}.dll`.
            {{(feed == null ? $"Configure a NuGet source containing Astra.Mixin {CommandLine.Version}." : "The local package source is already configured.")}}
            {{(target.OptionalAssembly == null ? "This project references the game DLL." : "A missing optional class is skipped. A present class must still match the selector.")}}

            To test another mod, put its trusted entry DLL in `Mods/`. Include its matching Portable PDB for source locations.
            Remove the other DLL to disable it. Keep the project, game and tools in the same relative locations.

            ## 中文

            目标为 `{{target.Selector}}`，使用 `{{patch}}`。
            {{selection}}
            打开 `Mixin.cs`，把注释里的例子换成你的游戏规则。默认保留游戏行为。

            先双击 `Check.cmd`，或执行 `dotnet run -c Release --property:AstraCheck=true`。它会编译并列出命中的方法、位置和一起加载的 Mod，不启动游戏。

            如果多个 Mod 可能改写同一返回值，普通检查会显示 AM187 和执行顺序。双击 `Check-Strict.cmd` 可将这种共享视为错误。要在运行时也拦截，用 `dotnet run -c Release --property:AstraStrictReturns=true`。独占替换冲突在两种模式下都会直接报错。
            AM188 表示多个 Mod 修改同一表达式。`Check-Strict.cmd` 会同时检查两类共享。仅要求表达式独占时使用 `--property:AstraStrictExpressions=true`。

            确认计划后，Windows 可双击 `Start.cmd`。也可以在此目录用 .NET 11 SDK 执行下列命令。

            ```sh
            dotnet run -c Release
            ```

            这会编译 Mod 并{{behavior}}
            只想编译时使用 `dotnet build -c Release`，成品在 `bin/Release/net11.0/{{assembly}}.dll`。
            {{(feed == null ? $"请在 NuGet 中配置含 Astra.Mixin {CommandLine.Version} 的包源。" : "已配置随包的离线 NuGet 源。")}}

            想同时试用其他 Mod，可以把可信的 Mod 入口 DLL 放入本工程的 `Mods` 目录。移出后再启动即可停用。
            需要在冲突提示中看到源码行号时，请把同一次构建生成的同名 Portable PDB 和 DLL 放在一起。也支持嵌入式 Portable PDB。编辑后先重新编译，行号对应构建时的源码。
            当前 Mod 已自动加载，不要重复放入。启动时使用游戏入口所在目录作为工作目录。

            {{(target.OptionalAssembly == null ? "工程直接引用游戏 DLL。" : "此类可选。编译不依赖游戏 DLL，试运行仍使用所选游戏。如果类存在，方法和签名仍须匹配。")}}
            移动工程时保留它与游戏和 Astra 工具的相对位置。
            """);
    }

    private static string Source(string id, GameTarget t)
    {
        bool head = t.Point == "Head";
        bool hasResult = t.Result != "void";
        string method = t.UseNameof ? $"nameof(GameType.{t.Method})" : $"\"{t.Method}\"";
        static string Types(string[] args) => args.Length == 0 ? "new global::System.Type[0]" :
            "new[] { " + string.Join(", ", args.Select(type => $"typeof({type})")) + " }";
        string Owner(GameCall site) => site.Owner == t.Owner ? "GameType" : site.Owner;
        string Filter(GameCall site) => t.ById ? $"StringArg = {GameTargets.QuoteLiteral(site.Literal!)}" :
            t.ModifyArgument != null || t.Point == "WrapWithCondition" ?
                $"Require = {site.SignatureCount}, Ordinal = {site.AtOrdinal}" : $"AtOrdinal = {site.AtOrdinal}";
        string Selector(GameCall site) =>
            $"Owner = typeof({Owner(site)}), Member = \"{site.Member}\",\n" +
            $"        CallParameterTypes = {Types(site.Arguments)}, {Filter(site)}";
        string declaration = t.OptionalAssembly == null
            ? $"using GameType = {t.Owner};\n\n[Mixin(typeof(GameType), Id = \"{id}\")]"
            : $"\n[OptionalMixin(\"{t.OptionalAssembly}\", \"{t.MetadataName}\", Id = \"{id}\")]";
        if (t.Expression != null)
        {
            // Preserve readable C# operators such as >= and + while still escaping the string literal.
            var pattern = System.Text.Json.JsonEncodedText.Encode(t.Expression.Pattern,
                System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping);
            string occurrence = t.Expression is { Count: > 1 } choice
                ? $", Require = {choice.Count}, Ordinal = {choice.Ordinal}" : "";
            var args = t.Arguments.Select((type, i) => $"{type} {t.ParameterNames[i]}").Prepend($"{t.Result} current");
            return $$"""
                using Astra.Mixin;
                {{declaration}}
                public static class GameMixin
                {
                    [ModifyExpressionValue({{method}}, ParameterTypes = {{Types(t.Arguments)}}{{occurrence}})]
                    [Expression("{{pattern}}")]
                    public static {{t.Result}} ChangeExpression({{string.Join(", ", args)}})
                    {
                        // Change this result and let the rest of the method run. 仅修改此处结果，后续运算照常执行。
                        return current;
                    }
                }
                """;
        }
        if (t.Point == "ModifyReturnValue")
        {
            var args = t.Arguments.Select((type, i) => $"{type} {t.ParameterNames[i]}").Prepend($"{t.Result} current");
            return $$"""
                using Astra.Mixin;
                {{declaration}}
                public static class GameMixin
                {
                    [ModifyReturnValue({{method}}, ParameterTypes = {{Types(t.Arguments)}})]
                    public static {{t.Result}} ChangeResult({{string.Join(", ", args)}})
                    {
                        // Start from current to preserve earlier edits. current 包含前面 Mod 的修改。
                        return current;
                    }
                }
                """;
        }
        if (t.ModifyArgument != null || t.Point == "WrapWithCondition")
        {
            var site = t.Calls.Single();
            string patch, signature, hint, result;
            if (t.ModifyArgument is int index)
            {
                string type = site.Arguments[index];
                patch = $"ModifyArg({method}, typeof({Owner(site)}), \"{site.Member}\", {index}";
                signature = $"{type} ChangeArgument({type} value)";
                hint = type is "int" or "float" or "double" or "long" or "decimal"
                    ? "To double the amount, try return value * 2; 数量翻倍。" : "Return the new argument value. 返回修改后的参数值。";
                result = "value";
            }
            else
            {
                var args = site.Arguments.Select((type, i) => $"{type} arg{i}");
                if (site.HasReceiver) args = args.Prepend($"{Owner(site)} receiver");
                patch = $"WrapWithCondition({method}, typeof({Owner(site)}), \"{site.Member}\"";
                signature = $"bool ShouldRun({string.Join(", ", args)})";
                hint = "Return false to skip only this call. 返回 false 只跳过此调用，外层方法继续。";
                result = "true";
            }
            return $$"""
                using Astra.Mixin;
                {{declaration}}
                public static class GameMixin
                {
                    [{{patch}},
                        ParameterTypes = {{Types(t.Arguments)}},
                        CallParameterTypes = {{Types(site.Arguments)}}, {{Filter(site)}})]
                    public static {{signature}}
                    {
                        // {{hint}}
                        return {{result}};
                    }
                }
                """;
        }
        var options = new List<string> { $"ParameterTypes = {Types(t.Arguments)}" };
        var extra = "";
        bool invoke = t.Calls.Length > 0;
        if (invoke)
        {
            options.Add("\n        " + Selector(t.Calls[0]));
            options.Add(t.After ? "\n        Shift = Shift.After" : "\n        Shift = Shift.Before");
            options.Add($"Require = {t.Calls.Length}");
            extra = string.Concat(t.Calls.Skip(1).Select(site => $"\n    [AlsoAt(At.Invoke, {Selector(site)})]"));
        }
        var parameters = new List<string>();
        if (!t.Static && t.OptionalAssembly == null)
        {
            options.Add("CaptureInstance = true");
            parameters.Add("GameType self");
        }
        if (head || invoke) options.Add("Cancellable = true");
        for (int i = 0; i < t.Arguments.Length; i++)
            parameters.Add($"{(head ? "ref " : "")}{t.Arguments[i]} {t.ParameterNames[i]}");
        parameters.Add((hasResult ? $"CallbackInfo<{t.Result}>" : "CallbackInfo") + " callback");
        string example = (head || invoke, t.Result) switch
        {
            (true, "void") => "Use callback.Cancel() to exit early. 按需提前结束外层方法。",
            (true, _) => "Use callback.CancelWith(default) to return early. 按需提前返回指定结果。",
            (_, "void") => "Add logic after a normal return. 在这里添加正常返回后的逻辑。",
            (_, "int" or "float" or "double" or "long" or "decimal") => "Uncomment the next line to double the result. 取消下一行注释让结果翻倍。\n        // callback.ReturnValue *= 2;",
            (_, "bool") => "To invert the result, use callback.ReturnValue = !callback.ReturnValue; 可反转判断。",
            _ => "Read or change callback.ReturnValue. 读取或修改返回结果。"
        };
        return $$"""
            using Astra.Mixin;
            {{declaration}}
            public static class GameMixin
            {
                [Inject({{method}}, At.{{t.Point}},
                    {{string.Join(", ", options).Replace(", \n", ",\n")}})]{{extra}}
                public static void On{{t.Method.TrimStart('@')}}({{string.Join(", ", parameters)}})
                {
                    // {{example}}
                }
            }
            """;
    }
}
