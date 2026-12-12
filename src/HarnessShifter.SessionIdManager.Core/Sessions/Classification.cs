using System.Text.Json;

namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>
/// Separates short one-shot requests from conversation requests. A request is
/// auxiliary only when it is not streaming, carries exactly one message, its
/// message text is within the configured character limit, and one of the
/// supported limit fields holds a positive value within the configured limit.
/// Every other request is a conversation request.
/// </summary>
public static class Classification
{
    private static readonly string[] LimitFieldNames =
    [
        "max_tokens",
        "max_completion_tokens",
        "max_output_tokens",
    ];

    /// <summary>
    /// Classifies <paramref name="request"/> with the two thresholds in
    /// <paramref name="settings"/>. A malformed request is a conversation
    /// request, so it reaches the decision pipeline.
    /// </summary>
    public static RequestKind Classify(JsonElement request, ServiceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (IsTrue(request, "stream")
            || !TryReadSingleMessage(request, out JsonElement message)
            || CanonicalMessage.ContentText(message).Length > settings.MaxMessageTextCharacters
            || !HasQualifyingLimit(request, settings.MaxLimitValue))
        {
            return RequestKind.Conversation;
        }

        return RequestKind.Auxiliary;
    }

    private static bool IsTrue(JsonElement request, string propertyName) =>
        TryReadProperty(request, propertyName, out JsonElement value)
        && value.ValueKind == JsonValueKind.True;

    private static bool TryReadSingleMessage(JsonElement request, out JsonElement message)
    {
        if (TryReadProperty(request, "messages", out JsonElement messages)
            && messages.ValueKind == JsonValueKind.Array
            && messages.GetArrayLength() == 1)
        {
            message = messages[0];
            return message.ValueKind == JsonValueKind.Object;
        }

        message = default;
        return false;
    }

    private static bool HasQualifyingLimit(JsonElement request, int maximum)
    {
        foreach (string fieldName in LimitFieldNames)
        {
            if (TryReadProperty(request, fieldName, out JsonElement value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetInt32(out int limit)
                && limit > 0
                && limit <= maximum)
            {
                return true;
            }
        }

        return false;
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
}
