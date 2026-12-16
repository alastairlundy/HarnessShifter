using System.Net;

namespace HarnessShifter.SessionProxy.Core;

/// <summary>Result of one proxied request. The caller owns and disposes the body stream.</summary>
/// <param name="StatusCode">Upstream status code, passed through unchanged.</param>
/// <param name="ReasonPhrase">Upstream reason phrase.</param>
/// <param name="Headers">Upstream headers with hop-by-hop headers removed.</param>
/// <param name="Body">Streamed upstream response body.</param>
public sealed record ProxyForwardResponse(
    HttpStatusCode StatusCode,
    string? ReasonPhrase,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    Stream Body);
