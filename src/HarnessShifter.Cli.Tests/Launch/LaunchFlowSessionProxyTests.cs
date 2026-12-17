using CliInvoke.Core;
using HarnessShifter.Cli.Tests.Fakes;
using HarnessShifter.Core.Adapters;
using HarnessShifter.Core.Adapters.Abstractions;
using HarnessShifter.Core.Configuration;
using HarnessShifter.Core.Execution.Abstractions;
using HarnessShifter.Core.Launch;
using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Providers.Abstractions;
using HarnessShifter.Core.Providers.Models;
using HarnessShifter.Core.Settings;
using HarnessShifter.Core.Settings.Security;
using HarnessShifter.Core.Sessions;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.Cli.Tests.Launch;

/// <summary>
/// The launch flow's proxy gate: when a stored provider names a session
/// header the adapter plans against the proxy base, and when it does not the
/// plan stays byte for byte as before. All collaborators are fakes.
/// </summary>
public class LaunchFlowSessionProxyTests
{
    private const string RealEndpoint = "https://api.default.com/v1";

    [Test]
    public async Task ExecuteAsync_with_a_session_header_redirects_the_base_url_to_the_proxy()
    {
        string tempDir = Directory.CreateTempSubdirectory("hshifter-proxy-flow-").FullName;
        try
        {
            List<(string Target, string Protocol, string Header)> requests = [];
            SessionProxyLauncher proxyLauncher = ProxyLauncher(tempDir, available: true, requests);
            (LaunchFlow flow, RecordingRunner runner, _, _) = CreateFlow(
                tempDir, SettingsWithHeader("X-Session-Id"), proxyLauncher);

            (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
                flow.ExecuteAsync(new LaunchRequest("TestAgent", null, null, null, null, [], null)))
                .ConfigureAwait(true);

            await Assert.That(outcome).IsTypeOf<LaunchCompleted>();
            await Assert.That(runner.LastPlan!.Process.EnvironmentVariables!["OPENAI_BASE_URL"])
                .IsEqualTo("http://127.0.0.1:43210");
            await Assert.That(requests).Count().IsEqualTo(1);
            await Assert.That(requests[0].Target).IsEqualTo(RealEndpoint);
            await Assert.That(requests[0].Protocol).IsEqualTo("openai-chat");
            await Assert.That(requests[0].Header).IsEqualTo("X-Session-Id");
            await Assert.That(error).Contains("Session proxy: http://127.0.0.1:43210/ -> " + RealEndpoint);
            // An engaged proxy sends the header, so the diagnostic must not
            // claim the launch leaves it unsent.
            await Assert.That(error).Contains("The configured session header is sent by the Session Proxy");
            await Assert.That(error.Contains("this launch does not send the header")).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ExecuteAsync_without_a_session_header_does_not_engage_the_proxy()
    {
        string tempDir = Directory.CreateTempSubdirectory("hshifter-proxy-flow-").FullName;
        try
        {
            int starts = 0;
            SessionProxyLauncher proxyLauncher = ProxyLauncher(
                tempDir,
                available: true,
                null,
                _ => starts++);
            (LaunchFlow flow, RecordingRunner runner, _, _) = CreateFlow(
                tempDir, DefaultSettings(), proxyLauncher);

            (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
                flow.ExecuteAsync(new LaunchRequest("TestAgent", null, null, null, null, [], null)))
                .ConfigureAwait(true);

            await Assert.That(outcome).IsTypeOf<LaunchCompleted>();
            await Assert.That(runner.LastPlan!.Process.EnvironmentVariables!["OPENAI_BASE_URL"])
                .IsEqualTo(RealEndpoint);
            await Assert.That(starts).IsEqualTo(0);
            await Assert.That(error.Contains("Session proxy")).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ExecuteAsync_with_an_invalid_session_header_does_not_engage_the_proxy()
    {
        string tempDir = Directory.CreateTempSubdirectory("hshifter-proxy-flow-").FullName;
        try
        {
            int starts = 0;
            SessionProxyLauncher proxyLauncher = ProxyLauncher(
                tempDir,
                available: true,
                null,
                _ => starts++);
            (LaunchFlow flow, RecordingRunner runner, _, _) = CreateFlow(
                tempDir, SettingsWithHeader("X Bad:Header\nInjected"), proxyLauncher);

            (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
                flow.ExecuteAsync(new LaunchRequest("TestAgent", null, null, null, null, [], null)))
                .ConfigureAwait(true);

            await Assert.That(outcome).IsTypeOf<LaunchCompleted>();
            await Assert.That(runner.LastPlan!.Process.EnvironmentVariables!["OPENAI_BASE_URL"])
                .IsEqualTo(RealEndpoint);
            await Assert.That(starts).IsEqualTo(0);
            await Assert.That(error).Contains("Ignoring invalid configured session header name");
            await Assert.That(error.Contains("Session proxy")).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ExecuteAsync_when_no_proxy_is_available_continues_against_the_real_endpoint()
    {
        string tempDir = Directory.CreateTempSubdirectory("hshifter-proxy-flow-").FullName;
        try
        {
            SessionProxyLauncher proxyLauncher = ProxyLauncher(tempDir, available: false, null);
            (LaunchFlow flow, RecordingRunner runner, _, _) = CreateFlow(
                tempDir, SettingsWithHeader("X-Session-Id"), proxyLauncher);

            (LaunchOutcome outcome, string error) = await ConsoleErrorCapture.RunAsync(() =>
                flow.ExecuteAsync(new LaunchRequest("TestAgent", null, null, null, null, [], null)))
                .ConfigureAwait(true);

            await Assert.That(outcome).IsTypeOf<LaunchCompleted>();
            await Assert.That(runner.LastPlan!.Process.EnvironmentVariables!["OPENAI_BASE_URL"])
                .IsEqualTo(RealEndpoint);
            await Assert.That(error).Contains("Session proxy could not be started");
            await Assert.That(error).Contains("continuing without it");
            // With no proxy engaged the harness still sends nothing, so the
            // direct-fallback note applies rather than the proxy-sent one.
            await Assert.That(error).Contains(
                "Harness-side session consultation is future work; this launch does not send the header.");
            await Assert.That(error.Contains("sent by the Session Proxy")).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    private static LauncherSettings DefaultSettings() => new()
    {
        Providers =
        [
            new Provider
            {
                Name = "default",
                BaseUri = new Uri(RealEndpoint + "/"),
                DefaultProtocol = ProtocolKind.OpenAiChat,
            },
        ],
        DefaultProvider = "default",
    };

    private static LauncherSettings SettingsWithHeader(string header) => DefaultSettings() with
    {
        Providers =
        [
            new Provider
            {
                Name = "default",
                BaseUri = new Uri(RealEndpoint + "/"),
                DefaultProtocol = ProtocolKind.OpenAiChat,
                SessionHeader = header,
            },
        ],
    };

    private static SessionProxyLauncher ProxyLauncher(
        string directory,
        bool available,
        List<(string Target, string Protocol, string Header)>? requests,
        Action<ProcessConfiguration>? onStart = null) => new(
        directory,
        processStarter: configuration =>
        {
            onStart?.Invoke(configuration);
            return 9;
        },
        healthProbe: (entry, _) =>
        {
            requests?.Add((entry.TargetEndpoint, entry.Protocol, entry.HeaderName));
            return Task.FromResult(available
                ? new ProxyHealthPayload(
                    "ok",
                    ProxySettings.HealthServiceIdentifier,
                    SessionServiceVersion.Current,
                    entry.TargetEndpoint,
                    entry.Protocol,
                    entry.HeaderName,
                    entry.Port,
                    ProxyOrigin.Launcher)
                : null);
        },
        portAllocator: () => 43210,
        startupTimeout: TimeSpan.Zero);

    private static (LaunchFlow Flow, RecordingRunner Runner, RecordingAdapter Adapter, string TempDir)
        CreateFlow(string tempDir, LauncherSettings settings, SessionProxyLauncher proxyLauncher)
    {
        string settingsDir = Path.Combine(tempDir, "settings");
        string backupsDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(settingsDir);
        Directory.CreateDirectory(backupsDir);
        FakeSecureKeyStore keyStore = new();
        SettingsStore settingsStore = new(settingsDir, keyStore);
        settingsStore.Save(settings);
        RecordingRunner runner = new();
        RecordingAdapter adapter = new();
        SessionServiceLauncher serviceLauncher = new(
            tempDir,
            processStarter: _ => 8,
            healthProbe: (_, _) => Task.FromResult(true));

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
            QualificationDeps.Cache(tempDir),
            QualificationDeps.Qualifier,
            QualificationDeps.Lookup(tempDir),
            QualificationDeps.Validator,
            new ScriptedModelChoicePrompt(),
            new ApiKeyScrubList(),
            serviceLauncher,
            proxyLauncher);
        return (flow, runner, adapter, tempDir);
    }

    private sealed class RecordingRunner : ILaunchRunner
    {
        public LaunchPlan? LastPlan { get; private set; }

        public Task<int> RunAsync(LaunchPlan plan, CancellationToken cancellationToken = default)
        {
            LastPlan = plan;
            return Task.FromResult(0);
        }

        public Task<int> RunWithoutTimeoutAsync(LaunchPlan plan, CancellationToken cancellationToken = default) =>
            RunAsync(plan, cancellationToken);

        public Task<int> RunInteractiveAsync(LaunchPlan plan, CancellationToken cancellationToken = default) =>
            RunAsync(plan, cancellationToken);

        public int Handoff(LaunchPlan plan)
        {
            LastPlan = plan;
            return 0;
        }
    }

    private sealed class RecordingAdapter : IHarnessAdapter
    {
        public HarnessMetadata Metadata { get; } = new(
            "TestAgent",
            "TestAgent",
            [],
            HarnessKind.Cli,
            RequiresModel: false,
            "<install hint>",
            "TestAgent --version",
            [],
            new HashSet<ProtocolKind>
            {
                ProtocolKind.OpenAiChat,
                ProtocolKind.OpenAiResponses,
                ProtocolKind.Anthropic,
            },
            new HashSet<ConfigurationSurface>(EqualityComparer<ConfigurationSurface>.Default),
            []);

        public Task<AvailabilityResult> IsAvailableAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(AvailabilityResult.Found);

        public Task<LaunchPlan> PlanLaunchAsync(ResolvedLaunch request, CancellationToken cancellationToken = default)
        {
            ProtocolEmission emission = request.Launch switch
            {
                LaunchResolution.ProviderCase provider =>
                    request.EmissionPlanner.Plan(provider.Protocol, provider.BaseUri),
                LaunchResolution.AdHocCase adHoc =>
                    request.EmissionPlanner.Plan(adHoc.Protocol, adHoc.BaseUri),
                _ => throw new InvalidOperationException("unexpected launch resolution"),
            };
            ProcessConfiguration process = new("test")
            {
                Arguments = "run",
                WorkingDirectoryPath = request.WorkingDirectory,
                OutputRedirection = true,
                EnvironmentVariables = new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    [emission.BaseUrlVariable] = emission.BaseUrlValue,
                },
            };
            return Task.FromResult(new LaunchPlan(process, []));
        }
    }
}
