using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Astra.Mixin.Weaver;

public enum MixinStatus { Active, Disabled, FeatureOff, PluginAbsent }

public sealed record MixinDecision(string Id, string? Feature, string? WhenPlugin, MixinStatus Status);
public sealed record PluginRequirement(string Id, string? Min, string? MaxExclusive, bool Optional);
public sealed record PluginReport(string Id, string Name, string Version, string Assembly, bool Disabled,
    PluginRequirement[] Dependencies, string[] Before, string[] After, MixinDecision[] Mixins);

/// <summary>Path-independent profile decisions. LoadOrder contains only active plugin IDs.</summary>
public sealed record PluginProfile(string[] Features, PluginReport[] Plugins, string[] LoadOrder)
{
    public string ToJson() => JsonSerializer.Serialize(this, PlanSnapshot.Options);

    public static bool IsValidId(string id) => PluginProfiles.ValidId(id);

    /// <summary>Check manifests and order without opening the host or loading any DLLs.</summary>
    public static PluginProfile Resolve(string profilePath) => PluginProfiles.Read(profilePath).Profile;
}

internal sealed record ResolvedProfile(PluginProfile Profile, Dictionary<string, string> Paths)
{
    private Dictionary<string, PluginReport> ById => field ??= Profile.Plugins.ToDictionary(p => p.Id);
    private Dictionary<string, HashSet<string>> Active => field ??= Profile.Plugins.ToDictionary(
        p => p.Assembly, p => p.Mixins.Where(m => m.Status == MixinStatus.Active).Select(m => m.Id).ToHashSet());
    private Dictionary<string, int> Ranks => field ??= Profile.LoadOrder.Select((id, index) =>
        (ById[id].Assembly, index)).ToDictionary(x => x.Assembly, x => x.index);

    public bool Includes(string assembly, string mixin) => Active[assembly].Contains(mixin);
    public int Rank(string assembly) => Ranks[assembly];

    public AssemblyGraph.Input[] Open(AssemblyGraph graph, string host)
    {
        foreach (var p in Profile.Plugins)
        {
            if (string.Equals(host, p.Assembly, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Assembly, "Astra.Mixin", StringComparison.OrdinalIgnoreCase) || AssemblyGraph.IsFramework(p.Assembly))
                throw new MixinException("AM245", $"Plugin '{p.Id}' uses reserved assembly name '{p.Assembly}'.");
            if (!Ranks.ContainsKey(p.Assembly)) graph.Exclude(p.Assembly);
        }

        return Profile.LoadOrder.Select(id =>
        {
            var p = ById[id];
            if (!File.Exists(Paths[id]))
                throw new MixinException("AM245", $"Plugin '{id}' needs '{p.Assembly}.dll' beside its manifest.");
            var input = graph.Entry(Paths[id]);
            if (input.Name != p.Assembly)
                throw new MixinException("AM245", $"Plugin '{id}' declares '{p.Assembly}.dll', found assembly '{input.Name}'.");
            return input;
        }).ToArray();
    }

    public void CheckDeclarations(AssemblyGraph.Input[] mods)
    {
        foreach (var (mod, id) in mods.Zip(Profile.LoadOrder))
        {
            var expected = ById[id].Mixins.Select(m => m.Id).ToHashSet();
            foreach (var type in mod.Definition.MainModule.GetTypes())
            {
                var markers = type.CustomAttributes.Where(Planner.IsMixin).ToArray();
                if (markers.Length == 0) continue;
                if (markers.Length != 1)
                    throw new MixinException("AM245", $"Plugin '{id}': multiple Mixin attributes on {type.FullName}.");
                string key = Planner.MixinId(type, markers[0]);
                if (!expected.Remove(key))
                    throw new MixinException("AM245", $"Plugin '{id}': undeclared or duplicate Mixin ID '{key}' in {type.FullName}.");
            }
            if (expected.Count > 0)
                throw new MixinException("AM245", $"Plugin '{id}' declares unknown Mixin IDs: {string.Join(", ", expected.Order(StringComparer.Ordinal))}.");
        }
    }
}

internal static partial class PluginProfiles
{
    private sealed record ProfileFile
    {
        public required int Schema { get; init; }
        public required string[] Plugins { get; init; }
        public string[] Features { get; init; } = [];
        public string[] Disabled { get; init; } = [];
    }

