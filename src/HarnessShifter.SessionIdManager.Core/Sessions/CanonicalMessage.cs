using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HarnessShifter.SessionIdManager.Core.Serialization;

namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>
/// Builds canonical forms of history messages and assistant replies and hashes
/// them with one function. The forms drop JSON whitespace and property order so
/// that formatting differences do not split one conversation.
/// </summary>
public static class CanonicalMessage
{
    private const char FieldSeparator = '\u001F';

    /// <summary>
    /// Builds the canonical form of one history message: role, content text,
    /// tool calls, and <c>tool_call_id</c> when the message carries one.
    /// </summary>
    public static string CanonicalizeHistoryMessage(JsonElement message)
    {
        StringBuilder builder = new();
        AppendField(builder, "role", ReadString(message, "role"));
        AppendField(builder, "content", CanonicalizeContent(message));
        AppendField(builder, "tool_calls", CanonicalizeToolCalls(message));

        if (TryReadString(message, "tool_call_id", out string toolCallId))
        {
            AppendField(builder, "tool_call_id", toolCallId);
        }

        return builder.ToString();
    }

    /// <summary>Builds the canonical form of one assistant reply: content text and tool calls.</summary>
    public static string CanonicalizeAssistantReply(JsonElement reply)
    {
        StringBuilder builder = new();
        AppendField(builder, "content", CanonicalizeContent(reply));
        AppendField(builder, "tool_calls", CanonicalizeToolCalls(reply));
        return builder.ToString();
    }

