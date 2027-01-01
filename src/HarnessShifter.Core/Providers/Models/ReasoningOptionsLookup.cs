using ModelsDotDevSharp;

namespace HarnessShifter.Core.Providers.Models;

/// <summary>
/// The one place that turns a resolved model id into the effort values the
/// models.dev catalog advertises for it. The wizard's level prompt and the
/// launch-side validator both read through this component and the process's
/// single <see cref="CatalogCache"/>, so one fetch per process serves both and
/// they see the same catalog.
///
/// <see cref="Get"/> is pure and reads the catalog the caller already
/// resolved. <see cref="GetFromAuthoritativeCatalogAsync"/> goes through
/// <see cref="CatalogCache.GetCatalogAsync"/>, which serves a fresh snapshot
/// or makes the single bounded fetch, and carries that result's
/// <c>DegradedWarning</c> so a caller can report a failed fetch. Neither owns
/// a second cache or a level vocabulary of its own.
/// </summary>
public sealed class ReasoningOptionsLookup
{
    private readonly CatalogCache _catalogCache;

    public ReasoningOptionsLookup(CatalogCache catalogCache)
    {
        _catalogCache = catalogCache;
    }

    /// <summary>
    /// Reads the effort values for <paramref name="modelId"/> through the
    /// cache's one authoritative read. A fresh snapshot is served as it
    /// stands; a stale or missing one triggers the single bounded fetch and
    /// saves the result, so a wizard run refreshes the cache for later
    /// launches. The launch flow reads the same catalog from the same cache,
    /// so the level the wizard offers is the level the launch checks. A failed
    /// fetch means no data, which is the caller's free-text path, and the
    /// result's <c>DegradedWarning</c> carries the failure for the caller to
    /// report.
    /// </summary>
    public async Task<ReasoningOptionsResult> GetFromAuthoritativeCatalogAsync(
        string modelId,
        CancellationToken cancellationToken = default)
    {
        CatalogCacheResult result = await _catalogCache
            .GetCatalogAsync(cancellationToken).ConfigureAwait(false);

        return new ReasoningOptionsResult(
            Get(modelId, result.Catalog),
            result.DegradedWarning,
            result.Catalog);
    }

    /// <summary>
    /// Resolves <paramref name="modelId"/> against an already-read catalog.
    /// A qualified <c>provider/model</c> id is matched within that provider;
    /// a bare id is matched against every provider that lists it. When a
    /// slash-bearing id matches no model in its named provider, the complete
    /// id is retried across all providers so an aggregator that mirrors the
    /// full id as a model id still resolves. Both the catalog's model ids and
    /// its canonical ids are accepted.
    /// </summary>
    public ModelEffortValues Get(string modelId, AICatalog? catalog)
    {
        if (catalog is null || string.IsNullOrWhiteSpace(modelId))
        {
            return NoData();
        }

        List<AIModelInfo> matched = [.. MatchingModels(modelId, catalog)];
        if (matched.Count == 0 && modelId.IndexOf('/') > 0)
        {
            matched = [.. MatchingModelsByFullId(modelId, catalog)];
        }

        HashSet<string> values = new(StringComparer.Ordinal);
        bool hasData = false;

        foreach (AIModelInfo model in matched)
        {
            hasData |= ReadEffortValues(model, values);
        }

        return new ModelEffortValues(hasData, values.ToArray());
    }

    /// <summary>
    /// The models in <paramref name="catalog"/> that <paramref name="modelId"/>
    /// names. A qualified reference limits the search to its provider; a
    /// bare one can match several providers, whose values are then pooled.
    /// </summary>
    private static IEnumerable<AIModelInfo> MatchingModels(string modelId, AICatalog catalog)
    {
        int separator = modelId.IndexOf('/');
        string? providerId = separator > 0 ? modelId[..separator] : null;
        string bareId = separator > 0 ? modelId[(separator + 1)..] : modelId;

        foreach ((string listedProviderId, AIProviderInfo provider) in catalog.Providers)
        {
            if (providerId is not null &&
                !string.Equals(listedProviderId, providerId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (provider.Models is null)
            {
                continue;
            }

            foreach (AIModelInfo model in provider.Models)
            {
                if (Matches(model, modelId, bareId))
                {
                    yield return model;
                }
            }
        }
    }

    /// <summary>
    /// The models in any provider whose id or canonical id equals the complete
    /// slash-bearing reference. This is the fallback for a reference whose
    /// first segment names no matching model under that provider.
    /// </summary>
    private static IEnumerable<AIModelInfo> MatchingModelsByFullId(
        string modelId, AICatalog catalog)
    {
        foreach ((_, AIProviderInfo provider) in catalog.Providers)
        {
            if (provider.Models is null)
            {
                continue;
            }

            foreach (AIModelInfo model in provider.Models)
            {
                if (string.Equals(model.Id, modelId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(model.CanonicalModelId, modelId, StringComparison.OrdinalIgnoreCase))
                {
                    yield return model;
                }
            }
        }
    }

    /// <summary>
    /// Adds a model's effort values to <paramref name="values"/> and reports
    /// whether it carried an effort entry. Non-effort reasoning options are
    /// not level vocabularies and contribute nothing.
    /// </summary>
    private static bool ReadEffortValues(AIModelInfo model, HashSet<string> values)
    {
        if (model.ReasoningOptions is null)
        {
            return false;
        }

        bool hasData = false;

        foreach (AIModelReasoningOption option in model.ReasoningOptions)
        {
            if (option.Type != AIModelReasoningOptionType.Effort)
            {
                continue;
            }

            hasData = true;

            if (option.Values is null)
            {
                continue;
            }

            foreach (string value in option.Values)
            {
                if (!string.IsNullOrEmpty(value))
                {
                    values.Add(value);
                }
            }
        }

        return hasData;
    }

    /// <summary>
    /// Matches either the catalog's model id or its canonical id. The full
    /// reference is checked as well so an aggregator that mirrors a
    /// qualified id as a model id of its own still resolves; the bare id
    /// comparison covers the normal provider/model shape.
    /// </summary>
    private static bool Matches(AIModelInfo model, string modelId, string bareId) =>
        string.Equals(model.Id, modelId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(model.Id, bareId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(model.CanonicalModelId, modelId, StringComparison.OrdinalIgnoreCase);

    private static ModelEffortValues NoData() =>
        new(false, Array.Empty<string>());
}
