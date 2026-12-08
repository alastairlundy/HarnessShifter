using HarnessShifter.Core.Providers;

namespace HarnessShifter.Core.Adapters.Helpers;

/// <summary>
/// The one consumption rule for the shared protocol emission: the
/// base-url variable always lands, each extra variable lands with its
/// planned value - or with the launch-scoped key filling its empty slot -
/// and empty slots stay unemitted.
/// Harnesses that rename the base-url or key variable (Copilot's
/// provider block, Claude Code's auth-token rename, Codex's env_key) map
/// the emission's values themselves instead of calling this.
/// </summary>
public static class EmissionMerge
{
    /// <summary>
    /// The adapter-side opt-in for harnesses that append <c>/responses</c>
    /// to the base URL themselves: Codex joins the provider-relative path
    /// (<c>wire_api = "responses"</c>) onto <c>base_url</c>, and the
    /// OpenAI-family SDKs behind the opencode engine (OpenCode CLI and
    /// desktop, Kilo) and Pi post to <c>{baseURL}/responses</c>. An endpoint
    /// that already ends in the segment would be doubled, so the single
    /// trailing occurrence is dropped from the emission's base URL here -
    /// adapter-owned because it encodes those harnesses' URL behaviour, and
    /// never in the shared planner. Copilot also joins a wire path onto its
    /// base URL, but has to trim the full set of wire paths, so it uses
    /// <c>EndpointText.TrimTrailingWirePathSuffix</c> instead of this
    /// Responses-only helper.
    /// </summary>
    public static ProtocolEmission DropResponsesSegment(ProtocolEmission emission)
    {
        if (emission.Protocol != ProtocolKind.OpenAiResponses)
        {
            return emission;
        }

        // The emission's value is already the planner's slash-trimmed
        // endpoint; the same Uri-based normalisation re-applied to it is
        // idempotent and only ever removes the segment.
        return emission with
        {
            BaseUrlValue = EndpointText.TrimTrailingResponsesSuffix(new Uri(emission.BaseUrlValue)),
        };
    }
    /// <summary>
    /// Adapter-side opt-in for harnesses that append <c>/v1/messages</c> to
    /// the base URL themselves (Claude Code). A supplied base ending in
    /// <c>/v1/messages</c> or <c>/v1</c> already contains that path, so the
    /// duplicate is removed. The check is gated by protocol. Every other
    /// protocol keeps its configured endpoint.
    /// </summary>
    public static ProtocolEmission DropAnthropicAppendedPath(ProtocolEmission emission)
    {
        if (emission.Protocol != ProtocolKind.Anthropic)
        {
            return emission;
        }

        return emission with
        {
            BaseUrlValue = EndpointText.TrimAnthropicAppendedPath(emission.BaseUrlValue),
        };
    }

    /// <summary>
    /// Merges <paramref name="emission"/> into
    /// <paramref name="environmentVariables"/>: the base-url variable plus
    /// every extra the planner filled, with <paramref name="apiKey"/>
    /// supplying the value of the protocol's empty key slot (skipped when
    /// the launch carries no key).
    /// </summary>
    /// <remarks>
    /// The value type is <c>string?</c> because that is the process
    /// environment's type - the same contract as
    /// <c>ProcessStartInfo.Environment</c>, where a null value removes a
    /// variable. Nothing here ever writes one: the launcher only ever adds
    /// variables to a child's environment.
    /// </remarks>
    public static void MergeInto(
        IDictionary<string, string?> environmentVariables,
        ProtocolEmission emission,
        string? apiKey)
    {
        environmentVariables[emission.BaseUrlVariable] = emission.BaseUrlValue;

        foreach ((string name, string value) in emission.ExtraVariables)
        {
            string effective = value.Length > 0 ? value : apiKey ?? string.Empty;
            if (effective.Length > 0)
            {
                environmentVariables[name] = effective;
            }
        }
    }
}
