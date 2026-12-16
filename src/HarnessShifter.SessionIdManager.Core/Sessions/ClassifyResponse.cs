using System.Text.Json.Serialization;

namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>Response from the classify route.</summary>
public sealed record ClassifyResponse(
    [property: JsonPropertyName("sessionId")] string SessionId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("forked")] bool Forked);
