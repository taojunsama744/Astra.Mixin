using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Astra.Build;

// Command arguments and JSON fixtures share a small value model. Objects and arrays
// retain references so a mutation through a nested selection edits the same document.
internal readonly partial struct Value(object? data) : IEnumerable<Value>, IEquatable<Value>, IComparable<Value>, IFormattable
{
    internal object? Data { get; } = data;
    public static implicit operator Value(string? value) => new(value);
    public static implicit operator Value(bool value) => new(value);
    public static implicit operator Value(long value) => new(value);
    public static implicit operator Value(double value) => new(value);
    public static implicit operator Value(byte[] value) => new(value);
    public bool IsNull => Data is null;
    public bool IsInteger => Data is long;
    public bool IsMap => Data is Dictionary<Value, Value>;
    public bool IsText => Data is string;
    public bool IsList => Data is List<Value>;
    public bool IsSet => Data is HashSet<Value>;
    public long Integer => Convert.ToInt64(Data, CultureInfo.InvariantCulture);
    public double Double => Convert.ToDouble(Data, CultureInfo.InvariantCulture);
    public byte[] Bytes => Data as byte[] ?? Encoding.UTF8.GetBytes(ToString());
    internal Dictionary<Value, Value> Fields => (Dictionary<Value, Value>)Data!;
    private List<Value> List => (List<Value>)Data!;
    private HashSet<Value> SetData => (HashSet<Value>)Data!;
    public bool HasValue => Data switch
    {
        null => false,
        bool b => b,
        long n => n != 0,
        double d => d != 0,
        string s => s.Length > 0,
        ICollection c => c.Count > 0,
        HashSet<Value> h => h.Count > 0,
        _ => true
    };

    public override string ToString() => Data switch
    {
        null => "",
        string s => s,
        byte[] b => Encoding.UTF8.GetString(b),
        List<Value> or HashSet<Value> => "[" + string.Join(", ", this) + "]",
        Dictionary<Value, Value> => "{" + string.Join(", ", Fields.Select(p => $"{p.Key}: {p.Value}")) + "}",
        _ => Data.ToString()!
    };
    public string ToString(string? format, IFormatProvider? provider) =>
        Data is IFormattable scalar ? scalar.ToString(format, provider) : ToString();

    public bool Equals(Value other)
    {
        if (ReferenceEquals(Data, other.Data)) return true;
        if (Data is long a && other.Data is double b) return double.IsInteger(b) && b >= long.MinValue && b < 9223372036854775808d && (long)b == a;
        if (Data is double && other.IsInteger) return other.Equals(this);
        if (IsMap && other.IsMap)
        {
            var rhs = other.Fields;
            return Fields.Count == rhs.Count && Fields.All(pair => rhs.TryGetValue(pair.Key, out var item) && pair.Value == item);
        }
        if (IsList && other.IsList) return List.SequenceEqual(other.List);
        if (IsSet && other.IsSet) return SetData.SetEquals(other.SetData);
        if (Data is byte[] bytes && other.Data is byte[] right) return bytes.AsSpan().SequenceEqual(right);
        return Equals(Data, other.Data);
    }
    public override bool Equals(object? obj) => obj is Value v && Equals(v);
    public override int GetHashCode() => Data switch
    {
        List<Value> a => a.Aggregate(17, HashCode.Combine),
        Dictionary<Value, Value> or HashSet<Value> => Length,
        byte[] b => b.Length,
        long n => ((double)n).GetHashCode(),
        _ => Data?.GetHashCode() ?? 0
    };
    public int CompareTo(Value other)
    {
        if (IsList && other.IsList)
        {
            foreach (var (a, b) in List.Zip(other.List))
                if (a.CompareTo(b) is int c && c != 0) return c;
            return Length.CompareTo(other.Length);
        }
        if (Data is long or double && other.Data is long or double) return Double.CompareTo(other.Double);
        return string.CompareOrdinal(ToString(), other.ToString());
    }
    public static bool operator ==(Value a, Value b) => a.Equals(b);
    public static bool operator !=(Value a, Value b) => !a.Equals(b);
    public static bool operator <(Value a, Value b) => a.IsSet ? a.SetData.IsProperSubsetOf(b) : a.CompareTo(b) < 0;
    public static bool operator >(Value a, Value b) => b < a;
    public static bool operator <=(Value a, Value b) => a.IsSet ? a.SetData.IsSubsetOf(b) : a.CompareTo(b) <= 0;
    public static bool operator >=(Value a, Value b) => b <= a;
    public static Value operator +(Value a, Value b)
    {
        if (a.IsList) return Collect(a.Concat(b));
        if (a.Data is byte[] bytes) return bytes.Concat(b.Bytes).ToArray();
        if (a.IsText || b.IsText) return a.ToString() + b.ToString();
        if (a.Data is double || b.Data is double) return a.Double + b.Double;
        return a.Integer + b.Integer;
    }
    public static Value operator +(string a, Value b) => Val(a) + b;
    public static Value operator +(Value a, string b) => a + Val(b);
    public static Value operator -(Value a, Value b) => a.IsSet ? Distinct(a.Except(b)) : a.IsMap ? Delta(a, b, false) : a.Integer - b.Integer;
    public static Value operator *(Value a, Value b) => a.Integer * b.Integer;
    public static Value operator /(Value a, Value b)
    {
        if (a.IsText) return FilePath(Path.Combine(a.ToString(), b.ToString()));
        if (b.Data is double) return a.Double / b.Double;
        return a.Integer / b.Integer;
    }
    public static Value operator %(Value a, Value b) => a.Integer % b.Integer;
    public static Value operator ^(Value a, Value b) => Distinct(a.Except(b).Concat(b.Except(a)));
    public static Value operator |(Value a, Value b) => a.IsMap ? Merge(a, b) : Distinct(a.Concat(b));
    public static Value operator &(Value a, Value b) => a.IsMap ? Delta(a, b, true) : a.Intersection(b);
    public Value Intersection(Value b) => Distinct(this.Intersect(b));
    public int Length => Data switch
    {
        string s => s.Length,
        ICollection c => c.Count,
        HashSet<Value> h => h.Count,
        _ => throw Failure("No length for " + ToString())
    };
    public IEnumerator<Value> GetEnumerator() => Data switch
    {
        List<Value> a => a.GetEnumerator(),
        HashSet<Value> a => a.GetEnumerator(),
        Dictionary<Value, Value> m => m.Keys.GetEnumerator(),
        XElement x => x.Elements().Select(e => new Value(e)).GetEnumerator(),
        string s => s.Select(c => Val(c.ToString())).GetEnumerator(),
        byte[] b => b.Select(n => Val(n)).GetEnumerator(),
        _ => throw Failure($"Expected a sequence, got {Data?.GetType().Name ?? "null"}")
    };
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    private int Offset(Value index) => checked((int)index.Integer) + (index.Integer < 0 ? Length : 0);
    public Value this[Value key] => Data switch
    {
        Dictionary<Value, Value> m => m.TryGetValue(key, out var item) ? item : throw Failure($"Missing key '{key}'"),
        List<Value> l => l[Offset(key)],
        string s => s[Offset(key)].ToString(),
        byte[] b => b[Offset(key)],
        _ => throw Failure($"Cannot read '{key}' from {Data}")
    };
    public void Set(Value key, Value value)
    {
        if (IsMap) Fields[key] = value;
        else List[Offset(key)] = value;
    }
    public Value Get(Value key, Value fallback = default)
    {
        if (Data is XElement x) return x.Attribute(key.ToString())?.Value is string s ? s : fallback;
        return Fields.GetValueOrDefault(key, fallback);
    }
    public Value GetOrAdd(Value key, Value initial)
    {
        Fields.TryAdd(key, initial);
        return this[key];
    }
    public Value Keys() => Distinct(Fields.Keys);
    public Value Values() => Collect(Fields.Values);
    public Value Items() => Collect(Fields.Select(p => Seq(p.Key, p.Value)));
    public void Add(Value item)
    {
        if (IsSet) SetData.Add(item);
        else List.Add(item);
    }
    public void Extend(Value items) => List.AddRange(items);
    public void Update(Value items)
    {
        if (IsSet) SetData.UnionWith(items);
        else foreach (var (key, v) in items.Fields) Fields[key] = v;
    }
    public void Remove(Value item) => Require(List.Remove(item), $"Missing {item}");
    public void RemoveLast(int n) => List.RemoveRange(List.Count - n, n);
    public Value Pop(Value key = default)
    {
        if (IsSet) { var selected = SetData.First(); SetData.Remove(selected); return selected; }
        if (IsMap) { var v = this[key]; Fields.Remove(key); return v; }
        var i = key.IsNull ? List.Count - 1 : Offset(key);
        var item = List[i]; List.RemoveAt(i); return item;
    }
    public void ReverseItems() => List.Reverse();
    public bool Has(Value item) => Data switch
    {
        string s => s.Contains(item.ToString(), StringComparison.Ordinal),
        byte[] b => b.AsSpan().IndexOf(item.Bytes) >= 0,
        Dictionary<Value, Value> m => m.ContainsKey(item),
        HashSet<Value> set => set.Contains(item),
        _ => List.Contains(item)
    };
    public Value Slice(Value start, Value stop, Value step = default)
    {
        if (step == -1) return Reversed(this);
        int a = start.IsNull ? 0 : Math.Clamp(Offset(start), 0, Length);
        int b = stop.IsNull ? Length : Math.Clamp(Offset(stop), a, Length);
        return Data switch { string s => s[a..b], byte[] raw => raw[a..b], _ => Collect(List.GetRange(a, b - a)) };
    }
    public Value IndexOf(Value item, Value start = default)
    {
        int i = IsList ? List.IndexOf(item) : ToString().IndexOf(item.ToString(), (int)start.Integer, StringComparison.Ordinal);
        return i >= 0 ? i : throw Failure($"Cannot find {item}");
    }
    public Value Occurrences(Value item) => IsList ? List.Count(x => x == item) : ToString().Split(item.ToString()).Length - 1;
    public Value Trim(string chars) => ToString().Trim(chars.ToCharArray());
    public Value Trim() => ToString().Trim();
    public Value TrimEnd() => ToString().TrimEnd();
    public Value Upper() => ToString().ToUpperInvariant();
    public Value Lower() => ToString().ToLowerInvariant();
    public Value Lines()
    {
        var lines = new List<Value>();
        using var reader = new StringReader(ToString());
        while (reader.ReadLine() is string line) lines.Add(line);
        return new(lines);
    }
    public Value Split(Value separator = default, int limit = int.MaxValue) => Strings(separator.IsNull
        ? ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        : ToString().Split(separator.ToString(), limit == int.MaxValue ? limit : limit + 1, StringSplitOptions.None));
    public Value Partition(Value separator) => Split(separator, 1);
    public Value Join(Value values) => string.Join(ToString(), values.Select(v => v.ToString()));
    public bool StartsWith(Value item)
    {
        if (item.IsList) return item.Any(StartsWith);
        return Data is byte[] b ? b.AsSpan().StartsWith(item.Bytes) : ToString().StartsWith(item.ToString(), StringComparison.Ordinal);
    }
    public bool EndsWith(Value item) => ToString().EndsWith(item.ToString(), StringComparison.Ordinal);
    public Value RemovePrefix(Value item) => StartsWith(item) ? ToString()[item.Length..] : this;
    public Value RemoveSuffix(Value item) => EndsWith(item) ? ToString()[..^item.Length] : this;
    public Value Replace(Value old, Value replacement, int count = -1)
    {
        if (Data is byte[] bytes) return Binary(Val(Encoding.Latin1.GetString(bytes)).Replace(
            Encoding.Latin1.GetString(old.Bytes), Encoding.Latin1.GetString(replacement.Bytes), count).ToString());
        if (count < 0) return ToString().Replace(old.ToString(), replacement.ToString(), StringComparison.Ordinal);
        int i = ToString().IndexOf(old.ToString(), StringComparison.Ordinal);
        return i < 0 ? this : ToString()[..i] + replacement.ToString() + ToString()[(i + old.Length)..];
    }

    private void CheckSize(int count)
    {
        if (Length != count) throw Failure($"Expected {count} fields, got {Length}: {this}");
    }
    public void Deconstruct(out Value a, out Value b)
    {
        CheckSize(2);
        a = this[0]; b = this[1];
    }
    public void Deconstruct(out Value a, out Value b, out Value c)
    {
        CheckSize(3);
        a = this[0]; b = this[1]; c = this[2];
    }
    public void Deconstruct(out Value a, out Value b, out Value c, out Value d)
    {
        CheckSize(4);
        a = this[0]; b = this[1]; c = this[2]; d = this[3];
    }
    public void Deconstruct(out Value a, out Value b, out Value c, out Value d, out Value e)
    {
        CheckSize(5);
        a = this[0]; b = this[1]; c = this[2]; d = this[3]; e = this[4];
    }
    public void Deconstruct(out Value a, out Value b, out Value c, out Value d, out Value e, out Value f)
    {
        CheckSize(6);
        a = this[0]; b = this[1]; c = this[2]; d = this[3]; e = this[4]; f = this[5];
    }
}
