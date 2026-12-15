using System.Text.Json;
using System.Text.Json.Serialization;

namespace Astra.Mixin.Mapping;

// Linked into the generator and the weaver. The two components never load each other.
internal sealed record MapField(string Source, string Target, string Type, bool Static);
internal sealed record MapMethod(string Source, string Target, string[] Parameters, string Returns, bool Static);
internal sealed record MapType(string Assembly, string Source, string Target, MapField[] Fields, MapMethod[] Methods);
internal sealed record MapDocument(int Format, string Mod, string Environment, MapType[] Types)
{
    public const string MetadataKey = "Astra.Mixin.Refmap.";
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public static bool ValidEnvironment(string value) => !string.IsNullOrEmpty(value) && value.Length <= 80 &&
        char.IsAsciiLetterOrDigit(value[0]) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    public static string Key(string method, IEnumerable<string> parameters) => $"{method}({string.Join(",", parameters)})";

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static MapDocument Parse(string text) =>
        (JsonSerializer.Deserialize<MapDocument>(text, Options) ?? throw new JsonException("Expected a refmap object.")).Checked();

    // Validate both directions. Two different source declarations must not accidentally share a target.
    public MapDocument Checked()
    {
        static void Check(bool valid, string message)
        {
            if (!valid) throw new JsonException(message);
        }
        static bool Token(string? name) => !string.IsNullOrWhiteSpace(name) &&
            !name.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || "[]()/:,<>+&*`".Contains(c));
        static bool Member(string name) => Token(name) && !name.Contains('.');
        static bool TypeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            var parts = name.Split('+');
            return parts[0].Split('.').All(Member) && parts.Skip(1).All(Member);
        }
        static bool Value(string? name, bool result = false)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (name == "System.Void") return result;
            while (name.EndsWith("[]", StringComparison.Ordinal)) name = name[..^2];
            if (name == "System.Void") return false;
            if (name.StartsWith('['))
            {
                int stop = name.IndexOf(']');
                return stop > 1 && Token(name[1..stop]) && TypeName(name[(stop + 1)..]);
            }
            return name.StartsWith("System.", StringComparison.Ordinal) && TypeName(name);
        }

        Check(Format == 1 && Token(Mod) && ValidEnvironment(Environment) && Types.Length > 0,
            "Expected format 1, a plugin assembly, an environment and at least one type.");
        var types = new HashSet<(string, string)>();
        var targets = new HashSet<(string, string)>();
        var normalized = new List<MapType>();
        foreach (var t in Types)
        {
            if (t == null) throw new JsonException("Null type.");
            Check(Token(t.Assembly) && TypeName(t.Source) && TypeName(t.Target) &&
                types.Add((t.Assembly, t.Source)) && targets.Add((t.Assembly, t.Target)),
                $"Invalid or duplicate type mapping [{t.Assembly}]{t.Source} -> {t.Target}.");
            var sources = new HashSet<string>(StringComparer.Ordinal);
            var mapped = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in t.Fields)
                Check(f != null && Member(f.Source) && Member(f.Target) && Value(f.Type) &&
                    sources.Add(f.Source) && mapped.Add(f.Target), $"Invalid or duplicate field in {t.Source}.");
            foreach (var m in t.Methods)
                Check(m != null && Member(m.Source) && Member(m.Target) && Value(m.Returns, true) &&
                    m.Parameters.All(p => Value(p)) && sources.Add(Key(m.Source, m.Parameters)) &&
                    mapped.Add(Key(m.Target, m.Parameters)), $"Invalid or duplicate method signature in {t.Source}.");
            normalized.Add(t with
            {
                Fields = t.Fields.OrderBy(f => f.Source, StringComparer.Ordinal).ToArray(),
                Methods = t.Methods.OrderBy(m => Key(m.Source, m.Parameters), StringComparer.Ordinal).ToArray()
            });
        }
        // A nested TypeRef uses its enclosing TypeRef as its resolution scope.
        var names = normalized.ToDictionary(t => (t.Assembly, t.Source), t => t.Target);
        foreach (var t in normalized)
        {
            int source = t.Source.LastIndexOf('+'), target = t.Target.LastIndexOf('+');
            Check(source < 0 && target < 0 || source > 0 && target > 0 &&
                names.GetValueOrDefault((t.Assembly, t.Source[..source])) == t.Target[..target],
                $"Map the enclosing class of {t.Source} -> {t.Target} explicitly, preserving nesting.");
        }
        return this with
        {
            Types = normalized.OrderBy(t => t.Assembly, StringComparer.Ordinal)
            .ThenBy(t => t.Source, StringComparer.Ordinal).ToArray()
        };
    }
}
