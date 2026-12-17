using System.Net;
using HarnessShifter.Protocols;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.SessionProxy;

/// <summary>
/// The proxy process's private command line contract. Every value that
/// describes a real endpoint is supplied here, while the registry file and
/// the session service address come from the platform config directory.
/// </summary>
/// <param name="TargetEndpoint">Normalized real endpoint that receives forwarded requests.</param>
/// <param name="Protocol">Canonical protocol name from the shared parser.</param>
/// <param name="HeaderName">Validated session header name.</param>
/// <param name="Origin">Who started the proxy.</param>
/// <param name="Urls">Loopback-only addresses the host binds.</param>
internal sealed record ProxyArguments(
    string TargetEndpoint,
    string Protocol,
    string HeaderName,
    ProxyOrigin Origin,
    IReadOnlyList<string> Urls)
{
    private const string EndpointOption = "--endpoint";
    private const string ProtocolOption = "--protocol";
    private const string HeaderOption = "--header";
    private const string OriginOption = "--origin";
    private const string UrlsOption = "--urls";

    /// <summary>Port from the first bind address, used in the registry entry.</summary>
    public int Port => new Uri(Urls[0], UriKind.Absolute).Port;

    /// <summary>
    /// Parses and validates the five options. Missing required options, unknown
    /// options, repeated options, and malformed values throw an argument
    /// exception. A non-loopback bind throws an invalid operation exception.
    /// </summary>
    public static ProxyArguments Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        Dictionary<string, string> options = new(StringComparer.Ordinal);
        for (int index = 0; index < args.Length; index++)
        {
            string option = args[index];
            if (!IsKnownOption(option))
            {
                throw Invalid($"Unknown option '{option}'.");
            }

            if (index + 1 == args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
            {
                throw Invalid($"Option '{option}' needs a value.");
            }

            if (!options.TryAdd(option, args[++index]))
            {
                throw Invalid($"Option '{option}' was supplied more than once.");
            }
        }

        string endpoint = ReadEndpoint(options);
        string protocol = ReadProtocol(options);
        string headerName = ReadHeader(options);
        ProxyOrigin origin = ReadOrigin(options);
        string[] urls = ReadUrls(options);
        return new ProxyArguments(endpoint, protocol, headerName, origin, urls);
    }

    private static bool IsKnownOption(string value) =>
        value is EndpointOption or ProtocolOption or HeaderOption or OriginOption or UrlsOption;

    private static string ReadEndpoint(Dictionary<string, string> options)
    {
        string value = Require(options, EndpointOption);

        // A query is part of the real endpoint (a gateway's api-version, for
        // instance) and is preserved through forwarding. Credentials and
        // fragments stay forbidden: the former must live in the credential
        // store, the latter is never sent on the wire.
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? parsed)
            || (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            || string.IsNullOrEmpty(parsed.Host)
            || !string.IsNullOrEmpty(parsed.UserInfo)
            || !string.IsNullOrEmpty(parsed.Fragment)
            || value.IndexOf('#') >= 0)
        {
            throw Invalid(
                $"'{EndpointOption}' must be an absolute HTTP or HTTPS URL without credentials or a fragment.");
        }

        return value;
    }

    private static string ReadProtocol(Dictionary<string, string> options)
    {
        string value = Require(options, ProtocolOption);
        ProtocolKind? kind = ProtocolParser.TryParse(value);
        if (kind is null)
        {
            throw Invalid($"'{ProtocolOption}' must be one of {string.Join(", ", ProtocolParser.Names)}.");
        }

        return ProtocolParser.Name(kind.Value);
    }

    private static string ReadHeader(Dictionary<string, string> options)
    {
        string value = Require(options, HeaderOption);
        if (!SessionHeaderValidator.IsValid(value))
        {
            throw Invalid($"'{HeaderOption}' must be an RFC 9110 token.");
        }

        return value;
    }

    private static ProxyOrigin ReadOrigin(Dictionary<string, string> options)
    {
        if (!options.TryGetValue(OriginOption, out string? value))
        {
            return ProxyOrigin.Manual;
        }

        if (string.Equals(value, "launcher", StringComparison.OrdinalIgnoreCase))
        {
            return ProxyOrigin.Launcher;
        }

        if (string.Equals(value, "manual", StringComparison.OrdinalIgnoreCase))
        {
            return ProxyOrigin.Manual;
        }

        throw Invalid($"'{OriginOption}' must be launcher or manual.");
    }

    private static string[] ReadUrls(Dictionary<string, string> options)
    {
        string value = Require(options, UrlsOption);
        string[] parts = value.Split(
            [';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            throw Invalid($"'{UrlsOption}' needs at least one loopback address.");
        }

        string[] urls = new string[parts.Length];
        for (int index = 0; index < parts.Length; index++)
        {
            urls[index] = NormalizeLoopbackUrl(parts[index]);
        }

        return urls;
    }

    private static string NormalizeLoopbackUrl(string text)
    {
        string candidate = text.Contains("://", StringComparison.Ordinal) ? text : "http://" + text;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? parsed)
            || !string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(parsed.UserInfo)
            || !string.IsNullOrEmpty(parsed.Query)
            || !string.IsNullOrEmpty(parsed.Fragment)
            || candidate.IndexOf('?') >= 0
            || candidate.IndexOf('#') >= 0)
        {
            throw NotLoopback();
        }

        if (string.Equals(parsed.Host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            UriBuilder normalized = new(parsed) { Host = "127.0.0.1" };
            return normalized.Uri.ToString();
        }

        string host = parsed.Host.Trim('[', ']');
        if (!IPAddress.TryParse(host, out IPAddress? address) || !IPAddress.IsLoopback(address))
        {
            throw NotLoopback();
        }

        return parsed.ToString();
    }

    private static string Require(Dictionary<string, string> options, string option) =>
        options.TryGetValue(option, out string? value) ? value : throw Invalid($"Missing '{option}'.");

    private static ValidationException Invalid(string message) => new(message);

    private static InvalidOperationException NotLoopback() =>
        new("The session proxy binds to loopback only. The configured URLs are not loopback addresses.");

    /// <summary>A bad private command line value, reported to the process stderr.</summary>
    internal sealed class ValidationException(string message) : Exception(message);
}
