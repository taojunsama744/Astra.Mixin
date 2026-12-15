using System.Text.Json;
using System.Text.Json.Serialization;

namespace Astra.Mixin.Weaver;

// JsonStringEnumConverter accepts comma-separated combinations even for non-Flags enums.
// A plan represents exactly one named choice at each such property.
internal sealed class SingleEnumNameConverter : JsonConverterFactory
{
    public override bool CanConvert(Type type) => type.IsEnum && !type.IsDefined(typeof(FlagsAttribute), false);

    public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(Converter<>).MakeGenericType(type))!;

    private sealed class Converter<T> : JsonConverter<T> where T : struct, Enum
    {
        private static readonly Dictionary<string, T> Values = Enum.GetNames<T>()
            .ToDictionary(name => name, name => Enum.Parse<T>(name), StringComparer.OrdinalIgnoreCase);

        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && Values.TryGetValue(reader.GetString()!.Trim(), out var value))
                return value;
            throw new JsonException($"Expected a single {typeof(T).Name} name.");
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(Enum.GetName(value) ?? throw new JsonException($"Unknown {typeof(T).Name}."));
    }
}
