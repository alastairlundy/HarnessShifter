namespace HarnessShifter.Launcher.Core.Providers;

/// <summary>
/// Shared endpoint-URL text handling for the paths that hand a base URL to a
/// harness or echo it back to the user (the emission planner and the
/// wizard's endpoint steps). Pure and stateless. <see cref="TrimTrailingPathSlash"/>
/// is the unconditional normalisation; <see cref="TrimTrailingResponsesSegment"/>
/// and <see cref="TrimTrailingWirePathSuffix"/> are opt-in tools for the
/// adapters whose harness appends those segments itself - the planner never
/// applies them.
/// </summary>
internal static class EndpointText
{
    // Copilot joins its wire path onto COPILOT_PROVIDER_BASE_URL: /chat/completions
    // for "completions", /responses for "responses", and /messages for the
    // Anthropic Messages API. Longest first so /chat/completions wins over
    // its own /completions tail.
    private static readonly string[] WirePathSegments =
    [
        "/chat/completions",
        "/responses",
        "/messages",
    ];

    /// <summary>
    /// Drops a trailing slash from the base URI's PATH only, leaving any
    /// query or fragment intact: trimming the whole string would corrupt a
    /// query that ends in <c>/</c> (<c>https://host/v1?next=/</c> became
    /// <c>https://host/v1?next=</c>). Common cases keep their contract:
    /// <c>https://host/v1/</c> becomes <c>https://host/v1</c>, and a bare
    /// origin <c>https://host/</c> becomes <c>https://host</c>.
    /// </summary>
    public static string TrimTrailingPathSlash(Uri baseUri)
    {
        string text = baseUri.ToString();

        // The first '?' or '#' starts the query/fragment suffix; everything
        // before it is scheme + authority + path and is the only part a
        // trailing slash may be trimmed from.
        int suffixStart = text.IndexOfAny(['?', '#']);
        if (suffixStart < 0)
        {
            return text.TrimEnd('/');
        }

        return text[..suffixStart].TrimEnd('/') + text[suffixStart..];
    }

    /// <summary>
    /// Like <see cref="TrimTrailingPathSlash"/> but also drops a single
    /// trailing <c>/responses</c> segment, so a base URL that already names
    /// the Responses endpoint is not doubled by harnesses that append it
    /// themselves. Query and fragment stay unchanged.
    /// </summary>
    public static string TrimTrailingResponsesSuffix(Uri baseUri)
    {
        string text = TrimTrailingPathSlash(baseUri);

        int suffixStart = text.IndexOfAny(['?', '#']);
        string pathPart = suffixStart < 0 ? text : text[..suffixStart];
        string tail = suffixStart < 0 ? string.Empty : text[suffixStart..];

        const string segment = "/responses";
        if (pathPart.EndsWith(segment, StringComparison.OrdinalIgnoreCase))
        {
            pathPart = pathPart[..^segment.Length];
        }

        return pathPart + tail;
    }

    /// <summary>
    /// Removes a trailing <c>/v1/messages</c> or <c>/v1</c> from a base URL,
    /// repeating while either suffix remains. Claude Code appends
    /// <c>/v1/messages</c> to <c>ANTHROPIC_BASE_URL</c>, so those suffixes in
    /// a supplied base are duplicates. Query and fragment stay unchanged.
    /// The method leaves a path ending in <c>/messages</c> without <c>/v1</c>
    /// alone. The base cannot be inferred from that text.
    /// </summary>
    public static string TrimAnthropicAppendedPath(string text)
    {
        int suffixStart = text.IndexOfAny(['?', '#']);
        string pathPart = suffixStart < 0 ? text : text[..suffixStart];
        string tail = suffixStart < 0 ? string.Empty : text[suffixStart..];
        string path = pathPart.TrimEnd('/');

        while (true)
        {
            const string messagesSuffix = "/v1/messages";
            const string versionSuffix = "/v1";
            if (path.EndsWith(messagesSuffix, StringComparison.OrdinalIgnoreCase))
            {
                path = path[..^messagesSuffix.Length];
            }
            else if (path.EndsWith(versionSuffix, StringComparison.OrdinalIgnoreCase))
            {
                path = path[..^versionSuffix.Length];
            }
            else
            {
                return path + tail;
            }
        }
    }

