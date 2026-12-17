using System.Text;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionProxy.Core;
using Microsoft.Extensions.Primitives;

namespace HarnessShifter.SessionProxy.Endpoints;

/// <summary>
/// The two routes the host serves: the reuse handshake and the catch-all
/// forwarder. Forwarding is the same for every wire protocol, but consulting
/// the session service is not: the classify body is projected from the
/// request's protocol before the request itself is forwarded unchanged.
/// </summary>
internal static class ProxyEndpoints
{
    private static readonly string[] ForwardMethods =
        ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];

    /// <summary>Maps the health route for the launcher's reuse probe.</summary>
    public static void MapHealthEndpoint(this WebApplication app) =>
        app.MapGet(Program.HealthPath, HandleHealth);

    /// <summary>Maps every other request to the forwarding core.</summary>
    public static void MapForwardingEndpoint(this WebApplication app) =>
        app.MapMethods("/{**path}", ForwardMethods, HandleForwardAsync);

    private static IResult HandleHealth(ProxyArguments arguments, ServiceSettings settings) =>
        Results.Ok(new ProxyHealthPayload(
            "ok",
            ProxySettings.HealthServiceIdentifier,
            SessionServiceVersion.Current,
            ProxyTargetIdentity.Fingerprint(arguments.TargetEndpoint),
            arguments.Protocol,
            arguments.HeaderName,
            settings.ListenPort,
            arguments.Origin));

    private static async Task HandleForwardAsync(
        HttpRequest request,
        HttpResponse response,
        ProxyArguments arguments,
        ProxyForwarder forwarder,
        ISessionClassifyClient classifyClient,
        ProxyIdleMonitor idleMonitor,
        ProxyDiagnosticLog diagnosticLog,
        CancellationToken cancellationToken)
    {
        byte[] body = await ReadBodyAsync(request, cancellationToken).ConfigureAwait(false);
        List<KeyValuePair<string, string>> headers = ReadHeaders(request);
        string? sessionValue = await ResolveSessionAsync(
            request, headers, body, arguments.Protocol, classifyClient, diagnosticLog, cancellationToken)
            .ConfigureAwait(false);

        ProxyForwardRequest outgoing = new(
            new HttpMethod(request.Method),
            arguments.TargetEndpoint,
            BuildIncomingPath(request),
            headers,
            new MemoryStream(body, writable: false),
            sessionValue,
            sessionValue is not null);

        ProxyForwardResponse upstream = await forwarder
            .ForwardAsync(outgoing, cancellationToken).ConfigureAwait(false);
        idleMonitor.NoteProxiedConnection();
        await WriteUpstreamAsync(response, upstream, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using MemoryStream buffer = new();
        await request.Body.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    private static List<KeyValuePair<string, string>> ReadHeaders(HttpRequest request)
    {
        List<KeyValuePair<string, string>> headers = [];
        foreach (KeyValuePair<string, StringValues> header in request.Headers)
        {
            foreach (string? value in header.Value)
            {
                headers.Add(new KeyValuePair<string, string>(header.Key, value ?? string.Empty));
            }
        }

        return headers;
    }

    private static async Task<string?> ResolveSessionAsync(
        HttpRequest request,
        IReadOnlyList<KeyValuePair<string, string>> headers,
        byte[] body,
        string protocol,
        ISessionClassifyClient classifyClient,
        ProxyDiagnosticLog diagnosticLog,
        CancellationToken cancellationToken)
    {
        if (ProxyForwarder.HasHarnessIdentifier(headers))
        {
            return null;
        }

        // Only the conversation fields leave the proxy for the classify
        // service. Headers (including credentials) go solely to the upstream.
        string classifyBody = ClassifyBodyNormalizer.ForClassify(
            Encoding.UTF8.GetString(body), protocol);
        ClassifyResponse? outcome = await classifyClient.ConsultAsync(
            classifyBody,
            ReadHeader(request, SessionClassifyClient.HarnessHeader),
            ReadHeader(request, SessionClassifyClient.AgentHeader),
            cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(outcome?.SessionId))
        {
            diagnosticLog.WriteDegradation(ProxyDiagnosticKind.ClassifyUnreachable);
            return null;
        }

        return outcome.SessionId;
    }

    private static string BuildIncomingPath(HttpRequest request)
    {
        string path = request.Path.Value ?? "/";
        return request.QueryString.HasValue ? path + request.QueryString.Value : path;
    }

    private static async Task WriteUpstreamAsync(
        HttpResponse response,
        ProxyForwardResponse upstream,
        CancellationToken cancellationToken)
    {
        response.StatusCode = (int)upstream.StatusCode;
        foreach (KeyValuePair<string, string> header in upstream.Headers)
        {
            response.Headers.Append(header.Key, header.Value);
        }

        using Stream body = upstream.Body;
        await body.CopyToAsync(response.Body, cancellationToken).ConfigureAwait(false);
    }

    private static string? ReadHeader(HttpRequest request, string name) =>
        request.Headers.TryGetValue(name, out StringValues values) ? values.FirstOrDefault() : null;
}
