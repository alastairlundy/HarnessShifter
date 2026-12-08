using ModelsDotDevSharp;

namespace HarnessShifter.Core.Providers.Models;

/// <summary>
/// The authoritative effort-values read: the resolved values, the cache's
/// <c>DegradedWarning</c> when the fetch failed, and the catalog the values
/// came from. The warning is carried rather than printed so the caller
/// reports it in its own voice; the catalog is carried so a caller can ask
/// attribution questions (the wizard's pinned-level offering) without a
/// second read of the same cache.
/// </summary>
public sealed record ReasoningOptionsResult(
    ModelEffortValues Values,
    string? DegradedWarning,
    AICatalog? Catalog);