    private sealed record Bounds(string? Min = null, string? MaxExclusive = null);
    private sealed record Rule(string Id, string? Feature = null, string? WhenPlugin = null);
    private sealed record Manifest
    {
        public required int Schema { get; init; }
        public required string Id { get; init; }
        public string? Name { get; init; }
        public required string Version { get; init; }
        public required string Assembly { get; init; }
        public required Rule[] Mixins { get; init; }
        public Dictionary<string, Bounds> Requires { get; init; } = [];
        public Dictionary<string, Bounds> Optional { get; init; } = [];
        public string[] Before { get; init; } = [];
        public string[] After { get; init; } = [];
    }

    private static readonly JsonSerializerOptions FileOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private static T ReadFile<T>(string path, string displayPath) where T : class
    {
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<T>(stream, FileOptions) ?? throw new JsonException("Expected an object.");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new MixinException("AM240", $"Cannot read '{displayPath}': {e.Message}", e);
        }
    }

    private static void Check(bool ok, string message, string code = "AM240")
    {
        if (!ok) throw new MixinException(code, message);
    }

    internal static bool ValidId(string id) => !string.IsNullOrEmpty(id) && id.Split('.').All(
        part => part.Length > 0 && char.IsAsciiLetterLower(part[0]) &&
            part.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'));

    private static bool SafeName(string name) => !string.IsNullOrWhiteSpace(name) && name == name.Trim() &&
        name is not ("." or "..") && !name.Any(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c));

    private static Version ParseVersion(string text, string owner)
    {
        if (text.Split('.') is not [var a, var b, var c] ||
            !Part(a, out int major) || !Part(b, out int minor) || !Part(c, out int patch))
            throw new MixinException("AM243", $"'{owner}': expected a stable major.minor.patch version, got '{text}'.");
        return new Version(major, minor, patch);

        static bool Part(string s, out int n) =>
            int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out n) &&
            n.ToString(CultureInfo.InvariantCulture) == s;
    }

    public static ResolvedProfile Read(string profilePath) => Read(profilePath, null)!;

    public static ResolvedProfile? Read(string profilePath, AuditCollector? audit)
    {
        string full = Path.GetFullPath(profilePath);
        var config = ReadFile<ProfileFile>(full, Path.GetFileName(full));
        Check(config.Schema == 1, "Expected profile schema 1.");
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var manifests = new Dictionary<string, string>(StringComparer.Ordinal);
        var disabled = config.Disabled.ToHashSet(StringComparer.Ordinal);
        Check(disabled.Count == config.Disabled.Length && disabled.All(ValidId), "Invalid or duplicate disabled ID.", "AM247");
        var plugins = new List<PluginReport>();
        foreach (var relative in config.Plugins)
        {
            Check(!string.IsNullOrWhiteSpace(relative) && relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                relative.Split('/').All(SafeName), "Manifest paths must be relative JSON paths with '/' separators.");
            var file = Path.GetFullPath(relative, Path.GetDirectoryName(full)!);
            var p = ReadFile<Manifest>(file, relative);
            Check(p.Schema == 1 && ValidId(p.Id), $"Invalid schema or plugin ID in '{relative}'.");
            Check(SafeName(p.Assembly) && p.Assembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                SafeName(Path.GetFileNameWithoutExtension(p.Assembly)), $"'{p.Id}': assembly must be a DLL filename.");
            Check(files.TryAdd(p.Id, Path.Combine(Path.GetDirectoryName(file)!, p.Assembly)),
                $"Duplicate plugin ID '{p.Id}'.", "AM241");
            manifests.Add(p.Id, relative);
            PluginRequirement Convert(KeyValuePair<string, Bounds> entry, bool optional)
            {
                var (id, range) = entry;
                if (range == null) throw new MixinException("AM240", $"'{p.Id}': null bounds for '{id}'.");
                return new(id, range.Min, range.MaxExclusive, optional);
            }
            var deps = p.Requires.Select(d => Convert(d, false)).Concat(p.Optional.Select(d => Convert(d, true)));
            Check(p.Mixins.All(r => r != null), $"'{p.Id}': null mixin rule.");
            plugins.Add(new(p.Id, p.Name ?? p.Id, p.Version, Path.GetFileNameWithoutExtension(p.Assembly),
                disabled.Remove(p.Id), deps.ToArray(), p.Before, p.After,
                p.Mixins.Select(r => new MixinDecision(r.Id, r.Feature, r.WhenPlugin, default)).ToArray()));
        }
        Check(disabled.Count == 0, $"Unknown disabled plugin: {string.Join(", ", disabled.Order(StringComparer.Ordinal))}.", "AM247");
        var resolved = Resolve(config.Features, plugins.ToArray(), manifests, audit);
        return resolved == null ? null : new(resolved, files);
    }
}
