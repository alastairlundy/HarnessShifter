using CliInvoke.Core;
using HarnessShifter.Cli.Tests.Fakes;
using HarnessShifter.Core.Adapters.Abstractions;
using HarnessShifter.Core.Configuration;
using HarnessShifter.Core.Execution.Abstractions;
using HarnessShifter.Core.Launch;
using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Providers.Models;
using HarnessShifter.Core.Settings;
using ModelsDotDevSharp;
using ModelsDotDevSharp.Abstractions;

namespace HarnessShifter.Cli.Tests.Launch;

/// <summary>
/// Flow-level coverage for reasoning-level validation: it runs after model
/// resolution and before planning or spawning, shares the qualification
/// catalog read, refuses what the catalog proves wrong, warns and proceeds
/// for everything else, and withholds the level from harnesses whose launch
/// mode has no mechanism for one.
/// </summary>
public class LaunchFlowReasoningValidationTests
{
    private static readonly HashSet<ProtocolKind> AllProtocols =
    [
        ProtocolKind.OpenAiChat,
        ProtocolKind.OpenAiResponses,
        ProtocolKind.Anthropic,
    ];

    private static AICatalog Catalog(string providerId, string modelId, params string[] effortValues)
    {
        AICatalog catalog = new();
        catalog.Providers[providerId] = new AIProviderInfo
        {
            Id = providerId,
            Name = providerId,
            Models =
            [
                new AIModelInfo
                {
                    Id = modelId,
                    Name = modelId,
                    ReasoningOptions = effortValues.Length == 0
                        ? null
                        : [new AIModelReasoningOption
                        {
                            Type = AIModelReasoningOptionType.Effort,
                            Values = effortValues,
                        }],
                },
            ],
        };
        return catalog;
    }

    /// <summary>
    /// A catalog whose only entry is a model hosted under a provider other
    /// than its author. The canonical id is what records the author.
    /// </summary>
    private static AICatalog HostedCatalog(
        string hostProviderId,
        string modelId,
        string canonicalModelId,
        params string[] effortValues)
    {
        AICatalog catalog = new();
        catalog.Providers[hostProviderId] = new AIProviderInfo
        {
            Id = hostProviderId,
            Name = hostProviderId,
            Models =
            [
                new AIModelInfo
                {
                    Id = modelId,
                    Name = modelId,
                    CanonicalModelId = canonicalModelId,
                    ReasoningOptions = effortValues.Length == 0
                        ? null
                        : [new AIModelReasoningOption
                        {
                            Type = AIModelReasoningOptionType.Effort,
                            Values = effortValues,
                        }],
                },
            ],
        };
        return catalog;
    }

    private static (LaunchFlow Flow, RecordingRunner Runner, CountingCatalogRepository Repository,
        RecordingAdapter Adapter, string TempDir) CreateFlow(
        string harness,
        AICatalog catalog,
        string? savedDefault = null,
        bool resolvesModelsInOwnCatalog = false,
        bool catalogFails = false)
    {
        string tempDir = Path.Combine(
            Path.GetTempPath(), $"HarnessShifter-reasoning-{Guid.NewGuid():N}");
        string settingsDir = Path.Combine(tempDir, "settings");
        string backupsDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(settingsDir);
        Directory.CreateDirectory(backupsDir);

        FakeSecureKeyStore keyStore = new();
        SettingsStore settingsStore = new(settingsDir, keyStore);
        settingsStore.Save(new LauncherSettings
        {
            Providers =
            [
                new Provider
                {
                    Name = "test-backend",
                    BaseUri = new Uri("https://api.example.com/v1"),
                    DefaultProtocol = ProtocolKind.OpenAiChat,
                    DefaultModel = "gpt-5",
                },
            ],
            DefaultProvider = "test-backend",
            DefaultReasoningLevel = savedDefault ?? string.Empty,
        });

        CountingCatalogRepository repository = new(catalog, catalogFails);
        CatalogCache cache = new(repository, TimeProvider.System,
            Path.Combine(tempDir, "models-dev-catalog.json"));
        RecordingAdapter adapter = new(harness, resolvesModelsInOwnCatalog);
        RecordingRunner runner = new();

        LaunchFlow flow = new(
            settingsStore,
            new BackupService(backupsDir),
            runner,
            [adapter],
            keyStore,
            new FakeGuiInstallDiscovery(),
            new FakeRunningInstanceDetector(),
            new FakeConfirmationPrompt(),
            new ProtocolEmissionPlanner(),
            new FakeTerminalProbe(),
            cache,
            QualificationDeps.Qualifier,
            new ReasoningOptionsLookup(cache),
            QualificationDeps.Validator,
            new ScriptedModelChoicePrompt(),
            new ApiKeyScrubList());

        return (flow, runner, repository, adapter, tempDir);
    }

