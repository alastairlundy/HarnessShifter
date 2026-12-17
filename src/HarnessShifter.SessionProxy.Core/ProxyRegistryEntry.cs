using System.Text.Json.Serialization;

namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// One running proxy in the lifecycle registry. The target is a one-way
/// fingerprint, not the real endpoint: a query can carry a credential, and
/// the entry holds no such material, so a reader can safely list it on disk.
/// A caller may construct an entry with a raw endpoint; the registry hashes it
/// before persisting.
/// </summary>
public sealed record ProxyRegistryEntry(
    [property: JsonPropertyName("pid")] int Pid,
    [property: JsonPropertyName("port")] int Port,
    [property: JsonPropertyName("targetEndpoint")] string TargetEndpoint,
    [property: JsonPropertyName("protocol")] string Protocol,
    [property: JsonPropertyName("headerName")] string HeaderName,
    [property: JsonPropertyName("origin")] ProxyOrigin Origin,
    [property: JsonPropertyName("startedAtUtc")] DateTimeOffset StartedAtUtc);
