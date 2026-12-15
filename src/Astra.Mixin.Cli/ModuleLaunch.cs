using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Astra.Mixin.Cli;

// Some games load plugins using AppContext.BaseDirectory and private AssemblyLoadContexts.
// Give those games a real binary directory. Do not change the CLI's process-wide base path.
internal static class ModuleLaunch
{
    // A normal export preserves the game's runtimeconfig. ILVerify alone cannot establish
    // that an older CLR can load a mod compiled for the current contract.
    public static void ShowRuntimeHint(string directory, string host)
    {
        string path = Path.Combine(directory, host + ".runtimeconfig.json");
        if (!File.Exists(path)) return;
        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            static JsonElement Get(JsonElement item, string name) =>
                item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;
            var framework = Get(Get(document.RootElement, "runtimeOptions"), "framework");
            if (Get(framework, "name").ToString() != "Microsoft.NETCore.App" ||
                !Version.TryParse(Get(framework, "version").ToString(), out var version) ||
                version.Major >= Environment.Version.Major) return;
            var entry = host.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ? host + ".dll" : "<game.dll>";
            Console.WriteLine($"The original configuration targets .NET {version.Major}. Astra is running on .NET {Environment.Version.Major}. " +
                $"Test from the export directory with dotnet --fx-version {Environment.Version} {entry}");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // The hint must never invalidate an already completed export.
        }
    }

    public static void Write(string directory, string host, IReadOnlyList<string> modules)
    {
        const string target = ".NETCoreApp,Version=v11.0";
        var dynamicFiles = modules.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var libraries = new Dictionary<string, object>();
        var entries = new Dictionary<string, object>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.dll").Order(StringComparer.Ordinal))
        {
            string leaf = Path.GetFileName(file);
            // Including these in the default context can create two incompatible
            // copies of the same game type when the game's own loader opens the DLL.
            if (dynamicFiles.Contains(leaf)) continue;
            var identity = AssemblyName.GetAssemblyName(file);
            string key = $"{identity.Name}/{identity.Version}";
            entries.Add(key, new { runtime = new Dictionary<string, object> { [leaf] = new { } } });
            libraries.Add(key, new { type = identity.Name == host ? "project" : "reference", serviceable = false, sha512 = "" });
        }
        File.WriteAllText(Path.Combine(directory, host + ".deps.json"), JsonSerializer.Serialize(new
        {
            runtimeTarget = new { name = target, signature = "" },
            targets = new Dictionary<string, object> { [target] = entries },
            libraries
        }));
        // A self-contained game's runtimeconfig can pin its private, older CLR.
        // The staging directory contains only managed inputs for the Astra runtime.
        File.WriteAllText(Path.Combine(directory, host + ".runtimeconfig.json"), JsonSerializer.Serialize(new
        {
            runtimeOptions = new { tfm = "net11.0", framework = new { name = "Microsoft.NETCore.App", version = "11.0.0" } }
        }));
    }

    public static async Task<int> Run(string directory, string host, string[] args)
    {
        var dotnet = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(),
            "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        var start = new ProcessStartInfo(dotnet)
        {
            UseShellExecute = false,
            ArgumentList = { Path.Combine(directory, host + ".dll") }
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Could not start the staged game.");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }
}
