using System.Text.Json.Serialization;

namespace HarnessShifter.SessionIdManager.Endpoints;

/// <summary>Response from the health route, including the service version.</summary>
internal sealed record HealthResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("service")] string Service,
    [property: JsonPropertyName("version")] string Version);
