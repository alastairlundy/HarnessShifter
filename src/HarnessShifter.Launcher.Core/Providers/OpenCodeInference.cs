namespace HarnessShifter.Launcher.Core.Providers;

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
}
