using System.Security.Cryptography;
using System.Text.Json;
using Astra.Mixin.Mapping;
using Mono.Cecil;

namespace Astra.Mixin.Weaver;

public sealed record RefmapEntry(string Kind, string Source, string Target);

/// <summary>Original mod identity, rewritten output and path-independent, ordered CLR mappings.</summary>
public sealed record RefmapReport(string Mod, string Environment, string OriginalSha256, string OutputSha256,
    string MappingSha256, RefmapEntry[] Entries)
{
    internal static string Digest(string mod, string environment, RefmapEntry[] entries) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { mod, environment, entries })));
}

/// <summary>Read a compiled refmap without loading or executing the plugin.</summary>
public static class Refmaps
{
    public static string Extract(string modPath, string? environment = null)
    {
        using var graph = new AssemblyGraph();
        var mod = graph.Entry(modPath);
        var maps = Embedded(mod);
        if (environment == null && maps.Count == 1) environment = maps.Keys.Single();
        if (environment == null || !maps.TryGetValue(environment, out var map))
            throw new MixinException("AM291", $"Choose an embedded environment for '{mod.Name}'. " +
                $"Available: {string.Join(", ", maps.Keys.Order(StringComparer.Ordinal))}.");
        return map.ToJson();
    }

    private static MapDocument Read(string text)
    {
        try { return MapDocument.Parse(text); }
        catch (JsonException e) { throw new MixinException("AM290", $"Invalid refmap: {e.Message}", e); }
    }

    private static Dictionary<string, MapDocument> Embedded(AssemblyGraph.Input mod)
    {
        var maps = new Dictionary<string, MapDocument>(StringComparer.Ordinal);
        foreach (var attr in mod.Definition.CustomAttributes.Where(a =>
            a.AttributeType.FullName == "System.Reflection.AssemblyMetadataAttribute"))
        {
            if (attr.ConstructorArguments is not [{ Value: string key }, var data] ||
                !key.StartsWith(MapDocument.MetadataKey, StringComparison.Ordinal)) continue;
            var map = Read(data.Value as string ?? "");
            if (map.Mod != mod.Name || key != MapDocument.MetadataKey + map.Environment ||
                !maps.TryAdd(map.Environment, map))
                throw new MixinException("AM291", $"Duplicate or misidentified embedded refmap in '{mod.Name}'.");
        }
        return maps;
    }

    internal static (RefmapReport[] Reports, ModuleImage[] Images) Apply(AssemblyGraph graph,
        AssemblyGraph.Input[] mods, WeaveRequest request)
    {
        string? environment = request.MappingEnvironment;
        if (environment == null && request.RefmapPaths.Count == 0) return ([], mods.Select(m => m.Image).ToArray());
        var external = new Dictionary<string, MapDocument>(StringComparer.Ordinal);
        foreach (string path in request.RefmapPaths)
        {
            MapDocument map;
            try { map = Read(File.ReadAllText(path, new System.Text.UTF8Encoding(false, true))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            {
                throw new MixinException("AM290", $"Cannot read refmap '{path}': {e.Message}", e);
            }
            environment ??= map.Environment;
            if (environment != map.Environment || !external.TryAdd(map.Mod, map) || !mods.Any(m => m.Name == map.Mod))
                throw new MixinException("AM291", $"Refmap must identify one active plugin in '{environment}', once only. Got {map.Mod}/{map.Environment}.");
        }
        if (environment == null || !MapDocument.ValidEnvironment(environment))
            throw new MixinException("AM291", "Specify a valid mapping environment.");

        var reports = new List<RefmapReport>();
        var images = new List<ModuleImage>();
        foreach (var mod in mods)
        {
            if (!external.TryGetValue(mod.Name, out var map))
            {
                var embedded = Embedded(mod);
                if (embedded.Count == 0)
                {
                    images.Add(mod.Image);
                    continue;
                }
                if (!embedded.TryGetValue(environment, out map))
                    throw new MixinException("AM291", $"'{mod.Name}' has no embedded refmap for '{environment}'.");
            }
            mod.CheckWritable();
            var remapper = new ReferenceRemapper(graph, map);
            remapper.Rewrite(mod.Definition.MainModule);
            using var bytes = new MemoryStream();
            mod.Definition.Write(bytes, new WriterParameters { DeterministicMvid = true });
            var image = mod.Image with { Bytes = bytes.ToArray() };
            images.Add(image);
            var rows = remapper.Entries.ToArray();
            reports.Add(new(mod.Name, environment, mod.Image.Sha256, image.Sha256,
                RefmapReport.Digest(mod.Name, environment, rows), rows));
        }
        if (reports.Count == 0) throw new MixinException("AM291", $"No active refmap for '{environment}'.");
        return (reports.ToArray(), images.ToArray());
    }
}