    private static LaunchRequest Request(
        string harness,
        string model = "gpt-5",
        string? level = null,
        bool print = false) =>
        new(
            harness,
            null,
            null,
            null,
            model,
            [],
            null,
            Print: print,
            PrintPrompt: print ? "hello" : null,
            ReasoningLevel: level);

    [Test]
    // The empty-stderr assertion reads a process-global redirect. A parallel
    // test writing a catalog warning into that writer fails this test at random.
    [NotInParallel]
    public async Task A_catalog_contradiction_refuses_before_planning_or_spawning()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "pi", Catalog("openai", "gpt-5", "high", "medium"));

        (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
            flow.ExecuteAsync(Request("pi", level: "low"))).ConfigureAwait(true);

        LaunchRefused refusal = (LaunchRefused)outcome;
        await Assert.That(refusal.Kind).IsEqualTo(LaunchRefusalKind.InvalidReasoningLevel);
        await Assert.That(refusal.Message).Contains("not among the effort values");
        await Assert.That(runner.Plans).IsEmpty();
        await Assert.That(adapter.LastLaunch).IsNull();
        await Assert.That(error).IsEmpty();
    }

    [Test]
    // Same global-stderr capture as the catalog-contradiction test above.
    [NotInParallel]
    public async Task An_empty_level_refuses_before_planning_or_spawning()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "pi", Catalog("openai", "gpt-5", "high"));

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("pi", level: string.Empty)).ConfigureAwait(true);

        LaunchRefused refusal = (LaunchRefused)outcome;
        await Assert.That(refusal.Kind).IsEqualTo(LaunchRefusalKind.InvalidReasoningLevel);
        await Assert.That(refusal.Message).Contains("reasoning level is empty");
        await Assert.That(runner.Plans).IsEmpty();
        await Assert.That(adapter.LastLaunch).IsNull();
    }

    [Test]
    // Same global-stderr capture as the catalog-contradiction test above:
    // an unrelated test writing to Console.Error in parallel would land in
    // this test's capture and break the empty-stderr assertion.
    [NotInParallel]
    public async Task An_empty_level_refuses_even_without_a_launch_time_mechanism()
    {
        // Kilo interactive has no mechanism, so the validator never runs for
        // it. The empty check must still refuse rather than warn and launch.
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "kilo", Catalog("openai", "gpt-5", "high"));

        (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
            flow.ExecuteAsync(Request("kilo", level: string.Empty))).ConfigureAwait(true);

        LaunchRefused refusal = (LaunchRefused)outcome;
        await Assert.That(refusal.Kind).IsEqualTo(LaunchRefusalKind.InvalidReasoningLevel);
        await Assert.That(refusal.Message).Contains("reasoning level is empty");
        await Assert.That(error).IsEmpty();
        await Assert.That(runner.Plans).IsEmpty();
        await Assert.That(adapter.LastLaunch).IsNull();
    }

    [Test]
    public async Task Claude_code_ultracode_on_a_non_Anthropic_model_refuses_before_spawning()
    {
        // The model is listed under the openai provider: a proven negative,
        // so ultracode never reaches the plan on any launch path.
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "claude-code", Catalog("openai", "gpt-5", "high"));

        LaunchOutcome outcome = await flow.ExecuteAsync(
            Request("claude-code", model: "gpt-5", level: "ultracode")).ConfigureAwait(true);

        LaunchRefused refusal = (LaunchRefused)outcome;
        await Assert.That(refusal.Kind).IsEqualTo(LaunchRefusalKind.InvalidReasoningLevel);
        await Assert.That(refusal.Message).Contains("Anthropic");
        await Assert.That(runner.Plans).IsEmpty();
        await Assert.That(adapter.LastLaunch).IsNull();
    }

    [Test]
    public async Task Codex_max_refuses_when_the_model_exposes_no_max_effort()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "codex", Catalog("anthropic", "claude-sonnet", "high"));

        LaunchOutcome outcome = await flow.ExecuteAsync(
            Request("codex", model: "claude-sonnet", level: "max")).ConfigureAwait(true);

        LaunchRefused refusal = (LaunchRefused)outcome;
        await Assert.That(refusal.Kind).IsEqualTo(LaunchRefusalKind.InvalidReasoningLevel);
        await Assert.That(refusal.Message).Contains("not among the effort values");
        await Assert.That(runner.Plans).IsEmpty();
        await Assert.That(adapter.LastLaunch).IsNull();
    }

    [Test]
    public async Task Codex_max_on_a_model_that_exposes_max_effort_is_accepted()
    {
        // max here is a model reasoning level the catalog lists for the
        // Anthropic model itself, not the OpenAI-only Codex harness mode:
        // the attribution gate must not block it ahead of the catalog rule.
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "codex", Catalog("anthropic", "claude-sonnet", "high", "max"));

        LaunchOutcome outcome = await flow.ExecuteAsync(
            Request("codex", model: "claude-sonnet", level: "max")).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsEqualTo("max");
        await Assert.That(runner.Plans.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Codex_max_on_an_OpenAI_model_is_accepted_even_when_the_catalog_disagrees()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "codex", Catalog("openai", "gpt-5", "high"));

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("codex", level: "max")).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsEqualTo("max");
        await Assert.That(runner.Plans.Count).IsEqualTo(1);
    }

    [Test]
    [Arguments("max")]
    [Arguments("ultra")]
    public async Task Codex_special_levels_are_accepted_for_an_OpenAI_model_hosted_by_another_provider(string level)
    {
        // Only the azure provider is present, and its effort list omits the
        // level. The openai/ canonical id is the sole reason the special case
        // can accept it: the host does not change which model this is.
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "codex", HostedCatalog("azure", "gpt-5", "openai/gpt-5", "low", "medium", "high"));

        LaunchOutcome outcome = await flow.ExecuteAsync(
            Request("codex", model: "azure/gpt-5", level: level)).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsEqualTo(level);
    }

    [Test]
    public async Task Codex_max_is_refused_for_a_hosted_non_OpenAI_model_that_exposes_no_max_effort()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "codex", HostedCatalog(
                "amazon-bedrock", "anthropic.claude-sonnet-4-5",
                "anthropic/claude-sonnet-4-5", "low", "high"));

        LaunchOutcome outcome = await flow.ExecuteAsync(
            Request("codex", model: "amazon-bedrock/anthropic.claude-sonnet-4-5", level: "max")).ConfigureAwait(true);

        LaunchRefused refusal = (LaunchRefused)outcome;
        await Assert.That(refusal.Kind).IsEqualTo(LaunchRefusalKind.InvalidReasoningLevel);
        await Assert.That(refusal.Message).Contains("not among the effort values");
        await Assert.That(runner.Plans).IsEmpty();
        await Assert.That(adapter.LastLaunch).IsNull();
    }

    [Test]
    public async Task An_uncataloged_model_warns_and_carries_the_level()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) =
            CreateFlow("pi", new AICatalog());

        (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
            flow.ExecuteAsync(Request("pi", level: "high"))).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(error).Contains("may not be supported");
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsEqualTo("high");
        await Assert.That(runner.Plans.Count).IsEqualTo(1);
    }

    [Test]
    public async Task A_validated_level_reaches_the_adapter_in_print_mode()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "pi", Catalog("openai", "gpt-5", "high"));

        LaunchOutcome outcome = await flow.ExecuteAsync(
            Request("pi", level: "high", print: true)).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(runner.Plans.Count).IsEqualTo(1);
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsEqualTo("high");
        await Assert.That(runner.Modes).IsEquivalentTo(["without-timeout"]);
    }

    [Test]
    public async Task Kilo_interactive_warns_and_never_receives_a_level()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "kilo", Catalog("openai", "gpt-5", "high"));

        (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
            flow.ExecuteAsync(Request("kilo", level: "high"))).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(error).Contains("has no launch-time mechanism");
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsNull();
        await Assert.That(runner.Plans.Count).IsEqualTo(1);
    }

    [Test]
    public async Task OpenCode_interactive_warns_and_never_receives_a_level()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "opencode", Catalog("openai", "gpt-5", "high"));

        (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
            flow.ExecuteAsync(Request("opencode", level: "high"))).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(error).Contains("has no launch-time mechanism");
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsNull();
        await Assert.That(runner.Plans.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Kilo_print_receives_the_level()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "kilo", Catalog("openai", "gpt-5", "high"));

        (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
            flow.ExecuteAsync(Request("kilo", level: "high", print: true))).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(error).DoesNotContain("has no launch-time mechanism");
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsEqualTo("high");
    }

    [Test]
    public async Task A_saved_default_is_applied_when_the_invocation_carries_no_level()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, string tempDir) =
            CreateFlow("pi", Catalog("openai", "gpt-5", "high"), savedDefault: "high");

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("pi")).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsEqualTo("high");
        await Assert.That(runner.Plans.Count).IsEqualTo(1);

        SettingsStore store = new(Path.Combine(tempDir, "settings"), new FakeSecureKeyStore());
        await Assert.That((await store.LoadAsync().ConfigureAwait(true)).DefaultReasoningLevel).IsEqualTo("high");
    }

    [Test]
    public async Task A_per_run_level_overrides_the_saved_default()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "pi", Catalog("openai", "gpt-5", "high"), savedDefault: "low");

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("pi", level: "high")).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsEqualTo("high");
    }

    [Test]
    public async Task A_saved_default_is_validated_like_any_other_level()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "pi", Catalog("openai", "gpt-5", "high"), savedDefault: "low");

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("pi")).ConfigureAwait(true);

        LaunchRefused refusal = (LaunchRefused)outcome;
        await Assert.That(refusal.Kind).IsEqualTo(LaunchRefusalKind.InvalidReasoningLevel);
        await Assert.That(runner.Plans).IsEmpty();
        await Assert.That(adapter.LastLaunch).IsNull();
    }

    [Test]
    public async Task Qualification_and_validation_share_one_catalog_fetch()
    {
        (LaunchFlow flow, RecordingRunner runner, CountingCatalogRepository repository,
            RecordingAdapter adapter, _) = CreateFlow(
            "pi", Catalog("openai", "gpt-5", "high"), resolvesModelsInOwnCatalog: true);

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("pi", level: "high")).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(repository.Calls).IsEqualTo(1);
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsEqualTo("high");
        await Assert.That(ModelOf(adapter.LastLaunch!.Launch)).IsEqualTo("openai/gpt-5");
    }

    [Test]
    public async Task Junie_without_a_reasoning_level_reads_the_catalog_for_effort_values()
    {
        (LaunchFlow flow, RecordingRunner runner, CountingCatalogRepository repository,
            RecordingAdapter adapter, _) = CreateFlow(
            "junie", Catalog("openai", "gpt-5", "high", "medium"));

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("junie")).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(repository.Calls).IsEqualTo(1);
        await Assert.That(adapter.LastLaunch!.ModelEffortValues).IsEquivalentTo(["high", "medium"]);
        await Assert.That(runner.Plans.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Junie_validation_and_effort_values_share_one_catalog_fetch()
    {
        (LaunchFlow flow, RecordingRunner runner, CountingCatalogRepository repository,
            RecordingAdapter adapter, _) = CreateFlow(
            "junie", Catalog("openai", "gpt-5", "low", "high"));

        LaunchOutcome outcome = await flow.ExecuteAsync(
            Request("junie", level: "high")).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(repository.Calls).IsEqualTo(1);
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsEqualTo("high");
        await Assert.That(adapter.LastLaunch.ModelEffortValues).IsEquivalentTo(["low", "high"]);
    }

    [Test]
    public async Task Junie_omits_effort_values_when_the_catalog_has_no_effort_data()
    {
        (LaunchFlow flow, RecordingRunner runner, CountingCatalogRepository repository,
            RecordingAdapter adapter, _) = CreateFlow("junie", new AICatalog());

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("junie")).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(repository.Calls).IsEqualTo(1);
        await Assert.That(adapter.LastLaunch!.ModelEffortValues).IsNull();
        await Assert.That(runner.Plans.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Junie_failed_catalog_fetch_warns_and_launches_without_effort_values()
    {
        (LaunchFlow flow, RecordingRunner runner, CountingCatalogRepository repository,
            RecordingAdapter adapter, _) = CreateFlow(
            "junie", Catalog("openai", "gpt-5", "high"), catalogFails: true);

        (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
            flow.ExecuteAsync(Request("junie"))).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(repository.Calls).IsEqualTo(1);
        await Assert.That(error).Contains(CatalogCache.DegradedWarning);
        await Assert.That(adapter.LastLaunch!.ModelEffortValues).IsNull();
        await Assert.That(runner.Plans.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Validator_uses_the_complete_slash_id_fallback_across_providers()
    {
        AICatalog catalog = new();
        catalog.Providers["openrouter"] = new AIProviderInfo
        {
            Id = "openrouter",
            Name = "openrouter",
            Models =
            [
                new AIModelInfo
                {
                    Id = "openai/gpt-5",
                    Name = "openai/gpt-5",
                    ReasoningOptions =
                    [
                        new AIModelReasoningOption
                        {
                            Type = AIModelReasoningOptionType.Effort,
                            Values = ["high", "medium"],
                        },
                    ],
                },
            ],
        };
        (LaunchFlow flow, RecordingRunner runner, CountingCatalogRepository repository,
            RecordingAdapter adapter, _) = CreateFlow("pi", catalog);

        LaunchOutcome outcome = await flow.ExecuteAsync(
            Request("pi", model: "openai/gpt-5", level: "low")).ConfigureAwait(true);

        LaunchRefused refusal = (LaunchRefused)outcome;
        await Assert.That(refusal.Kind).IsEqualTo(LaunchRefusalKind.InvalidReasoningLevel);
        await Assert.That(refusal.Message).Contains("openai/gpt-5");
        await Assert.That(repository.Calls).IsEqualTo(1);
        await Assert.That(runner.Plans).IsEmpty();
        await Assert.That(adapter.LastLaunch).IsNull();
    }

    [Test]
    public async Task No_level_and_no_qualification_needs_no_catalog_fetch()
    {
        (LaunchFlow flow, RecordingRunner runner, CountingCatalogRepository repository,
            RecordingAdapter adapter, _) =
            CreateFlow("pi", Catalog("openai", "gpt-5", "high"));

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("pi")).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(repository.Calls).IsEqualTo(0);
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsNull();
    }

    [Test]
    public async Task A_failed_catalog_fetch_reports_the_degraded_warning_and_launches()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "pi", Catalog("openai", "gpt-5", "high"), catalogFails: true);

        (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
            flow.ExecuteAsync(Request("pi", level: "high"))).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(error).Contains(CatalogCache.DegradedWarning);
        await Assert.That(error).Contains("may not be supported");
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsEqualTo("high");
    }

    [Test]
    public async Task A_harness_without_a_mechanism_skips_the_catalog_read()
    {
        (LaunchFlow flow, RecordingRunner runner, CountingCatalogRepository repository,
            RecordingAdapter adapter, _) = CreateFlow(
            "kilo", Catalog("openai", "gpt-5", "high"));

        (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
            flow.ExecuteAsync(Request("kilo", level: "high"))).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(repository.Calls).IsEqualTo(0);
        await Assert.That(error).Contains("has no launch-time mechanism");
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsNull();
    }

    [Test]
    public async Task Codex_max_on_a_failed_fetch_warns_and_launches()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "codex", Catalog("openai", "gpt-5", "high"), catalogFails: true);

        (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
            flow.ExecuteAsync(Request("codex", level: "max"))).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(error).Contains(CatalogCache.DegradedWarning);
        await Assert.That(error).Contains("may not be supported");
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsEqualTo("max");
    }

    [Test]
    public async Task Codex_ultra_on_a_failed_fetch_still_refuses()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "codex", Catalog("openai", "gpt-5", "high"), catalogFails: true);

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("codex", level: "ultra")).ConfigureAwait(true);

        LaunchRefused refusal = (LaunchRefused)outcome;
        await Assert.That(refusal.Kind).IsEqualTo(LaunchRefusalKind.InvalidReasoningLevel);
        await Assert.That(refusal.Message).Contains("could not confirm");
        await Assert.That(runner.Plans).IsEmpty();
        await Assert.That(adapter.LastLaunch).IsNull();
    }

    [Test]
    public async Task Codex_max_on_an_uncataloged_model_with_a_loaded_catalog_warns_and_launches()
    {
        (LaunchFlow flow, RecordingRunner runner, _, RecordingAdapter adapter, _) = CreateFlow(
            "codex", new AICatalog());

        (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
            flow.ExecuteAsync(Request("codex", level: "max"))).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(error).Contains("may not be supported");
        await Assert.That(adapter.LastLaunch!.ReasoningLevel).IsEqualTo("max");
    }

    private static string? ModelOf(LaunchResolution launch) => launch switch
    {
        LaunchResolution.ProviderCase stored => stored.Model,
        LaunchResolution.AdHocCase adHoc => adHoc.Model,
        _ => throw new InvalidOperationException($"unexpected case '{launch.GetType().Name}'"),
    };

    private sealed class CountingCatalogRepository(AICatalog catalog, bool fail = false) : ICatalogRepository
    {
        public int Calls { get; private set; }

        public Task<AICatalog> GetCatalogAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            if (fail)
            {
                throw new InvalidOperationException("catalog unavailable");
            }

            return Task.FromResult(catalog);
        }
    }

    private sealed class RecordingRunner : ILaunchRunner
    {
        public List<LaunchPlan> Plans { get; } = [];

        public List<string> Modes { get; } = [];

        public Task<int> RunWithoutTimeoutAsync(
            LaunchPlan plan, CancellationToken cancellationToken = default) =>
            Record(plan, "without-timeout");

        public Task<int> RunInteractiveAsync(
            LaunchPlan plan, CancellationToken cancellationToken = default) =>
            Record(plan, "interactive");

        public int Handoff(LaunchPlan plan) => 0;

        private Task<int> Record(LaunchPlan plan, string mode)
        {
            Plans.Add(plan);
            Modes.Add(mode);
            return Task.FromResult(0);
        }
    }

    private sealed class RecordingAdapter(
        string commandName, bool resolvesModelsInOwnCatalog = false)
        : IHarnessAdapter, INonInteractiveLaunchAdapter
    {
        public HarnessMetadata Metadata { get; } = new(
            $"{commandName} Test Harness",
            commandName,
            [],
            HarnessKind.Cli,
            RequiresModel: false,
            InstallHint: "<install hint>",
            DetectionCommand: $"{commandName} --version",
            [],
            AllProtocols,
            new HashSet<ConfigurationSurface>(),
            [],
            ResolvesModelsInOwnCatalog: resolvesModelsInOwnCatalog);

        public ResolvedLaunch? LastLaunch { get; private set; }

        public Task<AvailabilityResult> IsAvailableAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(AvailabilityResult.Found);

        public Task<LaunchPlan> PlanLaunchAsync(
            ResolvedLaunch request, CancellationToken cancellationToken = default) =>
            Task.FromResult(Plan(request));

        public Task<LaunchPlan> PlanNonInteractiveAsync(
            ResolvedLaunch request, string prompt, CancellationToken cancellationToken = default) =>
            Task.FromResult(Plan(request));

        private LaunchPlan Plan(ResolvedLaunch request)
        {
            LastLaunch = request;
            return new LaunchPlan(
                new ProcessConfiguration("test")
                {
                    WorkingDirectoryPath = request.WorkingDirectory,
                    OutputRedirection = true,
                },
                []);
        }
    }
}
