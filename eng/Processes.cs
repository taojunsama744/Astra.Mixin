using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Astra.Build;

internal static partial class Tools
{
    public static Value OsName => OperatingSystem.IsWindows() ? "nt" : "posix";
    public static Value SystemName => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "Darwin" : "Linux";
    public static Value Architecture => RuntimeInformation.ProcessArchitecture switch
    {
        System.Runtime.InteropServices.Architecture.X64 => "amd64",
        System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
        _ => RuntimeInformation.ProcessArchitecture.ToString()
    };
    public static Value Variables()
    {
        var result = Map();
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            result.Set((string)entry.Key, (string?)entry.Value);
        if (OperatingSystem.IsWindows()) result.Set("COMSPEC", Environment.GetEnvironmentVariable("COMSPEC"));
        return result;
    }
    public static Value SplitCommand(Value line) => Strings(Regex.Matches(line.ToString(), @"""[^""]*""|'[^']*'|[^\s]+")
        .Select(m => m.Value.Trim('"', '\'')));
    public static Value Execute(Value args, Value cwd = default, Value env = default, Value timeout = default,
        bool check = false, Value input = default, bool merge = false) =>
        RunAsync(args, cwd, env, timeout, check, input, merge).GetAwaiter().GetResult();

    public static async Task<Value> RunAsync(Value args, Value cwd, Value env, Value timeout, bool check = false, Value input = default, bool merge = false)
    {
        var start = new ProcessStartInfo(args[0].ToString())
        {
            WorkingDirectory = cwd.IsNull ? Directory.GetCurrentDirectory() : cwd.ToString(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
            UseShellExecute = false
        };
        foreach (var arg in args.Skip(1)) start.ArgumentList.Add(arg.ToString());
        if (!env.IsNull)
        {
            start.Environment.Clear();
            foreach (var (key, v) in env.Fields) start.Environment[key.ToString()] = v.ToString();
        }
        // Fresh SDK homes must not change PATH or print first-run tool notices to stdout.
        start.Environment["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "0";
        using var proc = Process.Start(start) ?? throw Failure($"Unable to start {args}");
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeout.IsNull ? 300 : timeout.Double));
        try
        {
            if (input.HasValue) await proc.StandardInput.WriteAsync(input.ToString().AsMemory(), cts.Token);
            proc.StandardInput.Close();
            await proc.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            if (!proc.HasExited) proc.Kill(entireProcessTree: true);
            throw new TimeoutException($"Timeout running {args}");
        }
        var output = (await stdout).ReplaceLineEndings("\n");
        var error = (await stderr).ReplaceLineEndings("\n");
        if (check && proc.ExitCode != 0) throw Failure($"{args} returned {proc.ExitCode}\n{output}\n{error}");
        return Map(("returncode", proc.ExitCode), ("stdout", merge ? output + error : output), ("stderr", error));
    }
}

internal static class BuildInfo
{
    public static readonly Value Properties = ReadXml(Root / "Directory.Build.props");
    public static readonly Value Version = Properties.FindText("PropertyGroup/Version");
    public static readonly Value Release = FilePath("bin/Release/net11.0");
}

internal static partial class Tools
{
    public static Value JoinText(Value items) => string.Concat(items.Select(v => v.ToString()));
    public static Value RunDotnet(Value directory, Value arguments, Value code, int seconds)
    {
        if (code.IsNull) code = 0;
        Value result = Execute(Seq(["dotnet", .. arguments]), cwd: directory, timeout: seconds);
        Require(result["returncode"] == code,
            $"Expected {code} for {arguments}, got {result["returncode"]}\n{result["stdout"]}\n{result["stderr"]}");
        return result;
    }

    public static void Assert(bool condition,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (!condition) throw Failure($"Check failed: {expression}");
    }
}
