using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace HarnessShifter.Core.Providers;

/// <summary>
/// The single ingestion gate for endpoint URLs. An endpoint ends up in a
/// harness child process's environment (and in the model-catalogue HTTP
/// client), so parsing it as an arbitrary absolute URI is not enough:
/// <c>file:</c>, <c>ftp:</c>, credentials embedded in the authority, and
/// non-loopback IP literals must never reach those sinks.
/// <para>
/// The accepted set is https with a DNS host, plus http only for a loopback
/// host (an explicitly configured local development endpoint). Loopback IP
/// literals are allowed; every other IP literal is refused so a config file
/// cannot aim the launcher at link-local or private-network hosts.
/// </para>
/// </summary>
public static class EndpointValidator
{
    public const int MaxLength = 2048;

    public static bool TryParse(string? value, [NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxLength)
        {
            return false;
        }

        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? parsed) || parsed is null)
        {
            return false;
        }

        if (!IsAllowed(parsed))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    public static bool IsAllowed(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.UserInfo.Length > 0 || string.IsNullOrEmpty(uri.Host))
        {
            return false;
        }

        bool https = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        bool http = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        if (!https && !http)
        {
            return false;
        }

        bool loopback = IsLoopback(uri);
        if (http && !loopback)
        {
            return false;
        }

        return loopback || uri.HostNameType is not (UriHostNameType.IPv4 or UriHostNameType.IPv6);
    }

    /// <summary>
    /// Failure text shared by the CLI validators and the resolution failures,
    /// so every entry point describes the same accepted set. The offending
    /// value is truncated and never echoed whole.
    /// </summary>
    public static string ErrorMessage(string? value) =>
        $"Invalid endpoint '{Display(value)}': use an https:// URL with a host name, or http:// only " +
        $"for a loopback host (localhost, 127.0.0.1, ::1). Credentials in the URL and non-loopback " +
        $"IP addresses are not allowed; the URL must be at most {MaxLength} characters.";

    private static bool IsLoopback(Uri uri)
    {
        string host = uri.Host.Trim('[', ']');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(host, out IPAddress? address) && IPAddress.IsLoopback(address);
    }

    private static string Display(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= 80 ? value : string.Concat(value.AsSpan(0, 80), "...");
    }
}
