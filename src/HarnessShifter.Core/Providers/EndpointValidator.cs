using System.Diagnostics.CodeAnalysis;

namespace HarnessShifter.Core.Providers;

/// <summary>
/// The single ingestion gate for endpoint URLs. An endpoint ends up in a
/// harness child process's environment (and in the model-catalogue HTTP
/// client), so parsing it as an arbitrary absolute URI is not enough:
/// <c>file:</c>, <c>ftp:</c>, credentials embedded in the authority, and
/// over-long values must never reach those sinks.
/// <para>
/// The accepted set is https with any host, plus http only for an explicitly
/// local endpoint: <c>localhost</c>, a <c>.localhost</c> name, or an IP
/// address literal (loopback, LAN, or otherwise). The gate refuses
/// credentials in the authority and caps the emitted URL at
/// <see cref="MaxLength"/> characters, including stored URIs that never
/// went through <see cref="TryParse"/>.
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

        // Cap what the emission writes. A stored Uri never passes through
        // TryParse's raw-value check, and Uri.ToString() can be longer than
        // the text the Uri was built from.
        if (uri.ToString().Length > MaxLength)
        {
            return false;
        }

        // http is for local endpoints only - a loopback host name or any IP
        // address literal, which covers local/LAN development servers.
        bool ipLiteral = uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6;
        if (http && !ipLiteral && !IsLocalHostName(uri))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Failure text shared by the CLI validators, the resolution failures,
    /// and the wizard, so every entry point describes the same accepted set
    /// and the refusal never contradicts a URL that looks absolute. The
    /// message truncates the offending value and never echoes it whole.
    /// </summary>
    public static string ErrorMessage(string? value) =>
        $"Invalid endpoint '{Display(value)}': use an https:// URL with a host name or IP address, " +
        "or an http:// URL only for localhost or an IP address. Credentials embedded in the URL are " +
        $"not allowed; the URL must be at most {MaxLength} characters.";

    private static bool IsLocalHostName(Uri uri)
    {
        string host = uri.Host;
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }

    private static string Display(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        string redacted = RedactUserInfo(value);
        return redacted.Length <= 80 ? redacted : string.Concat(redacted.AsSpan(0, 80), "...");
    }

    private static string RedactUserInfo(string value)
    {
        int schemeEnd = value.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd >= 0)
        {
            // User-info can sit before the scheme in a malformed value such
            // as "user:secret@https://example.com". Redact it before looking
            // at the authority, or it survives just because that authority
            // has no user-info of its own.
            int prefixAt = value.AsSpan(0, schemeEnd).LastIndexOf('@');
            if (prefixAt >= 0)
            {
                value = string.Concat("<redacted>@".AsSpan(), value.AsSpan(prefixAt + 1));
                schemeEnd = value.IndexOf("://", StringComparison.Ordinal);
            }
        }

        // A malformed or schemeless value has no locatable authority. Treat
        // the whole text as one so user-info before the last '@' is still
        // hidden rather than echoed verbatim in a refusal message.
        int authorityStart = schemeEnd < 0 ? 0 : schemeEnd + 3;
        int authorityEnd = value.Length;
        if (schemeEnd >= 0)
        {
            int end = value.IndexOfAny(['/', '?', '#'], authorityStart);
            // A delimiter immediately after "://" leaves the authority empty;
            // fall back to the whole value so its user-info is redacted too.
            if (end > authorityStart)
            {
                authorityEnd = end;
            }
        }

        ReadOnlySpan<char> authority = value.AsSpan(authorityStart, authorityEnd - authorityStart);
        int at = authority.LastIndexOf('@');
        if (at < 0)
        {
            return value;
        }

        return string.Concat(
            value.AsSpan(0, authorityStart),
            "<redacted>@",
            value.AsSpan(authorityStart + at + 1));
    }
}
