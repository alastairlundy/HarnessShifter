using CliInvoke.Core;
using HarnessShifter.Cli.Tests.Fakes;
using HarnessShifter.Core.Adapters.Abstractions;
using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Providers.Models;
using HarnessShifter.Core.Configuration;
using HarnessShifter.Core.Execution.Abstractions;
using HarnessShifter.Core.Launch;
using HarnessShifter.Core.Settings;
using HarnessShifter.Core.Settings.Security;
using HarnessShifter.Core.Launch.Abstractions;

namespace HarnessShifter.Cli.Tests.Launch;

/// <summary>
/// Pins the GUI branches of the flow itself: discovery-backed availability,
/// the <c>--confirm-running</c> misuse check, the live-instance confirmation
/// chain (proceed, decline, bypass), declared-surface gating for keys and
/// overrides, mode dispatch by persist, and the completed payload each
/// mode reports - with the restore guarantee holding across every new branch.
/// The GUI test adapter stands in for a Kind=Gui registry entry; no test here
/// starts a real process or touches a real harness.
/// </summary>
public class LaunchFlowGuiTests
{
    private const string ConfigOriginal = "# original gui config\n";
    private const string ModifiedConfig = "{\"modified\":true}";
    private const int HandedOffProcessId = 4242;

    private static readonly HashSet<ProtocolKind> AllProtocols =
    [
        ProtocolKind.OpenAiChat,
        ProtocolKind.OpenAiResponses,
        ProtocolKind.Anthropic,
    ];

    /// <summary>
    /// What a file-writing GUI test adapter declares: the surface its plan
    /// writes through, plus environment for the default key path. Without
    /// Files the flow would correctly filter the write away, and the test
    /// would assert against a file that was never touched.
    /// </summary>
    private static readonly HashSet<ConfigurationSurface> FileSurfaces =
    [
        ConfigurationSurface.Files,
        ConfigurationSurface.Environment,
    ];

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-gui-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static LauncherSettings DefaultSettings() => new()
    {
        Providers =
        [
            new Provider
            {
                Name = "default",
                BaseUri = new Uri("https://api.default.com/v1"),
                DefaultProtocol = ProtocolKind.OpenAiChat,
            },
        ],
        DefaultProvider = "default",
    };

    private static LauncherSettings KeyedSettings(string reference) => new()
    {
        Providers =
        [
            new Provider
            {
                Name = "default",
                BaseUri = new Uri("https://api.default.com/v1"),
                DefaultProtocol = ProtocolKind.OpenAiChat,
                ApiKey = reference,
            },
        ],
        DefaultProvider = "default",
    };

    /// <summary>
    /// One flow with fakes on every new seam. Discovery defaults to a hit so
    /// a test that is not about availability is never mistaken for one, and
    /// <paramref name="tempDir"/> lets a test seed a config file into the
    /// same directory the flow's settings and backups live in. One
    /// clean-up covers everything.
    /// </summary>
    private static (LaunchFlow flow, string tempDir, string backupsDir) CreateGuiFlow(
        IHarnessAdapter? adapter = null,
        LauncherSettings? settings = null,
        ILaunchRunner? runner = null,
        ISecureKeyStore? keyStore = null,
        FakeGuiInstallDiscovery? discovery = null,
        FakeRunningInstanceDetector? detector = null,
        IConfirmationPrompt? prompt = null,
        string? tempDir = null)
    {
        tempDir ??= CreateTempDir();
        string settingsDir = Path.Combine(tempDir, "settings");
        Directory.CreateDirectory(settingsDir);
        string backupsDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(backupsDir);

        ISecureKeyStore effectiveKeyStore = keyStore ?? new FakeSecureKeyStore();
        SettingsStore settingsStore = new(settingsDir, effectiveKeyStore);
        settingsStore.Save(settings ?? DefaultSettings());

        LaunchFlow flow = new(
            settingsStore,
            new BackupService(backupsDir),
            runner ?? new RecordingLaunchRunner(),
            [adapter ?? new TestGuiHarnessAdapter()],
            effectiveKeyStore,
            discovery ?? new FakeGuiInstallDiscovery(found: true),
            detector ?? new FakeRunningInstanceDetector(),
            prompt ?? new FakeConfirmationPrompt(),
            new ProtocolEmissionPlanner(),
new FakeTerminalProbe(),
            QualificationDeps.Cache(tempDir),
            QualificationDeps.Qualifier,
            QualificationDeps.Lookup(tempDir), QualificationDeps.Validator,
            new ScriptedModelChoicePrompt(), new ApiKeyScrubList());
        return (flow, tempDir, backupsDir);
    }

