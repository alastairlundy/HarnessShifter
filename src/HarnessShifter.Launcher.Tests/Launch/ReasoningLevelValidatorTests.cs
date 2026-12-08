using HarnessShifter.Core.Launch;
using ModelsDotDevSharp;

namespace HarnessShifter.Launcher.Tests.Launch;

/// <summary>
/// Every reasoning-level rule in its pinned check order, driven only by
/// hand-built resolved data: no real harness, no catalog read, no flow. The
/// two harness special cases are accepted ahead of the catalog rule but only
/// on an attributed model, Codex's client features keep their attribution
/// condition ahead of the catalog rule while a model's own listed
/// <c>max</c> does not, everything unprovable warns rather than refuses
/// except the two client features, and <c>OfferedLevels</c> offers exactly
/// what these rules accept.
/// </summary>
public class ReasoningLevelValidatorTests
{
    private readonly ReasoningLevelValidator _validator = new();

    private static ReasoningValidationInput Input(
        string level,
        string harness = "pi",
        bool attributedToOpenAI = false,
        IReadOnlyList<string>? catalogEffortValues = null,
        string modelId = "model-x",
        bool attributionDetermined = true,
        bool attributedToAnthropic = false) =>
        new(harness, modelId, attributedToOpenAI, attributedToAnthropic,
            catalogEffortValues ?? [], level, attributionDetermined);

