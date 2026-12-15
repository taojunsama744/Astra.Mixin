using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Cli;

internal static class Formats
{
    public static string VersionJson() => JsonSerializer.Serialize(new
    {
        Version = CommandLine.Version,
        ContractVersion = typeof(CallbackInfo).Assembly.GetName().Version!.ToString(),
        Runtime = Environment.Version.ToString(),
        RuntimeIdentifier = RuntimeInformation.RuntimeIdentifier,
        Architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
        PlanSchema = PlanSnapshot.CurrentSchema
    }, new JsonSerializerOptions { WriteIndented = true });

    public static string Schema(string name)
    {
        if (name is "profile" or "manifest" or "mapping" or "refmap")
        {
            using var schema = typeof(Formats).Assembly.GetManifestResourceStream(name + ".schema.json")!;
            using var reader = new StreamReader(schema);
            return reader.ReadToEnd().TrimEnd();
        }

        Type type = name switch
        {
            "plan" => typeof(PlanSnapshot),
            "audit" => typeof(AuditReport),
            "resolve" => typeof(PluginProfile),
            _ => throw new UsageException("Choose profile, manifest, mapping, refmap, plan, audit or resolve.", "schema")
        };
        var options = ReportJson.CreateOptions();
        options.MakeReadOnly(populateMissingResolver: true);
        var document = options.GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            // Only plans are read back. For output-only reports, unconditional
            // properties such as AuditReport.Status must always be present.
            TransformSchemaNode = (context, node) =>
            {
                if (type != typeof(PlanSnapshot) && node is JsonObject obj && obj["properties"] is JsonObject properties)
                {
                    var required = new JsonArray();
                    foreach (var property in context.TypeInfo.Properties)
                    {
                        var condition = (property.AttributeProvider as MemberInfo)?.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition;
                        if (properties.ContainsKey(property.Name) && condition is null or JsonIgnoreCondition.Never)
                            required.Add(property.Name);
                    }
                    if (required.Count > 0) obj["required"] = required;
                }
                return node;
            }
        }).AsObject();
        document.Insert(0, "$schema", "https://json-schema.org/draft/2020-12/schema");
        document.Insert(1, "title", $"Astra Mixin {type.Name}");
        if (type == typeof(PlanSnapshot))
            document["properties"]!["SchemaVersion"]!["const"] = PlanSnapshot.CurrentSchema;
        return document.ToJsonString(options);
    }
}
