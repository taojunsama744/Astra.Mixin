using System.Text.Json;
using System.Text.Json.Serialization;

namespace Astra.Mixin.Weaver;

// Shared with the CLI so offline schemas follow the report serializer.
internal static class ReportJson
{
    internal static JsonSerializerOptions CreateOptions() => new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
}