    [Test]
    public async Task An_empty_level_refuses_before_any_other_rule()
    {
        // Even on the harness with a special case and a catalog that lists
        // the empty value, the explicit-empty check wins.
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            "",
            harness: "claude-code",
            attributedToOpenAI: true,
            catalogEffortValues: [""]));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Refused>();
        await Assert.That(MessageOf(outcome)).IsNotEmpty();
    }

    [Test]
    public async Task Ultracode_is_accepted_for_Claude_Code_on_an_Anthropic_model_even_when_the_catalog_disagrees()
    {
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            "ultracode",
            harness: "claude-code",
            catalogEffortValues: ["low", "medium"],
            attributedToAnthropic: true));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Accepted>();
    }

    [Test]
    public async Task Ultracode_is_accepted_for_the_Claude_input_alias()
    {
        // The alias is a command token the resolver accepts, so validation
        // must recognize it as Claude Code too.
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            "ultracode",
            harness: "claude",
            catalogEffortValues: ["low"],
            attributedToAnthropic: true));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Accepted>();
    }

    [Test]
    public async Task Ultracode_refuses_for_Claude_Code_on_a_proven_non_Anthropic_model()
    {
        // The catalog listed the model under a non-Anthropic provider: a
        // proven negative, so the special case never reaches the catalog rule.
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            "ultracode",
            harness: "claude-code",
            catalogEffortValues: ["ultracode"],
            attributedToAnthropic: false));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Refused>();
        await Assert.That(MessageOf(outcome)).Contains("Anthropic");
    }

    [Test]
    public async Task Ultracode_refuses_when_the_catalog_cannot_determine_attribution()
    {
        // A client feature for Claude models is not accepted on missing
        // data, the same way Codex's ultra refuses.
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            "ultracode",
            harness: "claude-code",
            attributionDetermined: false));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Refused>();
        await Assert.That(MessageOf(outcome)).Contains("could not confirm");
    }

    [Test]
    public async Task Ultracode_on_another_harness_is_not_a_known_valid_special_case()
    {
        // With no catalog data there is nothing to contradict it, so it
        // takes the general warning path rather than being accepted.
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            "ultracode",
            harness: "codex",
            catalogEffortValues: []));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Warned>();
        await Assert.That(MessageOf(outcome)).IsNotEmpty();
    }

    [Test]
    [Arguments("max")]
    [Arguments("ultra")]
    public async Task Max_and_ultra_are_accepted_for_OpenAI_attributed_Codex_even_when_the_catalog_disagrees(string level)
    {
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            level,
            harness: "codex",
            attributedToOpenAI: true,
            catalogEffortValues: ["low"]));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Accepted>();
    }

    [Test]
    public async Task Ultra_refuses_for_Codex_without_OpenAI_attribution_before_the_catalog_rule()
    {
        // The catalog lists the very level: if the attribution check came
        // after the catalog rule this would be accepted instead of refused.
        // ultra is a Codex client feature, not a model effort value, so the
        // gate wins over the catalog's listing.
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            "ultra",
            harness: "codex",
            attributedToOpenAI: false,
            catalogEffortValues: ["ultra"]));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Refused>();
        await Assert.That(MessageOf(outcome)).Contains("OpenAI");
    }

    [Test]
    public async Task A_model_defined_max_effort_is_accepted_for_Codex_on_a_non_OpenAI_model()
    {
        // The reported bug: an Anthropic-attributed model whose catalog
        // entry lists high and max. A max in a model's own effort values is
        // a model reasoning level, not the OpenAI-only Codex harness mode,
        // so the attribution gate must not refuse it before the catalog
        // rule can accept it.
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            "max",
            harness: "codex",
            catalogEffortValues: ["high", "max"],
            attributedToAnthropic: true));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Accepted>();
    }

    [Test]
    public async Task Max_warns_when_the_catalog_cannot_determine_attribution()
    {
        // A cold cache or a failed fetch proves nothing about the model. max
        // is a documented effort value, so it takes the general warning path
        // instead of being refused on an unproven negative.
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            "max",
            harness: "codex",
            attributionDetermined: false));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Warned>();
        await Assert.That(MessageOf(outcome)).Contains("may not be supported");
    }

    [Test]
    public async Task Ultra_still_refuses_when_the_catalog_cannot_determine_attribution()
    {
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            "ultra",
            harness: "codex",
            attributionDetermined: false));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Refused>();
        await Assert.That(MessageOf(outcome)).Contains("could not confirm");
    }

    [Test]
    public async Task Max_refuses_when_the_catalog_proves_the_model_does_not_expose_one()
    {
        // The catalog listed the model and its effort values omit max: a
        // proven negative, and with no OpenAI attribution there is no
        // harness Max mode to fall back on either.
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            "max",
            harness: "codex",
            catalogEffortValues: ["low", "high"]));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Refused>();
        await Assert.That(MessageOf(outcome)).Contains("not among the effort values");
    }

    [Test]
    [Arguments("max")]
    [Arguments("ultra")]
    public async Task Max_and_ultra_on_other_harnesses_are_not_known_valid_special_cases(string level)
    {
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            level,
            harness: "claude-code",
            catalogEffortValues: []));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Warned>();
    }

    [Test]
    public async Task A_catalog_effort_value_is_accepted()
    {
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            "high",
            catalogEffortValues: ["low", "medium", "high"]));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Accepted>();
    }

    [Test]
    public async Task A_level_outside_the_catalog_effort_values_refuses()
    {
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            "extreme",
            catalogEffortValues: ["low", "medium"]));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Refused>();
        await Assert.That(MessageOf(outcome)).IsNotEmpty();
    }

    [Test]
    public async Task A_level_with_no_catalog_data_warns_and_proceeds()
    {
        ReasoningValidationOutcome outcome = _validator.Validate(Input(
            "extreme",
            catalogEffortValues: []));

        await Assert.That(outcome).IsTypeOf<ReasoningValidationOutcome.Warned>();
        await Assert.That(MessageOf(outcome)).IsNotEmpty();
    }

    [Test]
    public async Task The_three_outcomes_cover_every_branch_of_the_callers_switch()
    {
        // A caller-style switch over the closed family: each variant has one
        // label and an unexpected one throws rather than being swallowed.
        ReasoningValidationOutcome[] outcomes =
        [
            _validator.Validate(Input("high", catalogEffortValues: ["high"])),
            _validator.Validate(Input("extreme", catalogEffortValues: [])),
            _validator.Validate(Input("")),
        ];

        string[] kinds = outcomes.Select(Describe).ToArray();
        await Assert.That(kinds).IsEquivalentTo(["accepted", "warned", "refused"]);
    }

    [Test]
    public async Task Offered_levels_name_ultracode_only_for_Claude_Code_on_an_Anthropic_model()
    {
        AICatalog anthropic = Catalog("anthropic", Model("claude-sonnet-4-5"));

        IReadOnlyList<string> offered = ReasoningLevelValidator.OfferedLevels(
            "claude-code", "claude-sonnet-4-5", ["low", "medium", "high"], anthropic);

        await Assert.That(offered).IsEquivalentTo(["low", "medium", "high", "ultracode"]);
        // Codex on the same model accepts no pinned level, so only the
        // catalog's own values are offered there.
        await Assert.That(ReasoningLevelValidator.OfferedLevels(
            "codex", "claude-sonnet-4-5", ["low", "medium", "high"], anthropic))
            .IsEquivalentTo(["low", "medium", "high"]);
        await Assert.That(ReasoningLevelValidator.OfferedLevels(
            "claude-code", "claude-sonnet-4-5", [], new AICatalog())).IsEmpty();
        await Assert.That(ReasoningLevelValidator.OfferedLevels(
            "claude-code", "claude-sonnet-4-5", [], null)).IsEmpty();
    }

    [Test]
    public async Task Offered_levels_name_max_and_ultra_only_for_Codex_on_an_OpenAI_model()
    {
        AICatalog openAi = Catalog("openai", Model("gpt-5"));
        AICatalog hosted = Catalog("azure", Model("gpt-5", canonicalModelId: "openai/gpt-5"));

        await Assert.That(ReasoningLevelValidator.OfferedLevels(
            "codex", "gpt-5", ["low"], openAi)).IsEquivalentTo(["low", "max", "ultra"]);
        await Assert.That(ReasoningLevelValidator.OfferedLevels(
            "codex", "gpt-5", ["low"], hosted)).IsEquivalentTo(["low", "max", "ultra"]);
        await Assert.That(ReasoningLevelValidator.OfferedLevels(
            "claude-code", "gpt-5", ["low"], openAi)).IsEquivalentTo(["low"]);
        await Assert.That(ReasoningLevelValidator.OfferedLevels(
            "codex", "gpt-5", ["low"], Catalog("anthropic", Model("gpt-5"))))
            .IsEquivalentTo(["low"]);
    }

    [Test]
    public async Task Offered_levels_exclude_catalog_values_launch_validation_refuses()
    {
        // The wizard builds its choices from this query, so a catalog value
        // the launch path refuses must not be offered: on Codex, ultra
        // needs OpenAI attribution, and a non-OpenAI model's listed ultra
        // is dropped while its other values stay.
        AICatalog anthropic = Catalog("anthropic", Model("claude-sonnet-4-5"));

        IReadOnlyList<string> offered = ReasoningLevelValidator.OfferedLevels(
            "codex", "claude-sonnet-4-5", ["low", "ultra"], anthropic);

        await Assert.That(offered).IsEquivalentTo(["low"]);
    }

    [Test]
    public async Task Offered_levels_include_a_model_defined_max_for_Codex_on_a_non_OpenAI_model()
    {
        // A model that exposes max as one of its effort values can use it
        // on Codex: the level is offered, and the launch path accepts it.
        AICatalog anthropic = Catalog("anthropic", Model("claude-sonnet-4-5"));

        IReadOnlyList<string> offered = ReasoningLevelValidator.OfferedLevels(
            "codex", "claude-sonnet-4-5", ["high", "max"], anthropic);

        await Assert.That(offered).IsEquivalentTo(["high", "max"]);
    }

    private static AIModelInfo Model(string id, string? canonicalModelId = null) =>
        new() { Id = id, CanonicalModelId = canonicalModelId };

    private static AICatalog Catalog(string providerId, params AIModelInfo[] models)
    {
        AICatalog catalog = new();
        catalog.Providers[providerId] = new AIProviderInfo
        {
            Id = providerId,
            Name = providerId,
            Models = models,
        };
        return catalog;
    }

    private static string Describe(ReasoningValidationOutcome outcome) => outcome switch
    {
        ReasoningValidationOutcome.Accepted => "accepted",
        ReasoningValidationOutcome.Warned => "warned",
        ReasoningValidationOutcome.Refused => "refused",
        _ => throw new InvalidOperationException($"unexpected outcome '{outcome.GetType().Name}'"),
    };

    private static string MessageOf(ReasoningValidationOutcome outcome) => outcome switch
    {
        ReasoningValidationOutcome.Warned warned => warned.Message,
        ReasoningValidationOutcome.Refused refused => refused.Message,
        _ => throw new InvalidOperationException($"unexpected outcome '{outcome.GetType().Name}'"),
    };
}
