using System.Text.Json.Serialization;

namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// Health identity a proxy serves. The launcher reads the version to decide
/// whether a running proxy belongs to the same build and can be reused. The
/// target is a one-way fingerprint: the health route is loopback but its
/// reply is still persisted by callers, so it never discloses the endpoint
/// (whose query may carry a credential).
/// </summary>
public sealed record ProxyHealthPayload(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("service")] string Service,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("targetEndpoint")] string TargetEndpoint,
    [property: JsonPropertyName("protocol")] string Protocol,
    [property: JsonPropertyName("headerName")] string HeaderName,
    [property: JsonPropertyName("servicePort")] int ServicePort,
    [property: JsonPropertyName("origin")] ProxyOrigin Origin);
