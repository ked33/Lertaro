using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lertaro.Plugins.CoreExtensions.Models;

// Invalid ordering metadata must not prevent otherwise valid filter rules from loading.
internal sealed class CustomFilterOrderConverter : JsonConverter<long>
{
    public CustomFilterOrderConverter() { }

    public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var value) && value > 0)
            return value;
        reader.Skip();
        return 0;
    }

    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(Math.Max(0, value));
}
