namespace HarnessShifter.SessionProxy.Core;

/// <summary>Inputs for one proxied request.</summary>
/// <param name="Method">Incoming HTTP method.</param>
/// <param name="TargetBase">Normalized real endpoint from the resolved launch.</param>
/// <param name="IncomingPath">Path and query the harness sent to the proxy.</param>
/// <param name="Headers">Incoming request headers, including duplicates.</param>
/// <param name="Body">Incoming request body, read fully before forwarding.</param>
/// <param name="SessionHeaderValue">Session identity from the classify service.</param>
/// <param name="InjectSessionHeader">Whether to add the configured session header.</param>
public sealed record ProxyForwardRequest(
    HttpMethod Method,
    string TargetBase,
    string IncomingPath,
    IReadOnlyList<KeyValuePair<string, string>>? Headers = null,
    Stream? Body = null,
    string? SessionHeaderValue = null,
    bool InjectSessionHeader = false);
