namespace HarnessShifter.Core.Providers;

/// <summary>
/// OpenCode Console serves its APIs under a path on top of the service root
/// (<c>/openai/v1</c> for the OpenAI wire formats, <c>/anthropic</c> for the
/// Messages API). A saved provider can legitimately point at the service
/// root - for example <c>https://opencode.ai/inference/go</c> - but a harness
/// that appends its own wire path onto that base would request a path the
/// gateway does not have. This is the adapter-side fix for that specific
/// root shape; every other endpoint is passed through untouched.
/// </summary>
internal static class OpenCodeInference
{
    public static string NormalizeBaseUrl(string baseUrl, ProtocolKind protocol)
    {
        Uri uri = new(baseUrl);
        if (!uri.Host.Equals("opencode.ai", StringComparison.OrdinalIgnoreCase))
        {
            return baseUrl;
        }

        string path = uri.AbsolutePath;
        bool isServiceRoot = path.Equals("/inference", StringComparison.OrdinalIgnoreCase)
                             || path.Equals("/inference/go", StringComparison.OrdinalIgnoreCase);
        if (!isServiceRoot)
        {
            return baseUrl;
        }

        string apiPrefix = protocol == ProtocolKind.Anthropic ? "/anthropic" : "/openai/v1";

        // Insert the prefix in the path, leaving a query or fragment intact:
        // those belong to the full URL, not to the API path we are adding.
        int suffixStart = baseUrl.IndexOfAny(['?', '#']);
        string head = suffixStart < 0 ? baseUrl : baseUrl[..suffixStart];
        string tail = suffixStart < 0 ? string.Empty : baseUrl[suffixStart..];

        return head + apiPrefix + tail;
    }

    /// <summary>
    /// OpenCode CLI's runtime joins its own request path onto
    /// <c>settings.baseURL</c>: <c>/messages</c> for the Anthropic package,
    /// and the wire path (<c>/chat/completions</c> or <c>/responses</c>) for
    /// the OpenAI packages. Its Anthropic package therefore needs a base
    /// that already ends in <c>/v1</c>, unlike Claude Code's. A saved
    /// opencode.ai service root is expanded to the matching API prefix here
    /// so it does not request a path the gateway does not have. Every other
    /// endpoint passes through, except a trailing <c>/messages</c> on the
    /// Anthropic path, which the runtime appends itself.
    /// </summary>
    public static string NormalizeForOpenCode(string baseUrl, ProtocolKind protocol)
    {
        Uri uri = new(baseUrl, UriKind.Absolute);
        string normalized = protocol == ProtocolKind.Anthropic
            ? EndpointText.TrimTrailingMessagesSegment(uri)
            : EndpointText.TrimTrailingPathSlash(uri);

        Uri normalizedUri = new(normalized, UriKind.Absolute);
        if (!normalizedUri.Host.Equals("opencode.ai", StringComparison.OrdinalIgnoreCase))
        {
            return normalized;
        }

        string path = normalizedUri.AbsolutePath;
        bool isServiceRoot = path.Equals("/inference", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/inference/go", StringComparison.OrdinalIgnoreCase);
        if (!isServiceRoot)
        {
            return normalized;
        }

        // The OpenAI packages sit at /openai/v1; the Anthropic package appends
        // only /messages, so its base has to carry the versioned prefix.
        string apiPrefix = protocol == ProtocolKind.Anthropic
            ? "/anthropic/v1"
            : "/openai/v1";

        // Insert the prefix in the path, leaving a query or fragment intact.
        int suffixStart = normalized.IndexOfAny(['?', '#']);
        string head = suffixStart < 0 ? normalized : normalized[..suffixStart];
        string tail = suffixStart < 0 ? string.Empty : normalized[suffixStart..];

        return head + apiPrefix + tail;
    }
}
