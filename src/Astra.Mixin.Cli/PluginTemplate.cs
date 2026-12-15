namespace Astra.Mixin.Cli;

internal static class PluginTemplate
{
    internal static string? LocalFeed()
    {
        foreach (var folder in new[] { Path.Combine(AppContext.BaseDirectory, "..", "packages"), "packages", "artifacts/packages" })
            if (File.Exists(Path.Combine(folder, $"Astra.Mixin.{CommandLine.Version}.nupkg")))
                return Path.GetFullPath(folder);
        return null;
    }

    internal static void Write(string folder, string id)
    {
        var version = CommandLine.Version;
        string assembly = "AstraPlugin." + id;
        Directory.CreateDirectory(Path.Combine(folder, "Host"));
        Directory.CreateDirectory(Path.Combine(folder, "Plugin"));
        void WriteFile(string path, string text) => File.WriteAllText(Path.Combine(folder, path), text.TrimEnd() + "\n");

        using var source = typeof(PluginTemplate).Assembly.GetManifestResourceStream("Pulse.cs")!;
        using var reader = new StreamReader(source);
        WriteFile("Host/Program.cs", reader.ReadToEnd());
        WriteFile("Host/Pulse.App.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <OutputType>Exe</OutputType>
                <ImplicitUsings>enable</ImplicitUsings>
                <Version>{{version}}</Version>
              </PropertyGroup>
            </Project>
            """);
        WriteFile("Plugin/Plugin.csproj", $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <AssemblyName>{{assembly}}</AssemblyName>
                <Version>1.0.0</Version>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Astra.Mixin" Version="{{version}}" />
                <ProjectReference Include="../Host/Pulse.App.csproj" Private="false" />
                <None Update="astra.mod.json" CopyToOutputDirectory="PreserveNewest" />
              </ItemGroup>
            </Project>
            """);
        WriteFile("Plugin/Bonus.cs", $$"""
            using Astra.Mixin;
            using Pulse;

            [Mixin(typeof(Meter), Id = "{{id}}.bonus")]
            public static class Bonus
            {
                [Inject(nameof(Meter.Record), At.Return, Order = 100)]
                public static void AddOne(int channel, int ticks, CallbackRef<int> callback)
                    => callback.ReturnValue = checked(callback.ReturnValue + 1);
            }
            """);
        WriteFile("Plugin/astra.mod.json", $$"""
            {
              "schema": 1,
              "id": "{{id}}",
              "version": "1.0.0",
              "assembly": "{{assembly}}.dll",
              "mixins": [{ "id": "{{id}}.bonus", "feature": "bonus" }]
            }
            """);
        WriteFile("profile.json", """
            {
              "schema": 1,
              "plugins": ["Plugin/bin/Release/net11.0/astra.mod.json"],
              "features": ["bonus"]
            }
            """);
        // Generate commands relative to the project so a bundle can move with its examples.
        string Quote(string path)
        {
            string relative = Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/');
            return "'" + relative.Replace("'", OperatingSystem.IsWindows() ? "''" : "'\"'\"'") + "'";
        }
        string? feed = LocalFeed();
        string sourceOption = feed != null ? " --source " + Quote(feed) : "";
        string cli = "dotnet " + Quote(typeof(PluginTemplate).Assembly.Location);
        if (Environment.ProcessPath is { } launcher &&
            Path.GetFileNameWithoutExtension(launcher).Equals("astra-mixin", StringComparison.OrdinalIgnoreCase))
        {
            // A tool installed with --tool-path may be absent from PATH.
            cli = (OperatingSystem.IsWindows() ? "& " : "") + Quote(launcher);
        }
        string setup = sourceOption.Length > 0 ? "已找到对应版本的本地包。" :
            $"请先在 NuGet 中配置包含 Astra.Mixin {version} 的包源，或在构建命令后加 `--source '<本地包目录>'`。";
        string shell = OperatingSystem.IsWindows() ? "powershell" : "sh";
        WriteFile("README.md", $$"""
            # {{id}}

            Run these commands from this directory with the .NET 11 SDK.
            {{(feed != null ? "The build command uses the matching local package source." : $"Configure a NuGet source containing Astra.Mixin {version} before you build.")}}

            在本目录使用 .NET 11 SDK 运行下列命令。{{setup}}

            ```{{shell}}
            dotnet build Plugin/Plugin.csproj -c Release{{sourceOption}}
            {{cli}} resolve profile.json
            {{cli}} run Host/bin/Release/net11.0/Pulse.App.dll --profile profile.json
            ```

            Expect `readings=4,13,2,18 units=1,17 accepted=4`. To disable the bonus, set `features` to `[]`
            in `profile.json` and repeat the last command. The readings return to `3,12,1,17`.
            Rebuild after editing `Plugin/Bonus.cs` or `Plugin/astra.mod.json`.

            初始输出为 `readings=4,13,2,18 units=1,17 accepted=4`。
            在 `profile.json` 中把 `features` 改为 `[]` 后再次运行，读数恢复为 `3,12,1,17`。
            修改 `Plugin/Bonus.cs` 或 `Plugin/astra.mod.json` 后请重新构建。
            """);
    }
}
