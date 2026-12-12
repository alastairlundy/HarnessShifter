using System.Text.Json.Serialization;

namespace HarnessShifter.SessionIdManager.Endpoints;

/// <summary>One entry in the session listing.</summary>
internal sealed record ChainEntryResponse(
    [property: JsonPropertyName("sessionId")] string SessionId,
    [property: JsonPropertyName("historyHash")] string HistoryHash);
