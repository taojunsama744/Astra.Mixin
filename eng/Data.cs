global using static Astra.Build.Tools;
global using System.Text.RegularExpressions;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Xml.Linq;

namespace Astra.Build;

internal delegate Value ExpressionRunner(Value args, Value code = default, Value answers = default);
internal delegate Value ReplayRunner(Value cli, Value args, Value status = default);
internal static partial class Tools
{
    public static Value ToolAssembly => typeof(Tools).Assembly.Location;
    public static bool AllEqual(Value first, params Value[] rest) => rest.All(v => v == first);
    public static Value Nil => default;
    public static Value Val(Value v) => v;
    public static Value AsText(Value v) => v.ToString();
    public static Value Real(Value v) => v.Double;
    public static Value Number(Value v) => v.Integer;
    public static Value Character(Value v) => char.ConvertFromUtf32((int)v.Integer);
    public static Value Min(Value a, Value b) => a < b ? a : b;
    public static bool Truthy(Value v) => v.HasValue;
    public static Value Fallback(Value v, Value fallback) => Truthy(v) ? v : fallback;
    public static Value Repeat(Value v, Value count) => string.Concat(Enumerable.Repeat(v.ToString(), (int)count.Integer));
    public static Value Seq(params Value[] items) => new(items.ToList());
    public static Value Strings(IEnumerable<string> items) => Collect(items.Select(s => Val(s)));
    public static Value Collect(IEnumerable<Value> items) => new(items.ToList());
    public static Value Collect(IEnumerable<string> items) => Strings(items);
    public static Value Collect(IEnumerable<bool> items) => Collect(items.Select(b => Val(b)));
    public static Value Collect(IEnumerable<int> items) => Collect(items.Select(n => Val(n)));
    public static Value Distinct(IEnumerable<Value>? items = null) => new(items?.ToHashSet() ?? new HashSet<Value>());
    public static Value Distinct(IEnumerable<string> items) => Distinct(Strings(items));
    public static Value Ordered(IEnumerable<Value> items) => Collect(items.Order());
    public static Value Reversed(Value items) => Collect(items.Reverse());
    public static Value Map(params (Value key, Value value)[] pairs) => new(pairs.ToDictionary(p => p.key, p => p.value));
    public static Value FromPairs(IEnumerable<Value> items)
    {
        var result = Map();
        foreach (var pair in items) result.Set(pair[0], pair[1]);
        return result;
    }
    public static Value Merge(params Value[] sources)
    {
        var result = Map();
        foreach (var v in sources) result.Update(v.IsMap ? v : FromPairs(v));
        return result;
    }
    public static Value Delta(Value a, Value b, bool common)
    {
        var result = Map();
        foreach (var (key, n) in a.Fields)
        {
            var count = common ? Min(n, b.Get(key, 0)) : n - b.Get(key, 0);
            if (count > 0) result.Set(key, count);
        }
        return result;
    }
    public static Value Range(Value from, Value to = default)
    {
        if (to.IsNull) { to = from; from = 0; }
        return Collect(Enumerable.Range((int)from.Integer, Math.Max(0, (int)(to - from).Integer)));
    }
    public static Value Enumerate(Value items, int start = 0) => Collect(items.Select((v, i) => Seq(i + start, v)));
    public static Value Pairs(Value a, Value b) => Collect(a.Zip(b, (x, y) => Seq(x, y)));
    public static Value Combinations(Value values, Value count)
    {
        values = Collect(values);
        var found = Seq();
        void Choose(int start, Value selected)
        {
            if (selected.Length == count) { found.Add(selected); return; }
            for (int i = start; i < values.Length; i++) Choose(i + 1, selected + Seq(values[i]));
        }
        Choose(0, Seq());
        return found;
    }
    public static Value Total(Value items) => items.Aggregate(Val(0), (a, b) => a + b);
    public static Value Median(Value items)
    {
        var sorted = Ordered(items);
        int n = sorted.Length;
        return n % 2 != 0 ? sorted[n / 2] : (sorted[n / 2 - 1].Double + sorted[n / 2].Double) / 2;
    }
    public static Value Binary(string text) => Encoding.Latin1.GetBytes(text);
    public static Value Hash(Value data) => Convert.ToHexStringLower(SHA256.HashData(data.Bytes));
    public static Value XmlEscape(Value item) => item.ToString().Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    public static Value Html(Value item) => XmlEscape(item).Replace("\"", "&quot;").Replace("'", "&#x27;");
    public static Value QuoteXml(Value item) => "\"" + XmlEscape(item).Replace("\"", "&quot;") + "\"";
    public static Value ReadXml(Value path) => new(XElement.Load(path.ToString()));
    public static Value ParseXml(Value content) => new(XElement.Load(new MemoryStream(content.Bytes)));
    public static Value Matches(Value pattern, Value text, RegexOptions flags = RegexOptions.None) =>
        Collect(Regex.Matches(text.ToString(), pattern.ToString(), flags).Select(m => m.Groups.Count switch
        {
            1 => Val(m.Value),
            2 => Val(m.Groups[1].Value),
            _ => Strings(m.Groups.Cast<Group>().Skip(1).Select(g => g.Value))
        }));
    public static Value FullMatch(Value pattern, Value text, RegexOptions flags = RegexOptions.None) =>
        Search("\\A(?:" + pattern + ")\\z", text, flags);
    public static Value Search(Value pattern, Value text, RegexOptions flags = RegexOptions.None)
    {
        var match = Regex.Match(text.ToString(), pattern.ToString(), flags);
        return match.Success ? Strings(match.Groups.Cast<Group>().Select(g => g.Value)) : Nil;
    }
    public static Value Substitute(Value pattern, Value replacement, Value text) =>
        Regex.Replace(text.ToString(), pattern.ToString(), replacement.ToString().Replace("\\1", "$1"));
    public static Value Interpolate(Value template, Value fields) =>
        Regex.Replace(template.ToString(), @"\{(\w+)\}", m => fields[m.Groups[1].Value].ToString());
    public static Value Clone(Value data) => ParseJson(Json(data));
    public static Value ReadUniqueJson(Value text) => ParseJson(text, true);
    public static Value ParseJson(Value text, bool unique = false)
    {
        using var doc = JsonDocument.Parse(text.ToString());
        Value ConvertItem(JsonElement item)
        {
            switch (item.ValueKind)
            {
                case JsonValueKind.Array: return Collect(item.EnumerateArray().Select(ConvertItem));
                case JsonValueKind.Object:
                    var result = Map();
                    foreach (var p in item.EnumerateObject())
                    {
                        if (unique && result.Has(p.Name)) throw Failure($"Repeated JSON property {p.Name}");
                        result.Set(p.Name, ConvertItem(p.Value));
                    }
                    return result;
                case JsonValueKind.String: return item.GetString();
                case JsonValueKind.Number:
                    if (item.TryGetInt64(out long n)) return n;
                    return item.GetDouble();
                case JsonValueKind.Null: return Nil;
                default: return item.GetBoolean();
            }
        }
        return ConvertItem(doc.RootElement);
    }

