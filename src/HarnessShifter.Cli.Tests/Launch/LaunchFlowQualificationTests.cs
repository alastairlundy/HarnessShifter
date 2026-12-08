using CliInvoke.Core;
using HarnessShifter.Cli.Tests.Fakes;
using HarnessShifter.Core.Adapters;
using HarnessShifter.Core.Adapters.Abstractions;
using HarnessShifter.Core.Configuration;
using HarnessShifter.Core.Execution.Abstractions;
using HarnessShifter.Core.Launch;
using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Providers.Models;
using HarnessShifter.Core.Settings;
using HarnessShifter.Core.Launch.Abstractions;
using ModelsDotDevSharp;

namespace HarnessShifter.Cli.Tests.Launch;

/// <summary>
/// Flow-level coverage for the qualification handoff: a unique match reaches
/// the adapter as a qualified reference while the bare name is what gets
/// persisted, an unlisted name passes through with the catalog warning, and
/// ambiguity either picks in the terminal or refuses with matches and a docs
/// pointer. The harness here opts into the own-catalog capability like pi;
/// nothing in this suite reaches the network or the real catalog cache.
/// </summary>
public class LaunchFlowQualificationTests
{
    private static readonly HashSet<ProtocolKind> AllProtocols =
    [
        ProtocolKind.OpenAiChat,
        ProtocolKind.OpenAiResponses,
        ProtocolKind.Anthropic,
    ];

    private static AICatalog Catalog(params (string ProviderId, string[] ModelIds)[] providers)
    {
        AICatalog catalog = new();
        foreach ((string providerId, string[] modelIds) in providers)
        {
            catalog.Providers[providerId] = new AIProviderInfo
            {
                Id = providerId,
                Name = providerId,
                Models = [.. modelIds.Select(id => new AIModelInfo { Id = id, Name = id })],
            };
        }

        return catalog;
    }

