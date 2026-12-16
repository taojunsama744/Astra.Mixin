using System.Buffers.Binary;
using System.IO.Compression;

namespace Astra.Build;

internal static partial class CheckPlatforms
{
    internal static void CheckHeader(Value rid, Value path)
    {
        var data = path.ReadBytes().Bytes.AsSpan();
        bool valid = rid.ToString() switch
        {
            "linux-x64" => data.StartsWith([(byte)127, (byte)'E', (byte)'L', (byte)'F', (byte)2, (byte)1])
                && BinaryPrimitives.ReadInt16LittleEndian(data[18..]) == 62,
            "win-x64" => data.StartsWith("MZ"u8) && data[BinaryPrimitives.ReadInt32LittleEndian(data[60..])..]
                .StartsWith(new byte[] { 80, 69, 0, 0, 100, 134 }),
            "osx-arm64" => BinaryPrimitives.ReadUInt32LittleEndian(data) == 0xfeedfacf &&
                BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) == 0x0100000c,
            _ => false
        };
        Require(valid && data.IndexOf("Astra.Mixin.Cli.dll"u8) >= 0, $"Unexpected apphost for {rid}");
    }
}

internal static partial class CheckOpenraClient
{
    private static Value Dimensions(Value data) => Seq(BinaryPrimitives.ReadInt32BigEndian(data.Bytes.AsSpan(16)),
        BinaryPrimitives.ReadInt32BigEndian(data.Bytes.AsSpan(20)));

    // The pinned client emits unfiltered RGBA8 rows. Ignore the bright sidebar.
    private static int MapPixels(Value png)
    {
        ReadOnlySpan<byte> data = png.Bytes;
        Require(data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
            data.EndsWith(new byte[] { 73, 69, 78, 68, 174, 66, 96, 130 }), "Incomplete screenshot");
        var size = Dimensions(png);
        int w = (int)size[0].Integer, h = (int)size[1].Integer;
        Require(w is >= 640 and <= 8192 && h is >= 360 and <= 8192 &&
            data.Slice(24, 5).SequenceEqual(new byte[] { 8, 6, 0, 0, 0 }), "Unexpected OpenRA screenshot format");
        using var compressed = new MemoryStream();
        for (int offset = 8; offset < data.Length;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(data[offset..]);
            Require(length >= 0 && length <= data.Length - offset - 12, "Truncated PNG chunk");
            if (data.Slice(offset + 4, 4).SequenceEqual("IDAT"u8)) compressed.Write(data.Slice(offset + 8, length));
            offset += length + 12;
        }
        compressed.Position = 0;
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        int lit = 0;
        var row = new byte[w * 4 + 1];
        for (int y = 0; y < h; y++)
        {
            zlib.ReadExactly(row);
            Require(row[0] == 0, "Unexpected scanline format");
            if (y < h / 4 || y >= h * 3 / 4) continue;
            for (int x = w / 4; x < w * 7 / 10; x++)
            {
                int i = 1 + x * 4;
                if (row[i] > 20 || row[i + 1] > 20 || row[i + 2] > 20) lit++;
            }
        }
        Require(zlib.ReadByte() == -1 && lit > w * h / 100, $"Unexpected map view ({lit} lit pixels)");
        return lit;
    }
}

internal static partial class CheckPrevious
{
    // Match the longest contiguous declaration blocks first, preserving the
    // insertion offsets used in the reviewed API fingerprint.
    private static Value InsertionDiff(Value old, Value current)
    {
        var changes = Seq();
        void Visit(int a, int b, int c, int d)
        {
            if (a == b)
            {
                if (c != d) changes.Add(Seq("insert", a, b, c, d));
                return;
            }
            int left = a, right = c, best = 0;
            var sizes = new int[d - c + 1];
            for (int i = a; i < b; i++)
            {
                int prior = 0;
                for (int j = c; j < d; j++)
                {
                    int length = old[i] == current[j] ? prior + 1 : 0;
                    prior = sizes[j - c];
                    sizes[j - c] = length;
                    if (length <= best) continue;
                    best = length; left = i + 1 - length; right = j + 1 - length;
                }
            }
            Require(best > 0, $"Old signature changed at API lines {a + 1}..{b}");
            Visit(a, left, c, right);
            Visit(left + best, b, right + best, d);
        }
        Visit(0, old.Length, 0, current.Length);
        return changes;
    }
}

internal static partial class CompareIl
{
    internal static Value Parse(Value text)
    {
        var paths = Map();
        var declared = Map();
        var issues = Map();
        var statistics = Map();
        var totals = Map();
        bool stopped = false;
        Value current = Nil;
        Value Identify(string path)
        {
            string leaf = path.Split('/', '\\')[^1];
            Require(paths.GetOrAdd(leaf, path) == path, $"Ambiguous assembly name: {leaf}");
            return leaf;
        }
        int number = 0;
        foreach (var raw in text.Lines())
        {
            number++;
            string line = raw.ToString().Trim();
            if (line.Length == 0) continue;
            var stat = Regex.Match(line, @"^((?:Types|Methods) (?:found|verified)): (\d+)$");
            if (stat.Success)
            {
                string key = stat.Groups[1].Value;
                Require(!current.IsNull && !statistics.GetOrAdd(current, Map()).Has(key), $"Unexpected statistics at line {number}");
                statistics[current].Set(key, int.Parse(stat.Groups[2].Value));
                continue;
            }
            current = Nil;
            if (line.StartsWith("AM230:", StringComparison.Ordinal)) { stopped = true; continue; }
            if (line == "Try 'astra-mixin explain AM230 --weaver'." ||
               Regex.IsMatch(line, @"^Wrote \d+ hooks, \d+ interfaces, \d+ overwrites to .+$")) continue;
            var issue = Regex.Match(line, @"^(\[IL\]|\[MD\]): Error \[([^\]]+)\]: \[(.+?\.dll) : (.+)$", RegexOptions.IgnoreCase);
            if (issue.Success)
            {
                var g = issue.Groups;
                Value assembly = Identify(g[3].Value);
                Require(!declared.Has(assembly), $"Diagnostic after summary for {assembly}");
                var key = Seq(assembly, g[1].Value, g[2].Value, g[4].Value);
                issues.Set(key, issues.Get(key, 0) + 1);
                totals.Set(assembly, totals.Get(assembly, 0) + 1);
                continue;
            }
            var clean = Regex.Match(line, @"^All Classes and Methods in (.+\.dll) Verified\.$", RegexOptions.IgnoreCase);
            var errors = Regex.Match(line, @"^([1-9]\d*) Error\(s\) Verifying (.+\.dll)$", RegexOptions.IgnoreCase);
            Require(clean.Success || errors.Success, $"Unrecognized verifier output at line {number}");
            current = Identify(clean.Success ? clean.Groups[1].Value : errors.Groups[2].Value);
            Require(!declared.Has(current), $"Duplicate summary for {current}");
            declared.Set(current, clean.Success ? 0 : int.Parse(errors.Groups[1].Value));
        }
        Require(declared.HasValue && declared.Keys() == paths.Keys(), "Missing assembly summaries");
        foreach (var name in declared)
        {
            Require(declared[name] == totals.Get(name, 0), "Diagnostic count does not match assembly summary");
            if (!statistics.HasValue) continue;
            var row = statistics.Get(name, Map());
            Require(Collect(row) == STAT_ORDER && row["Types found"] == row["Types verified"] &&
                row["Methods found"] == row["Methods verified"], $"Incomplete verifier statistics for {name}");
        }
        Require(!stopped || issues.HasValue, "AM230 without identifiable verification errors");
        return Seq(declared, issues);
    }
}
