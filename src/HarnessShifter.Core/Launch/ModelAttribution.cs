using ModelsDotDevSharp;

namespace HarnessShifter.Core.Launch;

/// <summary>
/// Which author the catalog attributes a resolved model to, and whether it
/// could tell at all. One pass answers both questions the validator asks
/// (OpenAI for Codex <c>max</c>/<c>ultra</c>, Anthropic for Claude Code
/// <c>ultracode</c>), so the two never come from different reads.
/// Attribution follows the model's author, not the host: a model listed
/// under a hosting provider (Azure OpenAI, Amazon Bedrock) counts when its
/// canonical id names the author, and the provider a reference is qualified
/// with is a routing detail, not an authorship claim. A model the catalog
/// does not know is attributed to nobody and leaves <c>Determined</c> false,
/// so missing catalog data is never a proven negative.
/// </summary>
internal static class ModelAttribution
{
    /// <summary>
    /// Resolves attribution for <paramref name="modelId"/> against
    /// <paramref name="catalog"/>. The reference is matched the way the
    /// effort-values lookup matches it, so one model id resolves to one set
    /// of entries for both questions.
    /// </summary>
    internal static (bool Determined, bool OpenAi, bool Anthropic) Resolve(
        string modelId,
        AICatalog? catalog)
    {
        if (catalog is null || string.IsNullOrWhiteSpace(modelId))
        {
            return (false, false, false);
        }

        int separator = modelId.IndexOf('/');
        string bareId = separator > 0 ? modelId[(separator + 1)..] : modelId;

        bool determined = false;
        bool openAi = false;
        bool anthropic = false;

        foreach ((string providerId, AIProviderInfo provider) in catalog.Providers)
        {
            if (provider.Models is null)
            {
                continue;
            }

            foreach (AIModelInfo model in provider.Models)
            {
                if (!Matches(model, modelId, bareId))
                {
                    continue;
                }

                determined = true;
                openAi |= IsAuthor(providerId, provider.Name, model, "openai");
                anthropic |= IsAuthor(providerId, provider.Name, model, "anthropic");
            }
        }

        return (determined, openAi, anthropic);
    }

    /// <summary>
    /// The catalog's own provider, by id or display name, names the author,
    /// or the entry's canonical id records it as <c>&lt;author&gt;/&lt;model&gt;</c>.
    /// </summary>
    private static bool IsAuthor(
        string providerId,
        string providerName,
        AIModelInfo model,
        string author) =>
        string.Equals(providerId, author, StringComparison.OrdinalIgnoreCase)
        || string.Equals(providerName, author, StringComparison.OrdinalIgnoreCase)
        || (model.CanonicalModelId is { Length: > 0 } canonical
            && canonical.StartsWith(author + "/", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Matches the catalog's model id or its canonical id against the full
    /// reference and against its bare id - the same rules the effort-values
    /// lookup uses, so attribution and effort values never resolve to
    /// different entries.
    /// </summary>
    private static bool Matches(AIModelInfo model, string modelId, string bareId) =>
        string.Equals(model.Id, modelId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(model.Id, bareId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(model.CanonicalModelId, modelId, StringComparison.OrdinalIgnoreCase);
}