    private static (LaunchFlow Flow, string TempDir, QualifyingAdapter Adapter) CreateFlow(
        AICatalog catalog,
        IModelChoicePrompt picker,
        ITerminalProbe? terminalProbe = null,
        IReadOnlyList<ModelEntry>? listedModels = null,
        bool capability = true)
    {
        string tempDir = Path.Combine(
            Path.GetTempPath(), $"HarnessShifter-qualification-{Guid.NewGuid():N}");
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
                    Name = "catalog-backend",
                    BaseUri = new Uri("https://api.example.com/v1"),
                    DefaultProtocol = ProtocolKind.OpenAiChat,
                    DefaultModel = "gpt-4o",
                    Models = (listedModels ?? []).ToList(),
                },
            ],
            DefaultProvider = "catalog-backend",
        });

        QualifyingAdapter adapter = new(capability);
        LaunchFlow flow = new(
            settingsStore,
            new BackupService(backupsDir),
            new TestLaunchRunner(),
            [adapter],
            keyStore,
            new FakeGuiInstallDiscovery(),
            new FakeRunningInstanceDetector(),
            new FakeConfirmationPrompt(),
            new ProtocolEmissionPlanner(),
            terminalProbe ?? new FakeTerminalProbe(),
            QualificationDeps.Cache(tempDir, catalog),
            QualificationDeps.Qualifier,
            QualificationDeps.Lookup(tempDir), QualificationDeps.Validator,
            picker,
            new ApiKeyScrubList());
        return (flow, tempDir, adapter);
    }

    private static LaunchRequest Request(string model, bool nonInteractive = false, bool print = false) =>
        new(
            "pi",
            ProviderName: null,
            Endpoint: null,
            Protocol: null,
            Model: model,
            Persist: print ? [] : ["model"],
            SessionKey: null,
            Print: print,
            PrintPrompt: print ? "hello" : null,
            NonInteractive: nonInteractive);

    [Test]
    public async Task Unique_match_reaches_the_adapter_qualified_while_the_bare_name_is_persisted()
    {
        AICatalog catalog = Catalog(("openai", ["gpt-4o"]));
        ScriptedModelChoicePrompt picker = new();
        (LaunchFlow flow, string tempDir, QualifyingAdapter adapter) =
            CreateFlow(catalog, picker);

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("gpt-4o")).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(ModelOf(adapter.LastLaunch!.Launch)).IsEqualTo("openai/gpt-4o");
        await Assert.That(picker.CallCount).IsEqualTo(0);

        // The bare name is saved: it is what the saved model list and the
        // catalog layer both match on next launch.
        SettingsStore settingsStore = new(
            Path.Combine(tempDir, "settings"), new FakeSecureKeyStore());
        LauncherSettings saved = await settingsStore.LoadAsync().ConfigureAwait(true);
        await Assert.That(saved.Providers[0].DefaultModel).IsEqualTo("gpt-4o");

        // The lookup runs for a bare name: the fetch saves its snapshot
        // under the test's temp directory.
        await Assert.That(
                File.Exists(Path.Combine(tempDir, "models-dev-catalog.json")))
            .IsTrue();
    }

    [Test]
    public async Task Slashed_model_id_matching_several_providers_refuses_as_ambiguous()
    {
        // Model IDs contain slashes and vendor names no provider, so the
        // lookup runs for this reference too: an ambiguous model ID is
        // refused here instead of reaching the harness as a Qualified
        // pass-through the harness could not resolve.
        AICatalog catalog = Catalog(
            ("openrouter", ["vendor/model-x"]),
            ("ambient", ["vendor/model-x"]));
        ScriptedModelChoicePrompt picker = new();
        (LaunchFlow flow, _, QualifyingAdapter adapter) =
            CreateFlow(catalog, picker);

        LaunchOutcome outcome = await flow.ExecuteAsync(
            Request("vendor/model-x", nonInteractive: true)).ConfigureAwait(true);

        LaunchRefused refusal = (LaunchRefused)outcome;
        await Assert.That(refusal.Kind).IsEqualTo(LaunchRefusalKind.AmbiguousModel);
        await Assert.That(adapter.LastLaunch).IsNull();
        await Assert.That(picker.CallCount).IsEqualTo(0);
    }

    [Test]
    public async Task Provider_scoped_reference_reaches_the_adapter_unchanged()
    {
        // The lookup runs for slash references now, but a provider-scoped
        // one still passes through: openai/gpt-4o names a provider that
        // lists the model even though a mirror lists the full string as a
        // model ID, and the reference the user typed ships as-is.
        AICatalog catalog = Catalog(
            ("openai", ["gpt-4o"]),
            ("openrouter", ["openai/gpt-4o"]));
        ScriptedModelChoicePrompt picker = new();
        (LaunchFlow flow, _, QualifyingAdapter adapter) = CreateFlow(catalog, picker);

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("openai/gpt-4o")).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(ModelOf(adapter.LastLaunch!.Launch)).IsEqualTo("openai/gpt-4o");
        await Assert.That(picker.CallCount).IsEqualTo(0);
    }

    [Test]
    public async Task Zero_match_passes_the_bare_name_through_with_a_catalog_warning()
    {
        AICatalog catalog = Catalog(("openai", ["gpt-4o"]));
        ScriptedModelChoicePrompt picker = new();
        (LaunchFlow flow, _, QualifyingAdapter adapter) = CreateFlow(catalog, picker);

        (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(
            () => flow.ExecuteAsync(Request("local-model"))).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(ModelOf(adapter.LastLaunch!.Launch)).IsEqualTo("local-model");
        await Assert.That(error).Contains("not in the models.dev catalog");
        await Assert.That(error).Contains("local models do not appear");
        await Assert.That(picker.CallCount).IsEqualTo(0);
    }

    [Test]
    public async Task Ambiguous_match_picks_interactively_and_hands_over_the_chosen_reference()
    {
        // Ordinal order: anthropic before openai.
        AICatalog catalog = Catalog(
            ("openai", ["gpt-4o"]),
            ("anthropic", ["gpt-4o"]));
        ScriptedModelChoicePrompt picker = new("anthropic/gpt-4o");
        (LaunchFlow flow, _, QualifyingAdapter adapter) = CreateFlow(catalog, picker);

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("gpt-4o")).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(picker.CallCount).IsEqualTo(1);
        await Assert.That(picker.Title).Contains("gpt-4o");
        await Assert.That(picker.Candidates).IsEquivalentTo(["anthropic/gpt-4o", "openai/gpt-4o"]);
        await Assert.That(ModelOf(adapter.LastLaunch!.Launch)).IsEqualTo("anthropic/gpt-4o");
    }

    [Test]
    public async Task Ambiguous_match_refuses_with_matches_and_a_docs_pointer_when_non_interactive()
    {
        AICatalog catalog = Catalog(
            ("openai", ["gpt-4o"]),
            ("anthropic", ["gpt-4o"]));
        // No queued answer: an accidental picker call is a loud test failure.
        ScriptedModelChoicePrompt picker = new();
        (LaunchFlow flow, _, QualifyingAdapter adapter) =
            CreateFlow(catalog, picker, terminalProbe: new FakeTerminalProbe());

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("gpt-4o", nonInteractive: true)).ConfigureAwait(true);

        LaunchRefused refusal = (LaunchRefused)outcome;
        await Assert.That(refusal.Kind).IsEqualTo(LaunchRefusalKind.AmbiguousModel);
        // The flow composes the message; the orchestrator prints it and picks
        // exit 14 (pinned separately in LaunchOrchestratorTests).
        await Assert.That(refusal.Message).Contains("anthropic/gpt-4o");
        await Assert.That(refusal.Message).Contains("openai/gpt-4o");
        await Assert.That(refusal.Message).Contains(
            "https://github.com/alastairlundy/harness-shifter#models-and-provider-disambiguation");
        await Assert.That(picker.CallCount).IsEqualTo(0);
        await Assert.That(adapter.LastLaunch).IsNull();
    }

    [Test]
    public async Task Ambiguous_match_refuses_when_no_terminal_is_attached_without_the_flag()
    {
        // Print mode needs no terminal, so it reaches qualification with the
        // flag absent: the terminal state alone must force the refusal.
        AICatalog catalog = Catalog(
            ("openai", ["gpt-4o"]),
            ("anthropic", ["gpt-4o"]));
        ScriptedModelChoicePrompt picker = new();
        (LaunchFlow flow, _, QualifyingAdapter adapter) =
            CreateFlow(catalog, picker, terminalProbe: new FakeTerminalProbe(false));

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("gpt-4o", print: true)).ConfigureAwait(true);

        LaunchRefused refusal = (LaunchRefused)outcome;
        await Assert.That(refusal.Kind).IsEqualTo(LaunchRefusalKind.AmbiguousModel);
        await Assert.That(picker.CallCount).IsEqualTo(0);
        await Assert.That(adapter.LastLaunch).IsNull();
    }

    [Test]
    public async Task Adapter_without_the_capability_keeps_its_own_reference()
    {
        // OpenCode and Kilo synthesize providerId/model themselves; the flag
        // defaults off for them, so a catalog match must not rewrite it.
        // The bare input is the point: with a unique catalog match on
        // gpt-4o, a removed capability gate would qualify it to
        // openai/gpt-4o and fail the assertion below.
        AICatalog catalog = Catalog(("openai", ["gpt-4o"]));
        ScriptedModelChoicePrompt picker = new();
        (LaunchFlow flow, _, QualifyingAdapter plain) =
            CreateFlow(catalog, picker, capability: false);

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("gpt-4o")).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(ModelOf(plain.LastLaunch!.Launch)).IsEqualTo("gpt-4o");
        await Assert.That(picker.CallCount).IsEqualTo(0);
    }

    [Test]
    public async Task Only_pi_opts_into_own_catalog_resolution()
    {
        // OpenCode and Kilo synthesize providerId/model themselves, so
        // qualifying their reference would rewrite it twice.
        await Assert.That(new PiAdapter().Metadata.ResolvesModelsInOwnCatalog).IsTrue();
        await Assert.That(new OpenCodeAdapter().Metadata.ResolvesModelsInOwnCatalog).IsFalse();
        await Assert.That(new KiloAdapter().Metadata.ResolvesModelsInOwnCatalog).IsFalse();
    }

    [Test]
    public async Task Unlisted_model_guard_still_refuses_before_qualification()
    {
        AICatalog catalog = Catalog(("openai", ["unlisted-model"]));
        ScriptedModelChoicePrompt picker = new();
        ModelEntry listed = new() { Name = "gpt-4o" };
        (LaunchFlow flow, _, QualifyingAdapter adapter) =
            CreateFlow(catalog, picker, listedModels: [listed]);

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("unlisted-model")).ConfigureAwait(true);

        LaunchRefused refusal = (LaunchRefused)outcome;
        await Assert.That(refusal.Kind).IsEqualTo(LaunchRefusalKind.UnlistedModel);
        await Assert.That(adapter.LastLaunch).IsNull();
        await Assert.That(picker.CallCount).IsEqualTo(0);
    }

    [Test]
    public async Task Qualified_reference_rerun_resolves_to_the_listed_entry()
    {
        // The re-run the ambiguity refusal recommends: the saved list is
        // non-empty and lists the bare name, so the qualified reference
        // resolves to that entry and keeps its protocol override instead of
        // exiting 3 as unlisted.
        AICatalog catalog = Catalog(
            ("openai", ["gpt-4o"]),
            ("anthropic", ["gpt-4o"]));
        ScriptedModelChoicePrompt picker = new();
        ModelEntry listed = new()
        {
            Name = "gpt-4o",
            Protocol = ProtocolKind.Anthropic,
            // Anthropic bases omit /v1: the provider's default ends in /v1
            // for the chat path, which the shape guard would (correctly) refuse.
            Endpoint = new Uri("https://api.example.com"),
        };
        (LaunchFlow flow, _, QualifyingAdapter adapter) =
            CreateFlow(catalog, picker, listedModels: [listed]);

        LaunchOutcome outcome = await flow.ExecuteAsync(Request("anthropic/gpt-4o")).ConfigureAwait(true);

        await Assert.That(outcome is LaunchCompleted).IsTrue();
        await Assert.That(ModelOf(adapter.LastLaunch!.Launch)).IsEqualTo("anthropic/gpt-4o");
        LaunchResolution.ProviderCase providerCase =
            (LaunchResolution.ProviderCase)adapter.LastLaunch.Launch;
        await Assert.That(providerCase.Protocol).IsEqualTo(ProtocolKind.Anthropic);
        await Assert.That(picker.CallCount).IsEqualTo(0);
    }

    private static string? ModelOf(LaunchResolution launch) => launch switch
    {
        LaunchResolution.ProviderCase stored => stored.Model,
        LaunchResolution.AdHocCase adHoc => adHoc.Model,
        _ => throw new InvalidOperationException($"unexpected case '{launch.GetType().Name}'"),
    };

    /// <summary>An own-catalog adapter that records the launch it planned.</summary>
    private sealed class QualifyingAdapter(bool capability) : IHarnessAdapter, INonInteractiveLaunchAdapter
    {
        public HarnessMetadata Metadata { get; } = new(
            "pi",
            "pi",
            [],
            HarnessKind.Cli,
            RequiresModel: false,
            InstallHint: "<install hint>",
            DetectionCommand: "pi --version",
            [],
            AllProtocols,
            new HashSet<ConfigurationSurface>(),
            [],
            ResolvesModelsInOwnCatalog: capability);

        public ResolvedLaunch? LastLaunch { get; private set; }

        public Task<AvailabilityResult> IsAvailableAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(AvailabilityResult.Found);

        public Task<LaunchPlan> PlanLaunchAsync(
            ResolvedLaunch request, CancellationToken cancellationToken = default)
        {
            LastLaunch = request;
            return Task.FromResult(Plan(request));
        }

        public Task<LaunchPlan> PlanNonInteractiveAsync(
            ResolvedLaunch request, string prompt, CancellationToken cancellationToken = default)
        {
            LastLaunch = request;
            return Task.FromResult(Plan(request));
        }

        private static LaunchPlan Plan(ResolvedLaunch request) =>
            new(
                new ProcessConfiguration("test")
                {
                    WorkingDirectoryPath = request.WorkingDirectory,
                    OutputRedirection = true,
                },
                []);
    }

    private sealed class TestLaunchRunner : ILaunchRunner
    {
        public Task<int> RunAsync(LaunchPlan plan, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<int> RunWithoutTimeoutAsync(
            LaunchPlan plan, CancellationToken cancellationToken = default) => RunAsync(plan, cancellationToken);

        public Task<int> RunInteractiveAsync(
            LaunchPlan plan, CancellationToken cancellationToken = default) => RunAsync(plan, cancellationToken);

        public int Handoff(LaunchPlan plan) => 0;
    }
}