    // Keep the byte representation used by the published RC3 fingerprints.
    public static Value Json(Value data, bool sorted = false, bool pretty = false, bool compact = false, bool unicode = false)
    {
        var buffer = new StringBuilder();
        void Indent(int level)
        {
            if (pretty) buffer.Append('\n').Append(' ', level * 2);
        }
        void Quote(string text)
        {
            buffer.Append('"');
            foreach (char c in text)
                buffer.Append(c switch
                {
                    '"' => "\\\"",
                    '\\' => "\\\\",
                    '\b' => "\\b",
                    '\n' => "\\n",
                    '\r' => "\\r",
                    '\t' => "\\t",
                    '\f' => "\\f",
                    _ when c < 32 || (!unicode && c > 126) => $"\\u{(int)c:x4}",
                    _ => c.ToString()
                });
            buffer.Append('"');
        }
        void Emit(Value v, int level)
        {
            if (v.IsMap || v.IsList)
            {
                buffer.Append(v.IsMap ? '{' : '[');
                bool first = true;
                IEnumerable<Value> elements = sorted && v.IsMap ? v.Order() : v;
                foreach (var item in elements)
                {
                    if (!first) buffer.Append(compact || pretty ? "," : ", ");
                    first = false;
                    Indent(level + 1);
                    if (v.IsMap) { Quote(item.ToString()); buffer.Append(compact ? ":" : ": "); }
                    Emit(v.IsMap ? v[item] : item, level + 1);
                }
                if (!first) Indent(level);
                buffer.Append(v.IsMap ? '}' : ']');
            }
            else if (v.IsText) Quote(v.ToString());
            else buffer.Append(JsonSerializer.Serialize(v.Data));
        }
        Emit(data, 0);
        return buffer.ToString();
    }
}

internal readonly partial struct Value
{
    public Value Text => ((XElement)Data!).Value;
    private IEnumerable<XElement> Elements(string path)
    {
        var node = (XElement)Data!;
        IEnumerable<XElement> set = [node];
        bool descendants = path.StartsWith(".//", StringComparison.Ordinal);
        foreach (var part in path.TrimStart('.', '/').Split('/'))
        {
            var name = part.Replace("{*}", "");
            set = (descendants ? set.Descendants() : set.Elements()).Where(e => e.Name.LocalName == name);
            descendants = false;
        }
        return set;
    }
    public Value Find(string path) => new(Elements(path).FirstOrDefault());
    public Value FindText(string path) => Elements(path).FirstOrDefault()?.Value;
    public Value FindAll(string path) => Collect(Elements(path).Select(e => new Value(e)));
    public Value Encode(Value codecName = default)
    {
        string encoding = codecName.ToString();
        var codec = encoding == "utf-16" ? Encoding.Unicode : encoding == "utf-8-sig" ? Encoding.UTF8 : new UTF8Encoding(false);
        return codec.GetPreamble().Concat(codec.GetBytes(ToString())).ToArray();
    }
    public Value Decode(string encoding)
    {
        using var reader = new StreamReader(new MemoryStream(Bytes), new UTF8Encoding(false, true), true);
        return reader.ReadToEnd();
    }
}