    /// <summary>
    /// True when a base URL's path ends in a segment an Anthropic harness
    /// appends itself: <c>/v1</c>, <c>/v1/messages</c>, or <c>/messages</c>.
    /// Callers check this after <see cref="TrimAnthropicAppendedPath"/> when
    /// the adapter can remove duplicates, so the remaining match is a path
    /// it cannot infer. Query and fragment are ignored. No network call.
    /// </summary>
    public static bool HasAppendedAnthropicPath(Uri baseUri)
    {
        string path = baseUri.AbsolutePath.TrimEnd('/');
        return path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith("/messages", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when a base URL's path still ends in <c>/messages</c>, the one
    /// path Copilot appends for the Anthropic Messages API. A trailing
    /// <c>/v1</c> is legitimate here, unlike <see cref="HasAppendedAnthropicPath"/>:
    /// Copilot appends <c>/messages</c>, not <c>/v1/messages</c>. Query and
    /// fragment are ignored. No network call.
    /// </summary>
    public static bool HasAppendedCopilotMessagesPath(Uri baseUri) =>
        HasAppendedMessagesPath(baseUri);

    /// <summary>
    /// True when a base URL's path ends in <c>/messages</c>, the path
    /// Anthropic runtimes append for harnesses that do not add <c>/v1</c>
    /// themselves (Copilot CLI and OpenCode CLI). Query and fragment are
    /// ignored. No network call.
    /// </summary>
    public static bool HasAppendedMessagesPath(Uri baseUri) =>
        baseUri.AbsolutePath.TrimEnd('/')
            .EndsWith("/messages", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Like <see cref="TrimTrailingPathSlash"/> but also drops a single
    /// trailing wire-path segment - <c>/chat/completions</c>,
    /// <c>/responses</c>, or <c>/messages</c> - so a harness that joins that
    /// path onto a base URL itself does not double it. Query and fragment stay
    /// unchanged. The match is case-insensitive and segment-exact, and it is
    /// made on the URI's path alone: a host such as <c>http://messages</c> is
    /// not a path suffix and keeps its authority. Only one occurrence goes,
    /// so a deliberately doubled user endpoint keeps one.
    /// </summary>
    public static string TrimTrailingWirePathSuffix(Uri baseUri)
    {
        string text = TrimTrailingPathSlash(baseUri);

        int suffixStart = text.IndexOfAny(['?', '#']);
        string pathPart = suffixStart < 0 ? text : text[..suffixStart];
        string tail = suffixStart < 0 ? string.Empty : text[suffixStart..];

        // Match the path, not the whole endpoint string: the latter includes
        // the authority, so "http://messages" would appear to end in
        // "/messages" and lose its scheme and host. Removing the suffix from
        // the end of pathPart leaves that authority untouched.
        string path = baseUri.AbsolutePath.TrimEnd('/');
        foreach (string segment in WirePathSegments)
        {
            if (path.EndsWith(segment, StringComparison.OrdinalIgnoreCase))
            {
                return pathPart[..^segment.Length] + tail;
            }
        }

        return text;
    }

    /// <summary>
    /// Path-only variant of <see cref="TrimTrailingResponsesSuffix"/>: trims a
    /// trailing slash and a single trailing <c>/responses</c> segment from a
    /// path string. Used where the path is handled separately from the rest of
    /// the URI (e.g. model-catalogue requests).
    /// </summary>
    public static string TrimTrailingResponsesSegment(string path)
    {
        string trimmed = path.TrimEnd('/');

        const string segment = "/responses";
        if (trimmed.EndsWith(segment, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^segment.Length];
        }

        return trimmed;
    }

    /// <summary>
    /// Drops a single trailing <c>/messages</c> segment from a base URL's path,
    /// leaving query and fragment intact. OpenCode CLI's Anthropic runtime
    /// appends <c>/messages</c> to <c>settings.baseURL</c> itself (unlike
    /// Claude Code, which appends <c>/v1/messages</c>), so a supplied tail
    /// would be doubled. The match is case-insensitive and made on the URI's
    /// path alone, so an authority such as <c>http://messages</c> is untouched.
    /// </summary>
    public static string TrimTrailingMessagesSegment(Uri baseUri)
    {
        string text = TrimTrailingPathSlash(baseUri);

        int suffixStart = text.IndexOfAny(['?', '#']);
        string pathPart = suffixStart < 0 ? text : text[..suffixStart];
        string tail = suffixStart < 0 ? string.Empty : text[suffixStart..];

        const string segment = "/messages";
        if (baseUri.AbsolutePath.TrimEnd('/').EndsWith(segment, StringComparison.OrdinalIgnoreCase))
        {
            return pathPart[..^segment.Length] + tail;
        }

        return text;
    }
}
