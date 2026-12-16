namespace Astra.Build;

internal static partial class CompareIl
{
    internal const string Description = "Compare two ILVerify 11 text logs without running or approving any assemblies.";

    internal static readonly Value STAT_ORDER = Seq("Types found", "Types verified", "Methods found", "Methods verified");

    internal static Value ReadLog(Value path)
    {
        Value raw = path.ReadBytes();
        return raw.Decode((Truthy(raw.StartsWith(Seq(Binary("ÿþ"), Binary("þÿ")))) ? "utf-16" : "utf-8-sig"));
    }

    internal static Value Compare(Value original, Value staged)
    {
        var (before, left) = Parse(original);
        var (after, right) = Parse(staged);
        if (before.Keys() != after.Keys())
        {
            Value different = Val(", ").Join(Ordered((before.Keys() ^ after.Keys())));
            throw Failure($"Different assembly sets: {different}");
        }

        Value Rows(Value counts)
        {
            return Collect(Ordered(counts.Items()).Select(pair0 => Map(
                        ("assembly", pair0[0][0]), ("source", pair0[0][1]), ("rule", pair0[0][2]),
                        ("detail", pair0[0][3]), ("count", pair0[1]))));
        }

        var (common, added, removed) = Seq((left & right), (right - left), (left - right));
        return Map(
            ("counts", Map(
                ("original", Total(left.Values())), ("staged", Total(right.Values())),
                ("matched", Total(common.Values())), ("added", Total(added.Values())),
                ("removed", Total(removed.Values())))),
            ("assemblies", Collect(Ordered(before).Select(name => Map(("name", name), ("original", before[name]), ("staged", after[name]))))),
            ("added", Rows(added)), ("removed", Rows(removed)), ("matched", Rows(common)));
    }

    internal static Value CompareLogs(string[] argv)
    {
        var parser = new Arguments(Description);
        parser.Add("original", help: "ILVerify -c --statistics on all original assemblies");
        parser.Add("staged", help: "same set, output from weave --verify-il or ILVerify");
        parser.Add("--json", flag: true);
        Value args = parser.Parse(argv);
        Value result = default;
        try
        {
            result = Compare(ReadLog(args["original"]), ReadLog(args["staged"]));
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Cannot compare: {error}");
            return 1;
        }
        Value counts = result["counts"];
        if (args["json"].HasValue)
        {
            Log(Json(result, pretty: true));
        }
        else
        {
            Log(Interpolate("original={original} staged={staged} matched={matched} added={added} removed={removed}", counts));
            foreach (var row in result["assemblies"])
            {
                Log(Interpolate("{name}: {original} -> {staged}", row));
            }
            foreach (var label in Seq("added", "removed"))
            {
                foreach (var row in result[label])
                {
                    Log($"{label} x{row["count"]} {row["assembly"]} {row["rule"]} {row["detail"]}");
                }
            }
            if (counts["staged"].HasValue)
            {
                Log("Staged IL still has errors. This comparison cannot approve an export.");
            }
        }
        return (counts["staged"].HasValue ? 2 : 0);
    }

    internal static int Start(string[] argv)
    {
        return (int)CompareLogs(argv).Integer;
    }
}
