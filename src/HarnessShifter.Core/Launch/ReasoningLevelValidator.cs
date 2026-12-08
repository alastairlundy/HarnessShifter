using ModelsDotDevSharp;

namespace HarnessShifter.Core.Launch;

/// <summary>
/// The single owner of every reasoning-level decision. The launch flow
/// resolves the model and reads the catalog once, then hands this validator
/// only resolved data in <see cref="ReasoningValidationInput"/>; there is no
/// catalog or flow dependency here and no per-harness level vocabulary. What
/// it can prove wrong refuses, the pinned harness special cases are accepted
/// only on an attributed model, and an unconfirmable level warns and
/// proceeds. Codex <c>ultra</c> and Claude Code <c>ultracode</c> are the
/// exceptions: both are client features, so without catalog attribution they
/// stay refused. Codex <c>max</c> is two things at once: the harness's Max
/// mode, an OpenAI-only client feature, and an effort value a model can list
/// for itself - the mode is accepted on an OpenAI-attributed model, and any
/// other model's own listed <c>max</c> is decided by the catalog rule.
/// <see cref="OfferedLevels"/> is the non-deciding read the
/// wizard builds its choices from; this class's <see cref="Validate"/> is
/// still the only thing that can accept or refuse a level.
/// </summary>
/// <remarks>
/// The checks are ordered: an explicitly empty level; the Claude Code
/// <c>ultracode</c> exception with its Anthropic-attribution condition; the
/// Codex client-feature exceptions with their OpenAI-attribution condition
/// (<c>ultra</c> always, <c>max</c> only as the harness's Max mode); the
/// catalog's own effort values; and finally the no-data warning. A
/// <c>max</c> on a model the catalog does not attribute to OpenAI skips the
/// exception and reaches the catalog rule, so a model that lists
/// <c>max</c> among its effort values can use it on Codex, and with no
/// effort data it takes that warning instead. An earlier policy of
/// per-adapter documented vocabularies was superseded: the models.dev
/// catalog is the sole general authority, so an uncataloged model simply
/// arrives here with no effort values and takes the warning path.
/// </remarks>
public sealed class ReasoningLevelValidator
{
    private const string ClaudeCodeCommandName = "claude-code";
    private const string ClaudeCodeAlias = "claude";
    private const string CodexCommandName = "codex";
    private const string Ultracode = "ultracode";
    private const string Max = "max";
    private const string Ultra = "ultra";

    /// <summary>
    /// Returns exactly one outcome for <paramref name="input"/>, in the
    /// pinned check order: the explicit empty level, then the attribution-
    /// gated special cases, then the catalog's own effort values, then the
    /// no-data warning. Level and harness comparisons are case-insensitive
    /// to match the resolver's spelling rules. The instance entry point the
    /// launch flow holds; the decision body itself is the static
    /// <see cref="Decide"/> that <see cref="OfferedLevels"/> consults too.
    /// </summary>
    public ReasoningValidationOutcome Validate(ReasoningValidationInput input) => Decide(input);

    /// <summary>
    /// The decision body behind <see cref="Validate"/>: one outcome per
    /// input, in the pinned check order. Static so the wizard's offered-set
    /// query can run the same rules without holding a validator instance.
    /// </summary>
    private static ReasoningValidationOutcome Decide(ReasoningValidationInput input)
    {
        // A user who passes an empty level made a mistake; a caller with no
        // level at all never reaches this validator.
        if (input.Level.Length == 0)
        {
            return new ReasoningValidationOutcome.Refused(
                EmptyLevelMessage(input.HarnessCommandName));
        }

        ReasoningValidationOutcome? gated = GatedSpecialCase(input);
        if (gated is not null)
        {
            return gated;
        }

        // The general authority: when the catalog lists effort values for
        // this model, a level among them is accepted and one outside them
        // is a contradiction we can prove, so it refuses.
        if (input.CatalogEffortValues.Count > 0)
        {
            return input.CatalogEffortValues.Contains(input.Level, StringComparer.OrdinalIgnoreCase)
                ? new ReasoningValidationOutcome.Accepted()
                : new ReasoningValidationOutcome.Refused(
                    $"Refusing to launch {input.HarnessCommandName}: reasoning level '{input.Level}' " +
                    $"is not among the effort values the models.dev catalog lists for model " +
                    $"'{input.ModelId}': {string.Join(", ", input.CatalogEffortValues)}.");
        }

        // No catalog data means nothing was proven either way: say so and
        // let the launch proceed with the level.
        return new ReasoningValidationOutcome.Warned(
            $"Reasoning level '{input.Level}' may not be supported by model '{input.ModelId}' " +
            "on this harness; the models.dev catalog has no effort values for it. Launching anyway.");
    }

