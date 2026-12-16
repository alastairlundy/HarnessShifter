using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// Typed client for the session ID manager's classify route. The port and path
/// come from the service's config file, never from proxy arguments. Every
/// failure collapses to null so request forwarding can continue without a
/// session header.
/// </summary>
public sealed class SessionClassifyClient : ISessionClassifyClient
{
    /// <summary>Header carrying the harness declaration to the service.</summary>
    public const string HarnessHeader = "X-Session-Harness";

    /// <summary>Header carrying the agent declaration to the service.</summary>
    public const string AgentHeader = "X-Session-Agent";

    private readonly HttpClient _client;

    public SessionClassifyClient(
        HttpClient client,
        ServiceSettings? settings = null,
        string? configDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;

        ServiceSettings effective = settings ?? ServiceSettings.Load(configDirectory);
        string port = effective.ListenPort.ToString(CultureInfo.InvariantCulture);
        string path = effective.EndpointPath.StartsWith('/')
            ? effective.EndpointPath
            : "/" + effective.EndpointPath;
        Endpoint = new Uri($"http://127.0.0.1:{port}{path}", UriKind.Absolute);
    }

    /// <summary>Full URL the client posts to, derived from service settings.</summary>
    public Uri Endpoint { get; }

    public async Task<ClassifyResponse?> ConsultAsync(
        string requestJson,
        string? harness,
        string? agent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requestJson);
        using HttpRequestMessage request = new(HttpMethod.Post, Endpoint);
        request.Content = new StringContent(requestJson, Encoding.UTF8, "application/json");
        AddDeclaration(request, HarnessHeader, harness);
        AddDeclaration(request, AgentHeader, agent);

        try
        {
            using HttpResponseMessage response = await _client
                .SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return null;
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            ClassifyResponse? parsed = JsonSerializer.Deserialize(body, ProxyJsonContext.Default.ClassifyResponse);
            return string.IsNullOrEmpty(parsed?.SessionId) ? null : parsed;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static void AddDeclaration(HttpRequestMessage request, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            request.Headers.TryAddWithoutValidation(name, value.Trim());
        }
    }
}