    /// <summary>
    /// A GUI-shaped config file the adapter writes, seeded with known bytes
    /// so restore can be asserted byte-for-byte.
    /// </summary>
    private static string SeedConfigFile(string tempDir)
    {
        string configPath = Path.Combine(tempDir, "gui-config.toml");
        File.WriteAllText(configPath, ConfigOriginal);
        return configPath;
    }

    // --- Availability: discovery, not the CLI probe ---

    [Test]
    public async Task ExecuteAsync_gui_availability_comes_from_discovery_not_the_adapter_probe()
    {
        TestGuiHarnessAdapter adapter = new();
        (LaunchFlow flow, string tempDir, string backupsDir) = CreateGuiFlow(adapter: adapter);
        try
        {
            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("gui-agent", null, null, null, null, [], null)).ConfigureAwait(true);

            LaunchCompleted completed = (LaunchCompleted)outcome;
            await Assert.That(completed.Payload).IsEqualTo(new CompletedPayload.ExitStatus(7));
            // The adapter's own probe reports unavailable; reaching the
            // completed outcome proves discovery was the availability source.
            await Assert.That(adapter.AvailabilityProbed).IsFalse();
            await Assert.That(Directory.GetFiles(backupsDir, "*.json")).IsEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ExecuteAsync_exhausted_gui_discovery_refuses_as_unavailable()
    {
        (LaunchFlow flow, string tempDir, _) = CreateGuiFlow(
            discovery: new FakeGuiInstallDiscovery(found: false));
        try
        {
            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("gui-agent", null, null, null, null, [], null)).ConfigureAwait(true);

            LaunchRefused refused = (LaunchRefused)outcome;
            await Assert.That(refused.Kind).IsEqualTo(LaunchRefusalKind.HarnessUnavailable);
            // An exhausted search tells the user the installation hint.
            await Assert.That(refused.Message).Contains("<install hint>");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    // --- The --confirm-running misuse check ---

    [Test]
    public async Task ExecuteAsync_confirm_running_on_a_cli_harness_refuses_as_misuse()
    {
        FakeConfirmationPrompt prompt = new();
        (LaunchFlow flow, string tempDir, _) = CreateGuiFlow(
            new CliTestAdapter(),
            prompt: prompt);
        try
        {
            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("TestAgent", null, null, null, null, [], null, ConfirmRunning: true)).ConfigureAwait(true);

            LaunchRefused refused = (LaunchRefused)outcome;
            await Assert.That(refused.Kind).IsEqualTo(LaunchRefusalKind.ConfirmUnsupportedForHarness);
            await Assert.That(refused.Message).Contains("--confirm-running");
            // Misuse never reaches the prompt the flag assumes exists.
            await Assert.That(prompt.PromptedMessages).IsEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    // --- The live-instance confirmation chain ---

    [Test]
    public async Task ExecuteAsync_live_instance_declined_stops_as_unconfirmed_before_any_write()
    {
        string tempDir = CreateTempDir();
        try
        {
            string configPath = SeedConfigFile(tempDir);
            TestGuiHarnessAdapter adapter = new(
                supportedSurfaces: FileSurfaces,
                actions: [new ConfigFileWriteAction(configPath, ModifiedConfig)]);
            FakeConfirmationPrompt prompt = new(confirmed: false);
            RecordingLaunchRunner runner = new();
            (LaunchFlow flow, _, string backupsDir) = CreateGuiFlow(
                adapter: adapter,
                runner: runner,
                detector: new FakeRunningInstanceDetector(found: true),
                prompt: prompt,
                tempDir: tempDir);

            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("gui-agent", null, null, null, null, [], null)).ConfigureAwait(true);

            LaunchRefused refused = (LaunchRefused)outcome;
            await Assert.That(refused.Kind).IsEqualTo(LaunchRefusalKind.RunningInstanceUnconfirmed);
            await Assert.That(prompt.PromptedMessages).Count().IsEqualTo(1);
            // The composed question names the harness and states the hazard
            // (configuration applied to an open application), so the refusal
            // is diagnosable from the prompt text alone.
            await Assert.That(prompt.PromptedMessages[0]).Contains("GUI Test Agent");
            await Assert.That(prompt.PromptedMessages[0]).Contains("already running");
            // Stopped before anything ran or was written.
            await Assert.That(runner.RunCallCount).IsEqualTo(0);
            await Assert.That(runner.HandoffCallCount).IsEqualTo(0);
            await Assert.That(await File.ReadAllTextAsync(configPath).ConfigureAwait(true)).IsEqualTo(ConfigOriginal);
            await Assert.That(Directory.GetFiles(backupsDir, "*.json")).IsEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ExecuteAsync_live_instance_with_a_prompt_that_cannot_answer_stops_as_unconfirmed()
    {
        string tempDir = CreateTempDir();
        try
        {
            string configPath = SeedConfigFile(tempDir);
            TestGuiHarnessAdapter adapter = new(
                supportedSurfaces: FileSurfaces,
                actions: [new ConfigFileWriteAction(configPath, ModifiedConfig)]);
            UnanswerableConfirmationPrompt prompt = new();
            RecordingLaunchRunner runner = new();
            (LaunchFlow flow, _, string backupsDir) = CreateGuiFlow(
                adapter: adapter,
                runner: runner,
                detector: new FakeRunningInstanceDetector(found: true),
                prompt: prompt,
                tempDir: tempDir);

            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("gui-agent", null, null, null, null, [], null)).ConfigureAwait(true);

            // The non-interactive case is part of the refusal contract, not an
            // error: the terminal prompt declines without asking when no
            // interactive terminal can answer, and the flow maps that to the
            // same user-rectifiable refusal an explicit decline gets - the
            // seam is deliberately unable to tell the two apart.
            LaunchRefused refused = (LaunchRefused)outcome;
            await Assert.That(refused.Kind).IsEqualTo(LaunchRefusalKind.RunningInstanceUnconfirmed);
            await Assert.That(prompt.PromptedMessages).Count().IsEqualTo(1);
            await Assert.That(runner.RunCallCount).IsEqualTo(0);
            await Assert.That(runner.HandoffCallCount).IsEqualTo(0);
            await Assert.That(await File.ReadAllTextAsync(configPath).ConfigureAwait(true)).IsEqualTo(ConfigOriginal);
            await Assert.That(Directory.GetFiles(backupsDir, "*.json")).IsEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ExecuteAsync_live_instance_confirmed_prompt_proceeds()
    {
        FakeConfirmationPrompt prompt = new(confirmed: true);
        FakeRunningInstanceDetector detector = new(found: true);
        (LaunchFlow flow, string tempDir, _) = CreateGuiFlow(
            detector: detector,
            prompt: prompt);
        try
        {
            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("gui-agent", null, null, null, null, [], null)).ConfigureAwait(true);

            LaunchCompleted completed = (LaunchCompleted)outcome;
            await Assert.That(completed.Payload).IsEqualTo(new CompletedPayload.ExitStatus(7));
            await Assert.That(prompt.PromptedMessages).Count().IsEqualTo(1);
            // The detector was asked with the harness's declared names.
            await Assert.That(detector.LastRequestedNames).IsNotNull();
            await Assert.That(detector.LastRequestedNames.Contains("gui-agent-process", StringComparer.Ordinal)).IsTrue();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ExecuteAsync_confirm_running_override_skips_the_prompt_in_an_interactive_context()
    {
        FakeConfirmationPrompt prompt = new(confirmed: false);
        (LaunchFlow flow, string tempDir, _) = CreateGuiFlow(
            detector: new FakeRunningInstanceDetector(found: true),
            prompt: prompt);
        try
        {
            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("gui-agent", null, null, null, null, [], null, ConfirmRunning: true)).ConfigureAwait(true);

            LaunchCompleted completed = (LaunchCompleted)outcome;
            await Assert.That(completed.Payload).IsEqualTo(new CompletedPayload.ExitStatus(7));
            // The prompt was capable of answering - it would have declined -
            // yet never saw the question: the override skips it everywhere.
            await Assert.That(prompt.PromptedMessages).IsEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    // --- Declared-surface gating: keys and overrides ---

    [Test]
    public async Task ExecuteAsync_key_with_only_file_surfaces_refuses_as_gui_provider_unsupported()
    {
        FakeSecureKeyStore keyStore = new();
        keyStore.Seed("harness-shifter-key:default", "sk-keyed");
        TestGuiHarnessAdapter adapter = new(
            new HashSet<ConfigurationSurface> { ConfigurationSurface.Files });
        (LaunchFlow flow, string tempDir, string backupsDir) = CreateGuiFlow(
            adapter: adapter,
            KeyedSettings("harness-shifter-key:default"),
            keyStore: keyStore);
        try
        {
            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("gui-agent", null, null, null, null, [], null)).ConfigureAwait(true);

            LaunchRefused refused = (LaunchRefused)outcome;
            await Assert.That(refused.Kind).IsEqualTo(LaunchRefusalKind.GuiProviderUnsupported);
            // The message says why and how to proceed; it never leaks the key.
            await Assert.That(refused.Message).Contains("environment");
            await Assert.That(refused.Message.Contains("sk-keyed")).IsFalse();
            await Assert.That(Directory.GetFiles(backupsDir, "*.json")).IsEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ExecuteAsync_model_override_with_no_declared_surface_refuses_as_gui_provider_unsupported()
    {
        TestGuiHarnessAdapter adapter = new(
            new HashSet<ConfigurationSurface>());
        (LaunchFlow flow, string tempDir, string backupsDir) = CreateGuiFlow(adapter: adapter);
        try
        {
            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("gui-agent", null, null, null, "gpt-5", [], null)).ConfigureAwait(true);

            LaunchRefused refused = (LaunchRefused)outcome;
            await Assert.That(refused.Kind).IsEqualTo(LaunchRefusalKind.GuiProviderUnsupported);
            await Assert.That(refused.Message).Contains("override");
            await Assert.That(Directory.GetFiles(backupsDir, "*.json")).IsEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ExecuteAsync_declared_surfaces_filter_the_planned_actions()
    {
        string tempDir = CreateTempDir();
        try
        {
            string configPath = SeedConfigFile(tempDir);
            // The plan deliberately over-delivers: a file write and a flag
            // action, against a harness that declares only Files.
            TestGuiHarnessAdapter adapter = new(
                new HashSet<ConfigurationSurface> { ConfigurationSurface.Files },
                actions:
                [
                    new ConfigFileWriteAction(configPath, ModifiedConfig),
                    new CliArgumentAction("--model", "gpt-5"),
                ]);
            RecordingLaunchRunner runner = new();
            (LaunchFlow flow, _, string backupsDir) = CreateGuiFlow(
                adapter: adapter,
                runner: runner,
                tempDir: tempDir);

            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("gui-agent", null, null, null, null, [], null)).ConfigureAwait(true);

            LaunchCompleted completed = (LaunchCompleted)outcome;
            await Assert.That(completed.Payload).IsEqualTo(new CompletedPayload.ExitStatus(7));
            // The runner saw the plan after filtering: no flag action was
            // applied on an undeclared surface, while the declared file write ran and
            // was restored on exit.
            await Assert.That(runner.LastPlan).IsNotNull();
            await Assert.That(
                runner.LastPlan.ConfigurationActions.OfType<CliArgumentAction>()).IsEmpty();
            await Assert.That(
                    runner.LastPlan.ConfigurationActions.OfType<ConfigFileWriteAction>())
                .Count().IsEqualTo(1);
            await Assert.That(await File.ReadAllTextAsync(configPath).ConfigureAwait(true)).IsEqualTo(ConfigOriginal);
            await Assert.That(Directory.GetFiles(backupsDir, "*.json")).IsEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    // --- Mode dispatch and the completed payload per mode ---

    [Test]
    public async Task ExecuteAsync_persist_config_hands_off_and_carries_the_process_id()
    {
        string tempDir = CreateTempDir();
        try
        {
            string configPath = SeedConfigFile(tempDir);
            TestGuiHarnessAdapter adapter = new(
                supportedSurfaces: FileSurfaces,
                actions: [new ConfigFileWriteAction(configPath, ModifiedConfig)]);
            RecordingLaunchRunner runner = new();
            (LaunchFlow flow, _, string backupsDir) = CreateGuiFlow(
                adapter: adapter,
                runner: runner,
                tempDir: tempDir);

            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("gui-agent", null, null, null, null, ["config"], null)).ConfigureAwait(true);

            // Fire-and-forget: the handoff happened, the blocking run never
            // did, and the payload is the detached process id.
            LaunchCompleted completed = (LaunchCompleted)outcome;
            await Assert.That(completed.Payload).IsEqualTo(
                new CompletedPayload.HandedOff(HandedOffProcessId));
            await Assert.That(runner.HandoffCallCount).IsEqualTo(1);
            await Assert.That(runner.RunCallCount).IsEqualTo(0);
            // Persisting kept the write durable and consumed its marker.
            await Assert.That(await File.ReadAllTextAsync(configPath).ConfigureAwait(true)).IsEqualTo(ModifiedConfig);
            await Assert.That(Directory.GetFiles(backupsDir, "*.json")).IsEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ExecuteAsync_without_persist_blocks_and_restores_the_config()
    {
        string tempDir = CreateTempDir();
        try
        {
            string configPath = SeedConfigFile(tempDir);
            TestGuiHarnessAdapter adapter = new(
                supportedSurfaces: FileSurfaces,
                actions: [new ConfigFileWriteAction(configPath, ModifiedConfig)]);
            RecordingLaunchRunner runner = new();
            (LaunchFlow flow, _, string backupsDir) = CreateGuiFlow(
                adapter: adapter,
                runner: runner,
                tempDir: tempDir);

            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("gui-agent", null, null, null, null, [], null)).ConfigureAwait(true);

            // Blocking mode: the flow waited on the application, so the
            // payload is its exit status, and the finally restored.
            LaunchCompleted completed = (LaunchCompleted)outcome;
            await Assert.That(completed.Payload).IsEqualTo(new CompletedPayload.ExitStatus(7));
            await Assert.That(runner.RunCallCount).IsEqualTo(1);
            await Assert.That(runner.HandoffCallCount).IsEqualTo(0);
            // The blocking GUI wait has no timeout: the launch routed through
            // the runner's unbounded member, not the CLI's default bounded run.
            await Assert.That(runner.NoTimeoutRunCallCount).IsEqualTo(1);
            await Assert.That(await File.ReadAllTextAsync(configPath).ConfigureAwait(true)).IsEqualTo(ConfigOriginal);
            await Assert.That(Directory.GetFiles(backupsDir, "*.json")).IsEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ExecuteAsync_blocking_gui_launch_is_exempt_from_the_stored_capture_cap()
    {
        LauncherSettings settings = DefaultSettings() with { MaxCapturedOutputBytes = 1_048_576 };
        RecordingLaunchRunner runner = new();
        (LaunchFlow flow, string tempDir, _) = CreateGuiFlow(settings: settings, runner: runner);
        try
        {
            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("gui-agent", null, null, null, null, [], null)).ConfigureAwait(true);

            LaunchCompleted completed = (LaunchCompleted)outcome;
            await Assert.That(completed.Payload).IsEqualTo(new CompletedPayload.ExitStatus(7));
            await Assert.That(runner.NoTimeoutRunCallCount).IsEqualTo(1);
            // A stored cap governs CLI capture only; the GUI plan is unbounded.
            await Assert.That(runner.LastPlan).IsNotNull();
            await Assert.That(runner.LastPlan!.BufferedOutputCap).IsNull();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ExecuteAsync_runner_fault_on_the_blocking_gui_path_still_restores()
    {
        string tempDir = CreateTempDir();
        try
        {
            string configPath = SeedConfigFile(tempDir);
            TestGuiHarnessAdapter adapter = new(
                supportedSurfaces: FileSurfaces,
                actions: [new ConfigFileWriteAction(configPath, ModifiedConfig)]);
            RecordingLaunchRunner runner = new()
            {
                RunFault = new InvalidOperationException("gui runner exploded")
            };
            (LaunchFlow flow, _, _) = CreateGuiFlow(
                adapter: adapter,
                runner: runner,
                tempDir: tempDir);

            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("gui-agent", null, null, null, null, [], null)).ConfigureAwait(true);

            // The restore guarantee is unchanged across the new branches:
            // the fault folds to the terminal failure, never leaks as an
            // exception, and the finally still restored.
            LaunchFailed failed = (LaunchFailed)outcome;
            await Assert.That(failed.Kind).IsEqualTo(LaunchFailureKind.Unexpected);
            await Assert.That(await File.ReadAllTextAsync(configPath).ConfigureAwait(true)).IsEqualTo(ConfigOriginal);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ExecuteAsync_handoff_fault_on_the_persisting_gui_path_folds_to_failure()
    {
        string tempDir = CreateTempDir();
        try
        {
            string configPath = SeedConfigFile(tempDir);
            TestGuiHarnessAdapter adapter = new(
                supportedSurfaces: FileSurfaces,
                actions: [new ConfigFileWriteAction(configPath, ModifiedConfig)]);
            RecordingLaunchRunner runner = new()
            {
                HandoffFault = new InvalidOperationException("gui handoff exploded")
            };
            (LaunchFlow flow, _, string backupsDir) = CreateGuiFlow(
                adapter: adapter,
                runner: runner,
                tempDir: tempDir);

            LaunchOutcome outcome = await flow.ExecuteAsync(
                new LaunchRequest("gui-agent", null, null, null, null, ["config"], null)).ConfigureAwait(true);

            // A detached start that never started folds like every other
            // runner fault: one typed failure, no leaked exception. The
            // persist path opted out of the restore, so the write that was applied
            // stays durable and its backup marker is consumed rather than
            // replayed - no half-restored state is left behind either way.
            LaunchFailed failed = (LaunchFailed)outcome;
            await Assert.That(failed.Kind).IsEqualTo(LaunchFailureKind.Unexpected);
            await Assert.That(runner.HandoffCallCount).IsEqualTo(1);
            await Assert.That(runner.RunCallCount).IsEqualTo(0);
            await Assert.That(await File.ReadAllTextAsync(configPath).ConfigureAwait(true)).IsEqualTo(ModifiedConfig);
            await Assert.That(Directory.GetFiles(backupsDir, "*.json")).IsEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    // --- Fakes for this suite ---

    /// <summary>
    /// Kind=Gui stand-in: its availability probe deliberately reports
    /// unavailable so a completed launch proves discovery was consulted
    /// instead, and its plan is whatever the test asked for.
    /// </summary>
    private sealed class TestGuiHarnessAdapter : IHarnessAdapter
    {
        private readonly ConfigurationAction[] _actions;

        public HarnessMetadata Metadata { get; }

        public bool AvailabilityProbed { get; private set; }

        public TestGuiHarnessAdapter(
            IReadOnlySet<ConfigurationSurface>? supportedSurfaces = null,
            IReadOnlyList<string>? instanceProcessNames = null,
            ConfigurationAction[]? actions = null)
        {
            _actions = actions ?? [];
            Metadata = new HarnessMetadata(
                "GUI Test Agent",
                "gui-agent",
                [],
                HarnessKind.Gui,
                RequiresModel: false,
                InstallHint: "<install hint>",
                DetectionCommand: "N/A",
                [],
                AllProtocols,
                supportedSurfaces ?? new HashSet<ConfigurationSurface>
                {
                    ConfigurationSurface.Environment,
                },
                instanceProcessNames ?? ["gui-agent-process"]);
        }

        public Task<AvailabilityResult> IsAvailableAsync(CancellationToken cancellationToken = default)
        {
            AvailabilityProbed = true;
            return Task.FromResult(AvailabilityResult.Absent);
        }

        public Task<LaunchPlan> PlanLaunchAsync(
            ResolvedLaunch request, CancellationToken cancellationToken = default)
        {
            ProcessConfiguration config = new("gui-app")
            {
                WorkingDirectoryPath = request.WorkingDirectory,
                OutputRedirection = true,
            };
            return Task.FromResult(new LaunchPlan(config, _actions));
        }
    }

    /// <summary>
    /// Kind=Cli stand-in for the misuse check: a plain available CLI harness
    /// that must never see <c>--confirm-running</c> accepted.
    /// </summary>
    private sealed class CliTestAdapter : IHarnessAdapter
    {
        public HarnessMetadata Metadata { get; } = new(
            "CLI Test Agent",
            "TestAgent",
            [],
            HarnessKind.Cli,
            RequiresModel: false,
            InstallHint: "N/A",
            DetectionCommand: "TestAgent --version",
            [],
            AllProtocols,
            new HashSet<ConfigurationSurface>(),
            []);

        public Task<AvailabilityResult> IsAvailableAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(AvailabilityResult.Found);
        }

        public Task<LaunchPlan> PlanLaunchAsync(
            ResolvedLaunch request, CancellationToken cancellationToken = default)
        {
            ProcessConfiguration config = new("test")
            {
                WorkingDirectoryPath = request.WorkingDirectory,
                OutputRedirection = true,
            };
            return Task.FromResult(new LaunchPlan(config, []));
        }
    }

    /// <summary>
    /// The prompt as a non-interactive context implements it: it presents
    /// the question - it received it - but nothing can answer, so it
    /// reports the same decline the contract defines for an unanswerable
    /// prompt, without ever consulting a scripted answer.
    /// </summary>
    private sealed class UnanswerableConfirmationPrompt : IConfirmationPrompt
    {
        public List<string> PromptedMessages { get; } = [];

        public Task<bool> ConfirmAsync(string message, CancellationToken cancellationToken = default)
        {
            PromptedMessages.Add(message);
            return Task.FromResult(false);
        }
    }

    /// <summary>
    /// The runner fake this suite observes: a fixed blocking exit status, a
    /// fixed handoff pid, per-mode call counts, the plan it was handed, and
    /// an optional fault per mode for the restore paths. The two blocking
    /// members share one core - counted together in RunCallCount, with
    /// NoTimeoutRunCallCount pinning which member the flow routed to.
    /// </summary>
    private sealed class RecordingLaunchRunner : ILaunchRunner
    {
        public int RunCallCount { get; private set; }

        public int NoTimeoutRunCallCount { get; private set; }

        public int HandoffCallCount { get; private set; }

        public LaunchPlan? LastPlan { get; private set; }

        public Exception? RunFault { get; set; }

        public Exception? HandoffFault { get; set; }

        public Task<int> RunWithoutTimeoutAsync(LaunchPlan plan, CancellationToken cancellationToken = default)
        {
            return BlockingRunCoreAsync(plan, noTimeoutMember: true);
        }

        public Task<int> RunInteractiveAsync(LaunchPlan plan, CancellationToken cancellationToken = default)
        {
            return BlockingRunCoreAsync(plan, noTimeoutMember: false);
        }

        public int Handoff(LaunchPlan plan)
        {
            HandoffCallCount++;
            LastPlan = plan;
            if (HandoffFault is not null)
            {
                throw HandoffFault;
            }

            return HandedOffProcessId;
        }

        private async Task<int> BlockingRunCoreAsync(LaunchPlan plan, bool noTimeoutMember)
        {
            RunCallCount++;
            if (noTimeoutMember)
            {
                NoTimeoutRunCallCount++;
            }

            LastPlan = plan;
            if (RunFault is not null)
            {
                throw RunFault;
            }

            return 7;
        }
    }
}