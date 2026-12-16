using System.Net;
using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// Protocol-agnostic forwarding. Responses stream from upstream through the
/// returned stream. The forwarder buffers the request body before the send,
/// strips hop-by-hop headers, and preserves all other headers verbatim.
/// </summary>
public sealed class ProxyForwarder
{
    /// <summary>The send completes at response headers so no body is buffered here.</summary>
    public const HttpCompletionOption ResponseCompletion = HttpCompletionOption.ResponseHeadersRead;

    private static readonly HashSet<string> HopByHopHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection",
        "Keep-Alive",
        "Transfer-Encoding",
        "TE",
        "Trailer",
    };

    private static readonly HashSet<string> ContentHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Allow",
        "Content-Disposition",
        "Content-Encoding",
        "Content-Language",
        "Content-Location",
        "Content-MD5",
        "Content-Range",
        "Content-Type",
        "Expires",
        "Last-Modified",
    };

    private static readonly HashSet<string> HarnessIdentifierHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "X-Session-Id",
        "x-session-affinity",
        "x-claude-code-session-id",
        "session-id",
    };

    private readonly ProxyHttpSend _send;

    public ProxyForwarder(HttpClient client, string sessionHeaderName)
        : this(ValidateClient(client), sessionHeaderName)
    {
    }

    public ProxyForwarder(ProxyHttpSend send, string sessionHeaderName)
    {
        ArgumentNullException.ThrowIfNull(send);
        if (!SessionHeaderValidator.IsValid(sessionHeaderName))
        {
            throw new ArgumentException("The session header name must be an RFC 9110 token.", nameof(sessionHeaderName));
        }

        _send = send;
        SessionHeaderName = sessionHeaderName;
    }

    /// <summary>Header the proxy adds when no harness identifier matched.</summary>
    public string SessionHeaderName { get; }

    /// <summary>
    /// Checks request headers for a harness-provided conversation identifier.
    /// Only the four known identifier names match, so machine-scoped and
    /// parent, subagent, or thread identifiers are never mistaken for one.
    /// </summary>
    public static bool HasHarnessIdentifier(IReadOnlyList<KeyValuePair<string, string>>? headers) =>
        headers is not null
        && headers.Any(header => HarnessIdentifierHeaders.Contains(header.Key));

    /// <summary>Joins the real base URL and the incoming path into an upstream URL.</summary>
    public static Uri BuildTarget(string realBase, string incomingPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(realBase);
        string baseText = realBase.TrimEnd('/');
        string path = string.IsNullOrEmpty(incomingPath) ? "/" : incomingPath;
        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        return new Uri(baseText + path, UriKind.Absolute);
    }

    public async Task<ProxyForwardResponse> ForwardAsync(
        ProxyForwardRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Uri target = BuildTarget(request.TargetBase, request.IncomingPath);
        using HttpRequestMessage outbound = new(request.Method, target);

        if (request.Body is not null)
        {
            using MemoryStream buffer = new();
            await request.Body.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            outbound.Content = new ByteArrayContent(buffer.ToArray());
        }

        foreach (KeyValuePair<string, string> header in request.Headers ?? [])
        {
            if (IsHopByHop(header.Key) || string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            AddHeader(outbound, header.Key, header.Value);
        }

        if (request.InjectSessionHeader && !string.IsNullOrEmpty(request.SessionHeaderValue))
        {
            outbound.Headers.TryAddWithoutValidation(SessionHeaderName, request.SessionHeaderValue);
        }

        HttpResponseMessage response = await _send(outbound, ResponseCompletion, cancellationToken)
            .ConfigureAwait(false);
        return new ProxyForwardResponse(
            response.StatusCode,
            response.ReasonPhrase,
            ReadResponseHeaders(response),
            response.Content is null
                ? Stream.Null
                : await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
    }

    internal static bool IsHopByHop(string name) =>
        HopByHopHeaders.Contains(name) || name.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase);

    private static ProxyHttpSend ValidateClient(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        client.Timeout = Timeout.InfiniteTimeSpan;
        return (request, completion, cancellationToken) =>
            client.SendAsync(request, completion, cancellationToken);
    }

    private static void AddHeader(HttpRequestMessage request, string name, string value)
    {
        if (ContentHeaders.Contains(name) && request.Content is not null)
        {
            request.Content.Headers.TryAddWithoutValidation(name, value);
            return;
        }

        request.Headers.TryAddWithoutValidation(name, value);
    }

    private static IReadOnlyList<KeyValuePair<string, string>> ReadResponseHeaders(HttpResponseMessage response)
    {
        List<KeyValuePair<string, string>> headers = [];
        AddHeaders(headers, response.Headers);
        if (response.Content is not null)
        {
            AddHeaders(headers, response.Content.Headers);
        }

        return headers;
    }

    private static void AddHeaders(
        List<KeyValuePair<string, string>> target,
        IEnumerable<KeyValuePair<string, IEnumerable<string>>> source)
    {
        foreach (KeyValuePair<string, IEnumerable<string>> header in source)
        {
            if (IsHopByHop(header.Key))
            {
                continue;
            }

            foreach (string value in header.Value)
            {
                target.Add(new KeyValuePair<string, string>(header.Key, value));
            }
        }
    }
}
