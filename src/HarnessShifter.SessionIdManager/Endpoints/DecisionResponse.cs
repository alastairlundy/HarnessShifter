using System.Text.Json.Serialization;

namespace HarnessShifter.SessionIdManager.Endpoints;

/// <summary>Response from the decision route.</summary>
internal sealed record DecisionResponse(
    [property: JsonPropertyName("sessionId")] string SessionId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("forked")] bool Forked);
