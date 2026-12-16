using System.Text.Json.Serialization;

namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// One running proxy in the lifecycle registry. The entry holds no credential
/// or request material, so a reader can safely list it on disk.
/// </summary>
public sealed record ProxyRegistryEntry(
    [property: JsonPropertyName("pid")] int Pid,
    [property: JsonPropertyName("port")] int Port,
    [property: JsonPropertyName("targetEndpoint")] string TargetEndpoint,
    [property: JsonPropertyName("protocol")] string Protocol,
    [property: JsonPropertyName("headerName")] string HeaderName,
    [property: JsonPropertyName("origin")] ProxyOrigin Origin,
    [property: JsonPropertyName("startedAtUtc")] DateTimeOffset StartedAtUtc);
