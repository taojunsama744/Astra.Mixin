namespace Astra.Build;

internal static class CheckCallbacks
{
    internal const string Description = "Compare the same 0/1/10/50/100 plugin workload with both callback contracts.";

    internal static readonly Value TESTS = Root / "tests/Astra.Mixin.Tests/bin/Release/net11.0/Astra.Mixin.Tests.dll";

    internal static void Check(Value options)
    {
        Value outputs = Map();
        foreach (var kind in Seq("CallbackInfo", "CallbackRef"))
        {
            Value cmd = Seq("dotnet", TESTS, "--stress-bench");
            if (options["wrap"].HasValue)
            {
                cmd.Add("--wrap");
            }
            if (kind == "CallbackRef")
            {
                cmd.Add("--ref");
            }
            Value data = Execute(cmd, cwd: Root, timeout: 240, check: true)["stdout"];
            Value report = ParseJson(data);
            if ((report["callback"] != kind || report["wrap"] != options["wrap"] ||
                report["version"].Partition("+")[0] != BuildInfo.Version))
            {
                throw Failure("Rebuild Release before measuring");
            }
            outputs.Set(kind, report);
        }
        var (left, right) = outputs.Values();
        if (Seq("runtime", "rid", "processors", "samples", "calls").Any(k => left[k] != right[k]))
        {
            throw Failure("Mismatched measurement environment");
        }
        Log("mods | CallbackInfo ns / B | CallbackRef ns / B");
        if (outputs.Values().Any(report => Collect(report["scenarios"].Select(s => s["mods"])) != Seq(0, 1, 10, 50, 100)))
        {
            throw Failure("Incomplete load matrix");
        }
        foreach (var (a, b) in Pairs(left["scenarios"], right["scenarios"]))
        {
            var (count, info, @ref) = Seq(a["mods"], a["mixed"], b["mixed"]);
            Log($"{count,4} | {info["ns"],9:F2} / {info["bytes"],4} | {@ref["ns"],9:F2} / {@ref["bytes"],4}");
            if (@ref["bytes"] != 0)
            {
                throw Failure($"Unexpected warmed CallbackRef allocation at {count} mods");
            }
        }
        if (options["reports"].HasValue)
        {
            options["reports"].MakeDirectory(parents: true, existOk: true);
            foreach (var (kind, report) in outputs.Items())
            {
                Value suffix = (options["wrap"].HasValue ? "-Wrap" : "");
                Value path = options["reports"] / $"Stress-v{BuildInfo.Version}-{kind}{suffix}.json";
                using (var stream = new NewFile(path))
                {
                    stream.Write((Json(report, pretty: true) + "\n"));
                }
            }
        }
        Log("PASS both callback modes, ordered execution, checksums, deterministic plans and warm allocations");
    }

    internal static int Start(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("--reports");
        parser.Add("--wrap", help: "also wrap each operation", flag: true);
        Check(parser.Parse(argv));
        return 0;
    }
}