    /// <summary>
    /// Reads the message text from a string content value or from the
    /// concatenation of the <c>text</c> parts in array content. Classifiers
    /// and canonical forms use the same extraction.
    /// </summary>
    public static string ContentText(JsonElement message)
    {
        if (!TryReadProperty(message, "content", out JsonElement content))
        {
            return string.Empty;
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString() ?? string.Empty;
        }

        if (content.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        StringBuilder builder = new();
        foreach (JsonElement part in content.EnumerateArray())
        {
            if (TryReadString(part, "text", out string text))
            {
                builder.Append(text);
            }
        }

        return builder.ToString();
    }

    /// <summary>Hashes a canonical form with SHA-256 and returns lowercase hex.</summary>
    public static string Hash(string canonicalForm)
    {
        ArgumentNullException.ThrowIfNull(canonicalForm);
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalForm));
        return Convert.ToHexStringLower(digest);
    }

    /// <summary>Hashes the canonical form of a history message.</summary>
    public static string HashHistoryMessage(JsonElement message) =>
        Hash(CanonicalizeHistoryMessage(message));

    /// <summary>Hashes the canonical form of an assistant reply.</summary>
    public static string HashAssistantReply(JsonElement reply) =>
        Hash(CanonicalizeAssistantReply(reply));

    // Each value carries its length so text containing the separator cannot
    // change where the next field starts.
    private static void AppendField(StringBuilder builder, string name, string value)
    {
        builder.Append(name)
            .Append(FieldSeparator)
            .Append(value.Length)
            .Append(FieldSeparator)
            .Append(value)
            .Append(FieldSeparator);
    }

    private static string ReadString(JsonElement element, string propertyName) =>
        TryReadString(element, propertyName, out string value) ? value : string.Empty;

    private static bool TryReadString(JsonElement element, string propertyName, out string value)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(propertyName, out JsonElement property) &&
            property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString() ?? string.Empty;
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static string CanonicalizeContent(JsonElement message) => ContentText(message);

    private static string CanonicalizeToolCalls(JsonElement message)
    {
        StringBuilder builder = new();
        if (TryReadProperty(message, "tool_calls", out JsonElement calls) &&
            calls.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement call in calls.EnumerateArray())
            {
                AppendField(builder, "call", CanonicalizeToolCall(call));
            }
        }

        return builder.ToString();
    }

    private static string CanonicalizeToolCall(JsonElement call)
    {
        StringBuilder builder = new();
        AppendField(builder, "id", ReadString(call, "id"));
        AppendField(builder, "type", ReadString(call, "type"));

        if (TryReadProperty(call, "function", out JsonElement function) &&
            function.ValueKind == JsonValueKind.Object)
        {
            AppendField(builder, "name", ReadString(function, "name"));
            AppendField(builder, "arguments", CanonicalizeArguments(function));
        }

        return builder.ToString();
    }

    // Every value the request parser accepts must canonicalize without
    // throwing. JsonDocument.Parse accepts strings carrying unpaired
    // surrogates, but GetString() on them throws InvalidOperationException,
    // and the same failure can surface inside CanonicalizeJson for nested
    // strings. Those paths previously escaped (only JsonException from
    // parsing the string form was caught), so they fall back to raw:.
    // Successful canonicalizations keep their existing values byte for byte,
    // so no previously computed hash changes.
    private static string CanonicalizeArguments(JsonElement function)
    {
        if (!TryReadProperty(function, "arguments", out JsonElement arguments))
        {
            return string.Empty;
        }

        try
        {
            return CanonicalizeArgumentsValue(arguments);
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or JsonException
            or ObjectDisposedException
            or ArgumentException)
        {
            return RawArgumentsFallback(arguments);
        }
    }

    private static string CanonicalizeArgumentsValue(JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.String)
        {
            return "json:" + CanonicalizeJson(arguments);
        }

        string text = arguments.GetString() ?? string.Empty;
        if (text.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return "json:" + CanonicalizeJson(document.RootElement);
        }
        catch (JsonException)
        {
            // A provider may send arguments that are not JSON. Keep the text
            // verbatim so classification never fails on it, and mark it raw so
            // it cannot collide with the canonical form of parsed arguments.
            return "raw:" + text;
        }
    }

    // GetString() could not materialize this value (for example an unpaired
    // surrogate), or canonicalization of a nested string failed the same
    // way. The raw text keeps distinct values distinct under the raw:
    // marker; if even that is unavailable (a disposed or undefined
    // element), the bare marker is the only distinct-from-json: form left.
    private static string RawArgumentsFallback(JsonElement arguments)
    {
        try
        {
            return "raw:" + arguments.GetRawText();
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or JsonException
            or ObjectDisposedException
            or ArgumentException)
        {
            return "raw:";
        }
    }

    private static bool TryReadProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    private static string CanonicalizeJson(JsonElement element)
    {
        StringBuilder builder = new();
        AppendJson(builder, element);
        return builder.ToString();
    }

    private static void AppendJson(StringBuilder builder, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                AppendJsonObject(builder, element);
                break;
            case JsonValueKind.Array:
                AppendJsonArray(builder, element);
                break;
            case JsonValueKind.String:
                AppendJsonString(builder, element.GetString() ?? string.Empty);
                break;
            default:
                builder.Append(element.GetRawText());
                break;
        }
    }

    private static void AppendJsonObject(StringBuilder builder, JsonElement element)
    {
        builder.Append('{');
        bool first = true;
        foreach (JsonProperty property in element.EnumerateObject()
            .OrderBy(property => property.Name, StringComparer.Ordinal))
        {
            if (!first)
            {
                builder.Append(',');
            }

            first = false;
            AppendJsonString(builder, property.Name);
            builder.Append(':');
            AppendJson(builder, property.Value);
        }

        builder.Append('}');
    }

    private static void AppendJsonArray(StringBuilder builder, JsonElement element)
    {
        builder.Append('[');
        bool first = true;
        foreach (JsonElement item in element.EnumerateArray())
        {
            if (!first)
            {
                builder.Append(',');
            }

            first = false;
            AppendJson(builder, item);
        }

        builder.Append(']');
    }

    private static void AppendJsonString(StringBuilder builder, string value) =>
        builder.Append(JsonSerializer.Serialize(value, ServiceJsonContext.Default.String));
}
