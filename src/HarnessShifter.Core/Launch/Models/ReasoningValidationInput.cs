namespace HarnessShifter.Core.Launch;

/// <summary>
/// Everything the reasoning-level validator needs, and nothing else: the
/// resolved harness identifier, the resolved model id, whether the catalog
/// attributes that model to OpenAI (Codex's harness Max mode and
/// <c>ultra</c>) or to
/// Anthropic (Claude Code's <c>ultracode</c>), whether the catalog actually
/// lists the model (so a missing catalog cannot be read as a negative), the
/// catalog's effort values for it (empty when the catalog carries none), and
/// the requested level. Every caller passes <c>AttributionDetermined</c>
/// explicitly; it has no default, so an omitted value cannot silently turn
/// missing catalog data into a proven negative. The caller resolves the
/// model and reads the catalog once; this record has no catalog or flow
/// dependency of its own, so the rules stay testable with hand-built inputs.
/// </summary>
public sealed record ReasoningValidationInput(
    string HarnessCommandName,
    string ModelId,
    bool AttributedToOpenAI,
    bool AttributedToAnthropic,
    IReadOnlyList<string> CatalogEffortValues,
    string Level,
    bool AttributionDetermined);
