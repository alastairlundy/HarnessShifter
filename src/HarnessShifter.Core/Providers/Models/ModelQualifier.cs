using ModelsDotDevSharp;

namespace HarnessShifter.Core.Providers.Models;

/// <summary>
/// Translates a model reference into a <see cref="ModelQualification"/>
/// against the models.dev catalog at the launch handoff. The catalog is
/// the single translation authority for model names: every launched
/// model goes through this resolver - the flag value, a model drawn from
/// the saved provider's pre-configured list, and the provider default
/// alike - so the saved list stays convenience and defaulting rather
/// than a parallel naming authority.
///
/// The match spectrum: a bare name with exactly one catalog match
/// auto-qualifies, a name listed by several harness-side providers comes
/// back <see cref="ModelQualification.Ambiguous"/> for the picker or the
/// refusal to consume, and a name the catalog does not list passes
/// through with a warning that says so. A slash-bearing reference whose
/// first segment names a harness-side provider is in the harness's own
/// namespace and passes through verbatim; one that names no provider
/// but matches catalog model IDs gets the bare name's count logic,
/// because model IDs themselves contain slashes and several providers
/// can list the same one.
/// </summary>
public sealed class ModelQualifier
{
    /// <summary>
    /// Qualify <paramref name="modelReference"/> against
    /// <paramref name="catalog"/>. A null catalog is the degraded launch
    /// (cold cache or failed fetch): with no authority to translate
    /// against, the bare name passes through carrying
    /// <see cref="CatalogCache.DegradedWarning"/> rather than a
    /// zero-match claim the caller could not actually make.
    /// </summary>
    public ModelQualification Qualify(string modelReference, AICatalog? catalog)
    {
        if (IsAlreadyQualified(modelReference))
        {
            return QualifySlashReference(modelReference, catalog);
        }

        if (catalog is null)
        {
            return new ModelQualification.Unqualified(modelReference, CatalogCache.DegradedWarning);
        }

        List<string> candidates = MatchCandidates(modelReference, catalog);

        if (candidates.Count == 0)
        {
            return new ModelQualification.Unqualified(modelReference, ZeroMatchWarning(modelReference));
        }

        if (candidates.Count == 1)
        {
            return new ModelQualification.Qualified(candidates[0]);
        }

        return new ModelQualification.Ambiguous(candidates);
    }

    /// <summary>
    /// A slash-bearing reference, under three rules. Provider-scoped
    /// wins: the first segment names a harness-side provider, so the
    /// harness resolves it in its own namespace and it passes through
    /// verbatim - even when the full string also matches catalog model
    /// IDs, which is what keeps a mirrored reference like
    /// <c>openai/gpt-4o</c> from being refused as ambiguous just because
    /// aggregators list that string as a model ID of their own. With no
    /// catalog there is no authority to consult, so it passes through
    /// rather than claiming a degraded or zero-match result. Otherwise a
    /// reference that matches catalog model IDs gets the bare name's
    /// count logic: one match qualifies to the catalog's canonical
    /// <c>provider/model</c> form, several come back
    /// <see cref="ModelQualification.Ambiguous"/>, and no match passes
    /// through untouched - a namespaced reference the catalog does not
    /// know stays the harness's business.
    /// </summary>
    private static ModelQualification QualifySlashReference(string reference, AICatalog? catalog)
    {
        if (catalog is null)
        {
            return new ModelQualification.Qualified(reference);
        }

        if (IsProviderScoped(reference, catalog))
        {
            return new ModelQualification.Qualified(reference);
        }

        List<string> candidates = MatchCandidates(reference, catalog);

        if (candidates.Count == 0)
        {
            return new ModelQualification.Qualified(reference);
        }

        if (candidates.Count == 1)
        {
            return new ModelQualification.Qualified(candidates[0]);
        }

        return new ModelQualification.Ambiguous(candidates);
    }

    /// <summary>
    /// True for a reference carrying a slash, the shape that selects the
    /// slash branch of <see cref="Qualify"/>. Provider membership is a
    /// separate question: this is only the shape.
    /// </summary>
    private static bool IsAlreadyQualified(string modelReference) =>
        modelReference.Contains('/');

    /// <summary>
    /// True when the reference's first segment names a harness-side
    /// provider in <paramref name="catalog"/> - the harness resolves such
    /// a reference in that provider's own namespace. Membership is
    /// case-insensitive to match the resolver's spelling rules; the model
    /// part is deliberately not checked, because the harness's own
    /// catalog, not this snapshot, has the final say on what that
    /// provider offers.
    /// </summary>
    private static bool IsProviderScoped(string reference, AICatalog catalog)
    {
        int separator = reference.IndexOf('/');
        if (separator <= 0)
        {
            return false;
        }

        string providerId = reference[..separator];
        return catalog.Providers.Keys.Any(key =>
            string.Equals(key, providerId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Every harness-side provider that lists the bare name, as
    /// <c>provider/model</c> references in a deterministic ordinal order.
    /// Matching ignores case so a hand-typed name still qualifies, and the
    /// candidate reports the catalog's own identifiers rather than the
    /// caller's spelling, so the reference handed to the harness is the
    /// canonical one.
    /// </summary>
    private static List<string> MatchCandidates(string bareName, AICatalog catalog)
    {
        List<string> candidates = [];

        foreach ((string providerId, AIProviderInfo provider) in catalog.Providers)
        {
            AIModelInfo? match = provider.Models.FirstOrDefault(model =>
                string.Equals(model.Id, bareName, StringComparison.OrdinalIgnoreCase));

            if (match is not null)
            {
                candidates.Add($"{providerId}/{match.Id}");
            }
        }

        candidates.Sort(StringComparer.Ordinal);
        return candidates;
    }

    /// <summary>
    /// The zero-match warning: it points at the catalog as the
    /// limitation - this is a thing the launcher's authority could not do
    /// - and carries the local-model caveat, because a model run outside
    /// models.dev is absent from the catalog by construction rather than
    /// misnamed.
    /// </summary>
    private static string ZeroMatchWarning(string bareName) =>
        $"model '{bareName}' is not in the models.dev catalog, so it passes through unqualified. " +
        "The catalog is the limitation: local models do not appear in the catalog.";
}
