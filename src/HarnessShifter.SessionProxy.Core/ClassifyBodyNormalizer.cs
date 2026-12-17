using System.Buffers;
using System.Text;
using System.Text.Json;
using HarnessShifter.Protocols;

namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// Builds the body the proxy sends to the session ID manager's classify route.
/// The upstream request is never changed: this projection exists only so the
/// classify service sees conversation history it can hash.
///
/// Chat Completions and Anthropic bodies keep their history in <c>messages</c>,
/// so only the fields classification reads are copied. OpenAI Responses bodies
/// keep it in <c>instructions</c> and <c>input</c>, which the service cannot
/// read, so those items are projected into a minimal Chat-Completions-shaped
/// <c>messages</c> array. Nothing else from the request - in particular no
/// credential field or harness header - reaches the classify service.
/// </summary>
public static class ClassifyBodyNormalizer
{
    private static readonly string[] LimitFields =
    [
        "max_tokens",
        "max_completion_tokens",
        "max_output_tokens",
    ];

    /// <summary>
    /// Returns the JSON to consult the classify service with. A malformed or
    /// non-object body is returned verbatim so the service can reject it and
    /// the proxy can fail open, exactly as before.
    /// </summary>
    public static string ForClassify(string requestJson, string? protocol)
    {
        ArgumentNullException.ThrowIfNull(requestJson);
        try
        {
            using JsonDocument document = JsonDocument.Parse(requestJson);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return requestJson;
            }

            // A Responses body that already carries messages is treated like
            // any other Chat-Completions-shaped request, so a client that
            // sends both keeps its existing classification behaviour.
            if (ProtocolParser.TryParse(protocol) == ProtocolKind.OpenAiResponses
                && !root.TryGetProperty("messages", out _)
                && (root.TryGetProperty("input", out _) || root.TryGetProperty("instructions", out _)))
            {
                return WriteResponsesBody(root);
            }

            return WriteChatBody(root);
        }
        catch (JsonException)
        {
            return requestJson;
        }
    }

    // Classification reads messages, stream and the limit fields, and the
    // evidence log reads the same limit fields. Copying just those keeps every
    // decision the service makes identical while dropping everything else.
    private static string WriteChatBody(JsonElement root)
    {
        ArrayBufferWriter<byte> buffer = new();
        using Utf8JsonWriter writer = new(buffer);
        writer.WriteStartObject();
        if (root.TryGetProperty("messages", out JsonElement messages) && messages.ValueKind == JsonValueKind.Array)
        {
            writer.WritePropertyName("messages");
            messages.WriteTo(writer);
        }

        if (root.TryGetProperty("stream", out JsonElement stream)
            && stream.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            writer.WriteBoolean("stream", stream.GetBoolean());
        }

        foreach (string field in LimitFields)
        {
            if (root.TryGetProperty(field, out JsonElement limit) && limit.ValueKind == JsonValueKind.Number)
            {
                writer.WritePropertyName(field);
                limit.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    // Responses has no system/user role objects at the top level: instructions
    // is the system prompt and input is a list of items. Each item is reduced
    // to the role, text and tool-call fields the canonical message hash uses.
    // Limit and stream fields are deliberately omitted so a one-message
    // Responses turn is a conversation (and can keep an identifier) rather
    // than an auxiliary request that mints a new one each time.
    private static string WriteResponsesBody(JsonElement root)
    {
        ArrayBufferWriter<byte> buffer = new();
        using Utf8JsonWriter writer = new(buffer);
        writer.WriteStartObject();
        writer.WritePropertyName("messages");
        writer.WriteStartArray();

        if (root.TryGetProperty("instructions", out JsonElement instructions))
        {
            WriteMessage(writer, "system", ReadText(instructions));
        }

        if (root.TryGetProperty("input", out JsonElement input))
        {
            if (input.ValueKind == JsonValueKind.String)
            {
                WriteMessage(writer, "user", ReadText(input));
            }
            else if (input.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in input.EnumerateArray())
                {
                    WriteItem(writer, item);
                }
            }
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteItem(Utf8JsonWriter writer, JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        string type = ReadString(item, "type");
        if (string.Equals(type, "function_call", StringComparison.Ordinal))
        {
            WriteToolCall(writer, item);
            return;
        }

        if (string.Equals(type, "function_call_output", StringComparison.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("role", "tool");
            writer.WriteString("content",
                item.TryGetProperty("output", out JsonElement output) ? ReadText(output) : string.Empty);
            writer.WriteString("tool_call_id", ReadString(item, "call_id"));
            writer.WriteEndObject();
            return;
        }

        if (!item.TryGetProperty("role", out JsonElement role) || role.ValueKind != JsonValueKind.String)
        {
            // Reasoning items and references have no conversation text.
            // Skipping them keeps matching stable when a client adds them
            // between turns.
            return;
        }

        WriteMessage(
            writer,
            role.GetString() ?? string.Empty,
            item.TryGetProperty("content", out JsonElement content) ? ReadText(content) : string.Empty);
    }

    private static void WriteToolCall(Utf8JsonWriter writer, JsonElement item)
    {
        writer.WriteStartObject();
        writer.WriteString("role", "assistant");
        writer.WriteString("content", string.Empty);
        writer.WritePropertyName("tool_calls");
        writer.WriteStartArray();
        writer.WriteStartObject();
        writer.WriteString("id", ReadString(item, "call_id"));
        writer.WriteString("type", "function");
        writer.WriteStartObject("function");
        writer.WriteString("name", ReadString(item, "name"));
        writer.WriteString("arguments",
            item.TryGetProperty("arguments", out JsonElement arguments) ? ReadText(arguments) : string.Empty);
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteMessage(Utf8JsonWriter writer, string role, string text)
    {
        writer.WriteStartObject();
        writer.WriteString("role", role);
        writer.WriteString("content", text);
        writer.WriteEndObject();
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? ReadText(value)
            : string.Empty;

    // Content is a string or an array of parts. Only each part's text is
    // copied: image URLs and other payloads never go to the classify service.
    private static string ReadText(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            try
            {
                return value.GetString() ?? string.Empty;
            }
            catch (InvalidOperationException)
            {
                // An unpaired surrogate cannot be materialised as a string.
                return string.Empty;
            }
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            StringBuilder builder = new();
            foreach (JsonElement part in value.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.Object
                    && part.TryGetProperty("text", out JsonElement text)
                    && text.ValueKind == JsonValueKind.String)
                {
                    try
                    {
                        builder.Append(text.GetString());
                    }
                    catch (InvalidOperationException)
                    {
                        // Keep the rest of the parts; this one contributes no text.
                    }
                }
            }

            return builder.ToString();
        }

        return string.Empty;
    }
}
