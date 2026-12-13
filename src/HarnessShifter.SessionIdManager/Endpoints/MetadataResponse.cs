using System.Text.Json.Serialization;

namespace HarnessShifter.SessionIdManager.Endpoints;

/// <summary>Aggregated metadata for one session identifier.</summary>
internal sealed record MetadataResponse(
    [property: JsonPropertyName("sessionId")] string SessionId,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("lastActivity")] DateTimeOffset LastActivity,
    [property: JsonPropertyName("messageCount")] int MessageCount,
    [property: JsonPropertyName("harness")] string? Harness,
    [property: JsonPropertyName("agent")] string? Agent,
    [property: JsonPropertyName("historyHashes")] IReadOnlyList<string> HistoryHashes);
