using HarnessShifter.Cli.Tests.Fakes;
using HarnessShifter.Cli.Wizard;
using HarnessShifter.Cli.Wizard.Models;
using HarnessShifter.Core.Adapters.Abstractions;
using HarnessShifter.Core.Providers.Models;
using HarnessShifter.Core.Settings;
using ModelsDotDevSharp;
using ModelsDotDevSharp.Abstractions;

namespace HarnessShifter.Cli.Tests.Wizard;

/// <summary>
/// The wizard's last step asks for a reasoning level only when the launch can
/// actually carry one, offers what the shared catalog lookup says the picked
/// model supports, and keeps the answer on the result alone.
/// </summary>
public class WizardReasoningLevelTests
{
    private const string ModelId = "claude-sonnet-4-5";
    private const string LevelPrompt = "Reasoning level:";
    private const string FreeTextPrompt = "Reasoning level (optional):";
    private const string NoLevel = "[none]";
    private const string ManualLevel = "[manual]";

    private static string CreateTempDir()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), $"HarnessShifter-wizard-level-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static AICatalog CatalogWithEffort(string modelId, params string[] values)
    {
        AICatalog catalog = new();
        catalog.Providers["anthropic"] = new AIProviderInfo
        {
            Id = "anthropic",
            Name = "anthropic",
            Models =
            [
                new AIModelInfo
                {
                    Id = modelId,
                    ReasoningOptions =
                    [
                        new AIModelReasoningOption
                        {
                            Type = AIModelReasoningOptionType.Effort,
                            Values = values,
                        },
                    ],
                },
            ],
        };
        return catalog;
    }

    private static AICatalog CatalogWithoutEffort(string modelId)
    {
        AICatalog catalog = new();
        catalog.Providers["anthropic"] = new AIProviderInfo
        {
            Id = "anthropic",
            Name = "anthropic",
            Models =
            [
                new AIModelInfo
                {
                    Id = modelId,
                    ReasoningOptions =
                    [
                        new AIModelReasoningOption { Type = AIModelReasoningOptionType.Toggle },
                    ],
                },
            ],
        };
        return catalog;
    }

    private static async Task<ReasoningOptionsLookup> SeedLookupAsync(string dir, AICatalog catalog)
    {
        CatalogCacheResult seeded = await QualificationDeps.Cache(dir, catalog).GetCatalogAsync().ConfigureAwait(true);
        await Assert.That(seeded.Catalog).IsNotNull();
        return QualificationDeps.Lookup(dir);
    }

    private static LauncherSettings SettingsWithSavedKey() =>
        WizardTestHelper.CreateDefaultSettings(apiKey: "harness-shifter-key:default");

    [Test]
    public async Task Level_prompt_follows_the_model_step_and_defaults_to_none()
    {
        string cacheDir = CreateTempDir();
        (string tempDir, SettingsStore store, FakeSecureKeyStore keyStore) =
            WizardTestHelper.CreateTestEnvironment(SettingsWithSavedKey());
        keyStore.Seed("harness-shifter-key:default", "saved-key");
        try
        {
            ReasoningOptionsLookup lookup = await SeedLookupAsync(
                cacheDir, CatalogWithEffort(ModelId, "low", "medium", "high")).ConfigureAwait(true);
            TestConsole console = new TestConsole();
            IHarnessAdapter adapter = WizardTestHelper.CreateTestAdapter(
                "ClaudeCode", requiresModel: true, commandName: "claude-code");
            WizardPipeline pipeline = new WizardPipeline(
                console, [adapter], store, keyStore, reasoningOptionsLookup: lookup);

            console.EnqueueChoice("ClaudeCode");
            console.EnqueueText(ModelId);
            // No answer enqueued for the level: the first choice, "[none]", is
            // the default a bare Enter selects.

            WizardResult? result = await pipeline.RunAsync().ConfigureAwait(true);

            await Assert.That(result).IsNotNull();
            await Assert.That(result.ReasoningLevel).IsNull();

            List<PromptLogEntry> prompts = [.. console.Prompts];
            int modelIndex = prompts.FindIndex(
                p => string.Equals(p.Title, "Enter model name (required):", StringComparison.Ordinal));
            int levelIndex = prompts.FindIndex(p => string.Equals(p.Title, LevelPrompt, StringComparison.Ordinal));
            await Assert.That(modelIndex).IsGreaterThan(-1);
            await Assert.That(levelIndex).IsEqualTo(modelIndex + 1);

            IReadOnlyList<ConsoleChoice> choices = console.Prompts[levelIndex].Choices;
            await Assert.That(choices.Count).IsEqualTo(6);
            await Assert.That(choices[0].Name).IsEqualTo(NoLevel);
            await Assert.That(choices[0].Annotation).IsEqualTo("do not set a reasoning level");
            await Assert.That(choices[1].Name).IsEqualTo("low");
            await Assert.That(choices[2].Name).IsEqualTo("medium");
            await Assert.That(choices[3].Name).IsEqualTo("high");
            await Assert.That(choices[4].Name).IsEqualTo("ultracode");
            await Assert.That(choices[5].Name).IsEqualTo(ManualLevel);
            await Assert.That(choices[5].Annotation)
                .IsEqualTo("enter a level the catalog does not list");
        }
        finally
        {
            Directory.Delete(tempDir, true);
            Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    [Arguments("claude-code")]
    [Arguments("codex")]
    [Arguments("copilot")]
    [Arguments("pi")]
    public async Task Level_prompt_is_offered_when_the_harness_declares_a_mechanism(string commandName)
    {
        string cacheDir = CreateTempDir();
        (string tempDir, SettingsStore store, FakeSecureKeyStore keyStore) =
            WizardTestHelper.CreateTestEnvironment(SettingsWithSavedKey());
        keyStore.Seed("harness-shifter-key:default", "saved-key");
        try
        {
            ReasoningOptionsLookup lookup = await SeedLookupAsync(
                cacheDir, CatalogWithEffort(ModelId, "low", "high")).ConfigureAwait(true);
            TestConsole console = new TestConsole();
            IHarnessAdapter adapter = WizardTestHelper.CreateTestAdapter(
                commandName, requiresModel: true, commandName: commandName);
            WizardPipeline pipeline = new WizardPipeline(
                console, [adapter], store, keyStore, reasoningOptionsLookup: lookup);

            console.EnqueueChoice(commandName);
            console.EnqueueText(ModelId);

            WizardResult? result = await pipeline.RunAsync().ConfigureAwait(true);

            await Assert.That(result).IsNotNull();
            await Assert.That(result.AgentCommandName).IsEqualTo(commandName);
            await Assert.That(
                console.Prompts.Count(p => string.Equals(p.Title, LevelPrompt, StringComparison.Ordinal))).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(tempDir, true);
            Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    [Arguments("kilo")]
    [Arguments("opencode")]
    public async Task Level_prompt_is_skipped_when_the_harness_has_no_mechanism(string commandName)
    {
        string cacheDir = CreateTempDir();
        (string tempDir, SettingsStore store, FakeSecureKeyStore keyStore) =
            WizardTestHelper.CreateTestEnvironment(SettingsWithSavedKey());
        keyStore.Seed("harness-shifter-key:default", "saved-key");
        try
        {
            ReasoningOptionsLookup lookup = await SeedLookupAsync(
                cacheDir, CatalogWithEffort(ModelId, "low", "high")).ConfigureAwait(true);
            TestConsole console = new TestConsole();
            IHarnessAdapter adapter = WizardTestHelper.CreateTestAdapter(
                commandName, requiresModel: true, commandName: commandName);
            WizardPipeline pipeline = new WizardPipeline(
                console, [adapter], store, keyStore, reasoningOptionsLookup: lookup);

            console.EnqueueChoice(commandName);
            console.EnqueueText(ModelId);

            WizardResult? result = await pipeline.RunAsync().ConfigureAwait(true);

            await Assert.That(result).IsNotNull();
            await Assert.That(result.ReasoningLevel).IsNull();
            await Assert.That(console.Prompts.Any(p => string.Equals(p.Title, LevelPrompt, StringComparison.Ordinal) || string.Equals(p.Title, FreeTextPrompt, StringComparison.Ordinal))).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
            Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public async Task Picked_catalog_level_is_carried_on_the_result_without_writing_settings()
    {
        string cacheDir = CreateTempDir();
        (string tempDir, SettingsStore store, FakeSecureKeyStore keyStore) =
            WizardTestHelper.CreateTestEnvironment(SettingsWithSavedKey());
        keyStore.Seed("harness-shifter-key:default", "saved-key");
        try
        {
            ReasoningOptionsLookup lookup = await SeedLookupAsync(
                cacheDir, CatalogWithEffort(ModelId, "low", "medium", "high")).ConfigureAwait(true);
            TestConsole console = new TestConsole();
            IHarnessAdapter adapter = WizardTestHelper.CreateTestAdapter(
                "ClaudeCode", requiresModel: true, commandName: "claude-code");
            WizardPipeline pipeline = new WizardPipeline(
                console, [adapter], store, keyStore, reasoningOptionsLookup: lookup);

            console.EnqueueChoice("ClaudeCode");
            console.EnqueueChoice("default");
            console.EnqueueText(ModelId);
            console.EnqueueChoice("high");

            string before = Convert.ToBase64String(File.ReadAllBytes(store.SettingsFilePath));
            WizardResult? result = await pipeline.RunAsync().ConfigureAwait(true);
            string after = Convert.ToBase64String(File.ReadAllBytes(store.SettingsFilePath));

            await Assert.That(result).IsNotNull();
            await Assert.That(result.ReasoningLevel).IsEqualTo("high");
            await Assert.That(after).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
            Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public async Task Cold_cache_fetches_the_catalog_and_offers_its_effort_values()
    {
        string cacheDir = CreateTempDir();
        (string tempDir, SettingsStore store, FakeSecureKeyStore keyStore) =
            WizardTestHelper.CreateTestEnvironment(SettingsWithSavedKey());
        keyStore.Seed("harness-shifter-key:default", "saved-key");
        try
        {
            // No snapshot on disk. The authoritative read fetches and saves
            // the catalog, so the level step offers its effort values and a
            // later launch can read the same snapshot.
            ReasoningOptionsLookup lookup = new(
                QualificationDeps.Cache(cacheDir, CatalogWithEffort(ModelId, "low")));
            TestConsole console = new TestConsole();
            IHarnessAdapter adapter = WizardTestHelper.CreateTestAdapter(
                "ClaudeCode", requiresModel: true, commandName: "claude-code");
            WizardPipeline pipeline = new WizardPipeline(
                console, [adapter], store, keyStore, reasoningOptionsLookup: lookup);

            console.EnqueueChoice("ClaudeCode");
            console.EnqueueChoice("default");
            console.EnqueueText(ModelId);
            console.EnqueueChoice("low");

            WizardResult? result = await pipeline.RunAsync().ConfigureAwait(true);

            await Assert.That(result).IsNotNull();
            await Assert.That(result.ReasoningLevel).IsEqualTo("low");
            List<PromptLogEntry> prompts = [.. console.Prompts];
            int levelIndex = prompts.FindIndex(p => string.Equals(p.Title, LevelPrompt, StringComparison.Ordinal));
            await Assert.That(levelIndex).IsGreaterThan(-1);
            await Assert.That(console.Prompts[levelIndex].Choices.Select(c => c.Name))
                .IsEquivalentTo([NoLevel, "low", "ultracode", ManualLevel]);
            await Assert.That(
                console.Prompts.Any(p => string.Equals(p.Title, FreeTextPrompt, StringComparison.Ordinal))).IsFalse();
            await Assert.That(
                File.Exists(Path.Combine(cacheDir, "models-dev-catalog.json"))).IsTrue();
        }
        finally
        {
            Directory.Delete(tempDir, true);
            Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public async Task Model_without_catalog_effort_data_offers_free_text()
    {
        string cacheDir = CreateTempDir();
        (string tempDir, SettingsStore store, FakeSecureKeyStore keyStore) =
            WizardTestHelper.CreateTestEnvironment(SettingsWithSavedKey());
        keyStore.Seed("harness-shifter-key:default", "saved-key");
        try
        {
            ReasoningOptionsLookup lookup = await SeedLookupAsync(
                cacheDir, CatalogWithoutEffort(ModelId)).ConfigureAwait(true);
            TestConsole console = new TestConsole();
            IHarnessAdapter adapter = WizardTestHelper.CreateTestAdapter(
                "ClaudeCode", requiresModel: true, commandName: "claude-code");
            WizardPipeline pipeline = new WizardPipeline(
                console, [adapter], store, keyStore, reasoningOptionsLookup: lookup);

            console.EnqueueChoice("ClaudeCode");
            console.EnqueueText(ModelId);
            console.EnqueueText("verbatim-level");

            WizardResult? result = await pipeline.RunAsync().ConfigureAwait(true);

            await Assert.That(result).IsNotNull();
            await Assert.That(result.ReasoningLevel).IsEqualTo("verbatim-level");
            await Assert.That(
                console.Prompts.Count(p => string.Equals(p.Title, FreeTextPrompt, StringComparison.Ordinal))).IsEqualTo(1);
            await Assert.That(
                console.Prompts.Any(p => string.Equals(p.Title, LevelPrompt, StringComparison.Ordinal))).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
            Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public async Task Manual_entry_reaches_a_pinned_level_the_catalog_does_not_list()
    {
        string cacheDir = CreateTempDir();
        (string tempDir, SettingsStore store, FakeSecureKeyStore keyStore) =
            WizardTestHelper.CreateTestEnvironment(SettingsWithSavedKey());
        keyStore.Seed("harness-shifter-key:default", "saved-key");
        try
        {
            // The catalog lists only low/high. ultracode is offered as a
            // pinned choice when attribution holds, but the manual entry
            // must still carry any level the list does not - typed here to
            // prove that path; the launch-time validator still decides
            // whether the value is allowed.
            ReasoningOptionsLookup lookup = await SeedLookupAsync(
                cacheDir, CatalogWithEffort(ModelId, "low", "high")).ConfigureAwait(true);
            TestConsole console = new TestConsole();
            IHarnessAdapter adapter = WizardTestHelper.CreateTestAdapter(
                "ClaudeCode", requiresModel: true, commandName: "claude-code");
            WizardPipeline pipeline = new WizardPipeline(
                console, [adapter], store, keyStore, reasoningOptionsLookup: lookup);

            console.EnqueueChoice("ClaudeCode");
            console.EnqueueChoice("default");
            console.EnqueueText(ModelId);
            console.EnqueueChoice(ManualLevel);
            console.EnqueueText("ultracode");

            WizardResult? result = await pipeline.RunAsync().ConfigureAwait(true);

            await Assert.That(result).IsNotNull();
            await Assert.That(result.ReasoningLevel).IsEqualTo("ultracode");
            List<PromptLogEntry> prompts = [.. console.Prompts];
            int levelIndex = prompts.FindIndex(p => string.Equals(p.Title, LevelPrompt, StringComparison.Ordinal));
            await Assert.That(levelIndex).IsGreaterThan(-1);
            await Assert.That(prompts[levelIndex + 1].Title).IsEqualTo(FreeTextPrompt);
            await Assert.That(
                prompts.Count(p => string.Equals(p.Title, FreeTextPrompt, StringComparison.Ordinal))).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(tempDir, true);
            Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public async Task Failed_catalog_fetch_is_reported_before_the_level_prompt()
    {
        string cacheDir = CreateTempDir();
        (string tempDir, SettingsStore store, FakeSecureKeyStore keyStore) =
            WizardTestHelper.CreateTestEnvironment(SettingsWithSavedKey());
        keyStore.Seed("harness-shifter-key:default", "saved-key");
        try
        {
            // No snapshot and a repository that throws: the authoritative read
            // degrades to no data, and the wizard must say why before it asks
            // for free text.
            ReasoningOptionsLookup lookup = new(
                new CatalogCache(
                    new FailingCatalogRepository(),
                    TimeProvider.System,
                    Path.Combine(cacheDir, "models-dev-catalog.json")));
            TestConsole console = new TestConsole();
            IHarnessAdapter adapter = WizardTestHelper.CreateTestAdapter(
                "ClaudeCode", requiresModel: true, commandName: "claude-code");
            WizardPipeline pipeline = new WizardPipeline(
                console, [adapter], store, keyStore, reasoningOptionsLookup: lookup);

            console.EnqueueChoice("ClaudeCode");
            console.EnqueueText(ModelId);
            console.EnqueueText("typed-level");

            WizardResult? result = await pipeline.RunAsync().ConfigureAwait(true);

            await Assert.That(result).IsNotNull();
            await Assert.That(result.ReasoningLevel).IsEqualTo("typed-level");
            await Assert.That(
                console.ErrorMessages.Any(m => m.Contains(CatalogCache.DegradedWarning))).IsTrue();
            await Assert.That(
                console.Prompts.Any(p => string.Equals(p.Title, FreeTextPrompt, StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            Directory.Delete(tempDir, true);
            Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public async Task Pinned_levels_are_offered_for_the_attributed_harness_and_model()
    {
        string cacheDir = CreateTempDir();
        (string tempDir, SettingsStore store, FakeSecureKeyStore keyStore) =
            WizardTestHelper.CreateTestEnvironment(SettingsWithSavedKey());
        keyStore.Seed("harness-shifter-key:default", "saved-key");
        try
        {
            // Anthropic model, Claude Code harness: ultracode is a level the
            // validator would accept but the catalog never lists, so the
            // wizard offers it as its own choice line.
            ReasoningOptionsLookup lookup = await SeedLookupAsync(
                cacheDir, CatalogWithEffort(ModelId, "low", "high")).ConfigureAwait(true);
            TestConsole console = new TestConsole();
            IHarnessAdapter adapter = WizardTestHelper.CreateTestAdapter(
                "ClaudeCode", requiresModel: true, commandName: "claude-code");
            WizardPipeline pipeline = new WizardPipeline(
                console, [adapter], store, keyStore, reasoningOptionsLookup: lookup);

            console.EnqueueChoice("ClaudeCode");
            console.EnqueueChoice("default");
            console.EnqueueText(ModelId);
            console.EnqueueChoice("ultracode");

            WizardResult? result = await pipeline.RunAsync().ConfigureAwait(true);

            await Assert.That(result).IsNotNull();
            await Assert.That(result.ReasoningLevel).IsEqualTo("ultracode");
            List<PromptLogEntry> prompts = [.. console.Prompts];
            int levelIndex = prompts.FindIndex(p => string.Equals(p.Title, LevelPrompt, StringComparison.Ordinal));
            await Assert.That(levelIndex).IsGreaterThan(-1);
            await Assert.That(prompts[levelIndex].Choices.Select(c => c.Name))
                .IsEquivalentTo([NoLevel, "low", "high", "ultracode", ManualLevel]);
        }
        finally
        {
            Directory.Delete(tempDir, true);
            Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public async Task Pinned_levels_are_not_offered_without_attribution()
    {
        string cacheDir = CreateTempDir();
        (string tempDir, SettingsStore store, FakeSecureKeyStore keyStore) =
            WizardTestHelper.CreateTestEnvironment(SettingsWithSavedKey());
        keyStore.Seed("harness-shifter-key:default", "saved-key");
        try
        {
            // Claude Code pointed at an OpenAI-attributed model: ultracode
            // would be refused at launch, so the wizard does not offer it.
            ReasoningOptionsLookup lookup = await SeedLookupAsync(
                cacheDir, CatalogForProvider("openai", "gpt-5", "low", "high")).ConfigureAwait(true);
            TestConsole console = new TestConsole();
            IHarnessAdapter adapter = WizardTestHelper.CreateTestAdapter(
                "ClaudeCode", requiresModel: true, commandName: "claude-code");
            WizardPipeline pipeline = new WizardPipeline(
                console, [adapter], store, keyStore, reasoningOptionsLookup: lookup);

            console.EnqueueChoice("ClaudeCode");
            console.EnqueueChoice("default");
            console.EnqueueText("gpt-5");
            console.EnqueueChoice("high");

            WizardResult? result = await pipeline.RunAsync().ConfigureAwait(true);

            await Assert.That(result).IsNotNull();
            await Assert.That(result.ReasoningLevel).IsEqualTo("high");
            List<PromptLogEntry> prompts = [.. console.Prompts];
            int levelIndex = prompts.FindIndex(p => string.Equals(p.Title, LevelPrompt, StringComparison.Ordinal));
            await Assert.That(levelIndex).IsGreaterThan(-1);
            await Assert.That(prompts[levelIndex].Choices.Select(c => c.Name))
                .IsEquivalentTo([NoLevel, "low", "high", ManualLevel]);
        }
        finally
        {
            Directory.Delete(tempDir, true);
            Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public async Task Slash_bearing_model_id_falls_back_to_the_complete_id_in_another_provider()
    {
        string cacheDir = CreateTempDir();
        (string tempDir, SettingsStore store, FakeSecureKeyStore keyStore) =
            WizardTestHelper.CreateTestEnvironment(SettingsWithSavedKey());
        keyStore.Seed("harness-shifter-key:default", "saved-key");
        try
        {
            const string mirroredModelId = "openai/gpt-5";
            ReasoningOptionsLookup lookup = await SeedLookupAsync(
                cacheDir, CatalogForProvider("openrouter", mirroredModelId, "low", "high"))
                .ConfigureAwait(true);
            TestConsole console = new TestConsole();
            IHarnessAdapter adapter = WizardTestHelper.CreateTestAdapter(
                "ClaudeCode", requiresModel: true, commandName: "claude-code");
            WizardPipeline pipeline = new WizardPipeline(
                console, [adapter], store, keyStore, reasoningOptionsLookup: lookup);

            console.EnqueueChoice("ClaudeCode");
            console.EnqueueChoice("default");
            console.EnqueueText(mirroredModelId);
            console.EnqueueChoice("high");

            WizardResult? result = await pipeline.RunAsync().ConfigureAwait(true);

            await Assert.That(result).IsNotNull();
            await Assert.That(result.ReasoningLevel).IsEqualTo("high");
            List<PromptLogEntry> prompts = [.. console.Prompts];
            int levelIndex = prompts.FindIndex(p => string.Equals(p.Title, LevelPrompt, StringComparison.Ordinal));
            await Assert.That(levelIndex).IsGreaterThan(-1);
            await Assert.That(prompts[levelIndex].Choices.Select(c => c.Name))
                .IsEquivalentTo([NoLevel, "low", "high", ManualLevel]);
        }
        finally
        {
            Directory.Delete(tempDir, true);
            Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public async Task A_model_defined_max_is_offered_and_carried_for_Codex_on_an_Anthropic_model()
    {
        string cacheDir = CreateTempDir();
        (string tempDir, SettingsStore store, FakeSecureKeyStore keyStore) =
            WizardTestHelper.CreateTestEnvironment(SettingsWithSavedKey());
        keyStore.Seed("harness-shifter-key:default", "saved-key");
        try
        {
            // The catalog lists high and max for the Anthropic model: max is
            // a model reasoning level, not the OpenAI-only Codex harness
            // mode, so it is offered and picking it carries it instead of
            // refusing the launch with exit 3.
            ReasoningOptionsLookup lookup = await SeedLookupAsync(
                cacheDir, CatalogWithEffort(ModelId, "high", "max")).ConfigureAwait(true);
            TestConsole console = new TestConsole();
            IHarnessAdapter adapter = WizardTestHelper.CreateTestAdapter(
                "Codex", requiresModel: true, commandName: "codex");
            WizardPipeline pipeline = new WizardPipeline(
                console, [adapter], store, keyStore, reasoningOptionsLookup: lookup);

            console.EnqueueChoice("Codex");
            console.EnqueueChoice("default");
            console.EnqueueText(ModelId);
            console.EnqueueChoice("max");

            WizardResult? result = await pipeline.RunAsync().ConfigureAwait(true);

            await Assert.That(result).IsNotNull();
            await Assert.That(result.ReasoningLevel).IsEqualTo("max");
            List<PromptLogEntry> prompts = [.. console.Prompts];
            int levelIndex = prompts.FindIndex(p => string.Equals(p.Title, LevelPrompt, StringComparison.Ordinal));
            await Assert.That(levelIndex).IsGreaterThan(-1);
            await Assert.That(prompts[levelIndex].Choices.Select(c => c.Name))
                .IsEquivalentTo([NoLevel, "high", "max", ManualLevel]);
        }
        finally
        {
            Directory.Delete(tempDir, true);
            Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public async Task Catalog_values_launch_validation_refuses_are_not_offered()
    {
        string cacheDir = CreateTempDir();
        (string tempDir, SettingsStore store, FakeSecureKeyStore keyStore) =
            WizardTestHelper.CreateTestEnvironment(SettingsWithSavedKey());
        keyStore.Seed("harness-shifter-key:default", "saved-key");
        try
        {
            // Codex on a non-OpenAI model: ultra needs OpenAI attribution,
            // so the wizard filters it out of the catalog's list instead of
            // offering a value the launch would refuse with exit 3. The
            // model's other listed values stay.
            ReasoningOptionsLookup lookup = await SeedLookupAsync(
                cacheDir, CatalogWithEffort(ModelId, "low", "ultra")).ConfigureAwait(true);
            TestConsole console = new TestConsole();
            IHarnessAdapter adapter = WizardTestHelper.CreateTestAdapter(
                "Codex", requiresModel: true, commandName: "codex");
            WizardPipeline pipeline = new WizardPipeline(
                console, [adapter], store, keyStore, reasoningOptionsLookup: lookup);

            console.EnqueueChoice("Codex");
            console.EnqueueChoice("default");
            console.EnqueueText(ModelId);
            console.EnqueueChoice("low");

            WizardResult? result = await pipeline.RunAsync().ConfigureAwait(true);

            await Assert.That(result).IsNotNull();
            await Assert.That(result.ReasoningLevel).IsEqualTo("low");
            List<PromptLogEntry> prompts = [.. console.Prompts];
            int levelIndex = prompts.FindIndex(p => string.Equals(p.Title, LevelPrompt, StringComparison.Ordinal));
            await Assert.That(levelIndex).IsGreaterThan(-1);
            await Assert.That(prompts[levelIndex].Choices.Select(c => c.Name))
                .IsEquivalentTo([NoLevel, "low", ManualLevel]);
        }
        finally
        {
            Directory.Delete(tempDir, true);
            Directory.Delete(cacheDir, true);
        }
    }

    private static AICatalog CatalogForProvider(
        string providerId, string modelId, params string[] values)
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
                    ReasoningOptions =
                    [
                        new AIModelReasoningOption
                        {
                            Type = AIModelReasoningOptionType.Effort,
                            Values = values,
                        },
                    ],
                },
            ],
        };
        return catalog;
    }

    private sealed class FailingCatalogRepository : ICatalogRepository
    {
        public Task<AICatalog> GetCatalogAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("the catalog fetch failed");
    }
}
