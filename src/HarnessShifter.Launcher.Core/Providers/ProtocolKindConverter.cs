using System.Text.Json;
using System.Text.Json.Serialization;

namespace HarnessShifter.Launcher.Core.Providers;

/// <summary>
/// Reads the protocol spellings in settings: canonical lowercase names in
/// any casing, plus the numeric ordinals written by earlier builds. Writes
/// only the canonical lowercase name. Uses the shared parser so the file
/// format and the CLI agree on what a protocol is.
/// </summary>
public sealed class ProtocolKindConverter : JsonConverter<ProtocolKind>
{
    public override ProtocolKind Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            string value = reader.GetString()!;
            return ProviderResolution.TryParseProtocol(value)
                   ?? throw new JsonException($"Unknown protocol '{value}'.");
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int ordinal))
        {
            return ordinal switch
            {
                0 => ProtocolKind.OpenAiChat,
                1 => ProtocolKind.OpenAiResponses,
                2 => ProtocolKind.Anthropic,
                _ => throw new JsonException($"Unknown protocol ordinal {ordinal}."),
            };
        }

        throw new JsonException("Protocol must be a name or an ordinal.");
    }

    public override void Write(
        Utf8JsonWriter writer,
        ProtocolKind value,
        JsonSerializerOptions options) =>
        writer.WriteStringValue(ProviderResolution.ProtocolName(value));
}