    /// <summary>
    /// The attribution-gated special cases, in check order: Claude Code's
    /// <c>ultracode</c> on an Anthropic-attributed model, then Codex's client
    /// features on an OpenAI-attributed one. Null means neither applies and
    /// the catalog rule decides. <c>ultracode</c> and <c>ultra</c> are
    /// vendor-documented client features rather than catalog-listed effort
    /// values, so a proven wrong attribution refuses and a catalog that
    /// cannot confirm the model refuses too. Codex <c>max</c> is two
    /// things: the harness's Max mode, an OpenAI-only client feature, and
    /// an effort value a model can list for itself. An OpenAI-attributed
    /// model keeps the mode even when the catalog disagrees; every other
    /// model falls through to the catalog rule, which accepts a
    /// model-listed <c>max</c>, refuses when the catalog proves the model
    /// does not expose one, and warns when it carries no effort data.
    /// </summary>
    private static ReasoningValidationOutcome? GatedSpecialCase(ReasoningValidationInput input)
    {
        if (IsLevel(input.Level, Ultracode) && IsClaudeCode(input.HarnessCommandName))
        {
            if (input.AttributedToAnthropic)
            {
                return new ReasoningValidationOutcome.Accepted();
            }

            return new ReasoningValidationOutcome.Refused(
                $"Refusing to launch {input.HarnessCommandName}: reasoning level '{input.Level}' " +
                $"is supported only on Anthropic Claude models, and {AttributionReason(input, "Anthropic")}");
        }

        if (IsCodex(input.HarnessCommandName))
        {
            if (IsLevel(input.Level, Ultra))
            {
                if (input.AttributedToOpenAI)
                {
                    return new ReasoningValidationOutcome.Accepted();
                }

                return new ReasoningValidationOutcome.Refused(
                    $"Refusing to launch {input.HarnessCommandName}: reasoning level '{input.Level}' " +
                    $"is supported only on OpenAI models, and {AttributionReason(input, "OpenAI")}");
            }

            if (IsLevel(input.Level, Max) && input.AttributedToOpenAI)
            {
                return new ReasoningValidationOutcome.Accepted();
            }
        }

        return null;
    }

    /// <summary>
    /// The refusal's trailing clause: a proven negative names the author the
    /// catalog instead gives the model, while a catalog that never listed
    /// the model reports that it could not confirm it.
    /// </summary>
    private static string AttributionReason(ReasoningValidationInput input, string author) =>
        input.AttributionDetermined
            ? $"model '{input.ModelId}' is not attributed to {author} in the models.dev catalog."
            : $"the models.dev catalog could not confirm model '{input.ModelId}'.";

    /// <summary>
    /// The levels <see cref="Validate"/> would accept for this harness and
    /// model, in the order the wizard shows them: the catalog's effort
    /// values filtered through the same decision the launch path makes, so
    /// a value validation refuses is never offered, then the pinned levels
    /// the harness special cases accept (<c>ultracode</c> for Claude Code
    /// on an Anthropic-attributed model, <c>max</c>/<c>ultra</c> for Codex
    /// on an OpenAI-attributed one), which exist only when the catalog
    /// confirms the model. This is a query, not a decision: it never
    /// refuses a level, and <see cref="Validate"/> stays the only thing
    /// that can. The wizard builds its choice lines from it, so the set it
    /// offers cannot drift from the set the launch path accepts.
    /// </summary>
    public static IReadOnlyList<string> OfferedLevels(
        string harnessCommandName,
        string modelId,
        IReadOnlyList<string> catalogEffortValues,
        AICatalog? catalog)
    {
        (bool determined, bool openAi, bool anthropic) =
            ModelAttribution.Resolve(modelId, catalog);

        List<string> offered = [];

        foreach (string value in catalogEffortValues)
        {
            ReasoningValidationOutcome outcome = Decide(new ReasoningValidationInput(
                harnessCommandName, modelId, openAi, anthropic,
                catalogEffortValues, value, determined));

            if (outcome is ReasoningValidationOutcome.Refused ||
                offered.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            offered.Add(value);
        }

        if (!determined)
        {
            return offered;
        }

        foreach (string value in PinnedLevels(harnessCommandName, openAi, anthropic))
        {
            if (!offered.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                offered.Add(value);
            }
        }

        return offered;
    }

    /// <summary>
    /// The client-feature levels the harness special cases accept for a
    /// model the catalog confirmed: Claude Code's <c>ultracode</c> on an
    /// Anthropic-attributed model, Codex's <c>max</c> mode and <c>ultra</c>
    /// on an OpenAI-attributed one, and nothing on any other combination.
    /// </summary>
    private static IEnumerable<string> PinnedLevels(
        string harnessCommandName,
        bool openAi,
        bool anthropic)
    {
        if (IsClaudeCode(harnessCommandName) && anthropic)
        {
            return [Ultracode];
        }

        if (IsCodex(harnessCommandName) && openAi)
        {
            return [Max, Ultra];
        }

        return [];
    }

    /// <summary>
    /// The one empty-level refusal, shared with the launch flow's check
    /// that runs before the mechanism gate: a harness with no launch-time
    /// mechanism would otherwise warn and launch instead of refusing.
    /// </summary>
    public static string EmptyLevelMessage(string harnessCommandName) =>
        $"Refusing to launch {harnessCommandName}: the reasoning level is empty. " +
        "Omit the reasoning option or pass a level.";

    private static bool IsLevel(string level, string knownLevel) =>
        string.Equals(level, knownLevel, StringComparison.OrdinalIgnoreCase);

    private static bool IsCodex(string harnessCommandName) =>
        string.Equals(harnessCommandName, CodexCommandName, StringComparison.OrdinalIgnoreCase);

    private static bool IsClaudeCode(string harnessCommandName) =>
        string.Equals(harnessCommandName, ClaudeCodeCommandName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(harnessCommandName, ClaudeCodeAlias, StringComparison.OrdinalIgnoreCase);
}
