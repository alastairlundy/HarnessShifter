using System.Globalization;
using System.Text.Json;

namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// Probes a proxy's loopback health route over HTTP. Any failure, foreign
/// identity, or malformed reply means the registry entry is dead.
/// </summary>
public sealed class ProxyHealthProbe : IProxyHealthProbe
{
    /// <summary>Route every proxy serves for reuse and discovery.</summary>
    public const string HealthPath = "/health";

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    private readonly HttpClient _client;

    public ProxyHealthProbe()
        : this(new HttpClient { Timeout = ProbeTimeout })
    {
    }

    public ProxyHealthProbe(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    public async Task<ProxyHealthPayload?> ProbeAsync(
        ProxyRegistryEntry entry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string port = entry.Port.ToString(CultureInfo.InvariantCulture);
        Uri healthUri = new($"http://127.0.0.1:{port}{HealthPath}", UriKind.Absolute);

        try
        {
            using HttpResponseMessage response = await _client
                .GetAsync(healthUri, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !HasString(root, "status", "ok")
                || !HasString(root, "service", ProxySettings.HealthServiceIdentifier))
            {
                return null;
            }

            string version = ReadString(root, "version");
            string targetEndpoint = ReadString(root, "targetEndpoint");
            string protocol = ReadString(root, "protocol");
            string headerName = ReadString(root, "headerName");
            int servicePort = ReadInt(root, "servicePort", entry.Port);
            ProxyOrigin origin = ReadOrigin(root);
            return new ProxyHealthPayload(
                "ok",
                ProxySettings.HealthServiceIdentifier,
                version,
                targetEndpoint,
                protocol,
                headerName,
                servicePort,
                origin);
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

    private static bool HasString(JsonElement root, string name, string expected) =>
        root.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
        && string.Equals(value.GetString(), expected, StringComparison.Ordinal);

    private static string ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static int ReadInt(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out int parsed)
            ? parsed
            : fallback;

    private static ProxyOrigin ReadOrigin(JsonElement root)
    {
        if (!root.TryGetProperty("origin", out JsonElement value))
        {
            return ProxyOrigin.Manual;
        }

        if (value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out int ordinal)
            && Enum.IsDefined(typeof(ProxyOrigin), ordinal))
        {
            return (ProxyOrigin)ordinal;
        }

        return value.ValueKind == JsonValueKind.String
            && Enum.TryParse(value.GetString(), ignoreCase: true, out ProxyOrigin parsed)
                ? parsed
                : ProxyOrigin.Manual;
    }
}
