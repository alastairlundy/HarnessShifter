using System.CommandLine;
using HarnessShifter.Cli.Commands;
using HarnessShifter.Cli.Models;
using HarnessShifter.Cli.Tests.Fakes;
using HarnessShifter.Core.Configuration;
using HarnessShifter.Core.Execution.Abstractions;
using HarnessShifter.Core.Launch;
using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Providers.Models;
using HarnessShifter.Core.Settings;

namespace HarnessShifter.Cli.Tests.Commands;

public class SessionProxyVerbTests
{
    [Test]
    public async Task Root_registers_the_session_proxy_group_with_identifiers_only()
    {
        (RootCommand root, string tempDir) = CreateRoot();
        try
        {
            Command group = root.Subcommands.Single(
                command => string.Equals(command.Name, "session-proxy", StringComparison.Ordinal));
            IReadOnlyList<string> verbs = group.Subcommands.Select(command => command.Name).ToList();
            await Assert.That(verbs).IsEquivalentTo(["start", "stop"]);
            await Assert.That(group.Description).Contains("Session Proxy", StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Bare_group_returns_a_usage_error()
    {
        (RootCommand root, string tempDir) = CreateRoot();
        try
        {
            (int exitCode, string error) = await ConsoleErrorCapture.RunAsync(
                () => root.Parse("session-proxy").InvokeAsync()).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
            await Assert.That(error).Contains("session-proxy start", StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Group_help_lists_the_start_and_stop_verbs()
    {
        (RootCommand root, string tempDir) = CreateRoot();
        try
        {
            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(
                () => Task.FromResult(root.Parse("session-proxy --help").Invoke())).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("start", StringComparison.Ordinal);
            await Assert.That(output).Contains("stop", StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task No_exit_code_was_added_for_the_verbs()
    {
        int[] codes = Enum.GetValues<LaunchExitCode>().Select(value => (int)value).Order().ToArray();

        await Assert.That(codes).IsEquivalentTo([0, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14]);
    }

    private static (RootCommand Root, string TempDir) CreateRoot()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-proxyverb-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string settingsDir = Path.Combine(tempDir, "settings");
        string backupsDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(settingsDir);
        Directory.CreateDirectory(backupsDir);

        SettingsStore settingsStore = new(settingsDir, new FakeSecureKeyStore());
        LaunchOrchestrator orchestrator = new(new LaunchFlow(
            settingsStore,
            new BackupService(backupsDir),
            new RefuseToLaunchRunner(),
            [],
            new FakeSecureKeyStore(),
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
            new ApiKeyScrubList()));

        RootCommand root = RootCommandFactory.Create(
            orchestrator,
            _ => Task.FromResult(0),
            [],
            settingsStore,
            new FakeSecureKeyStore());
        return (root, tempDir);
    }

    private sealed class RefuseToLaunchRunner : ILaunchRunner
    {
        public Task<int> RunAsync(LaunchPlan plan, CancellationToken cancellationToken = default) =>
            Task.FromResult(1);

        public Task<int> RunWithoutTimeoutAsync(LaunchPlan plan, CancellationToken cancellationToken = default) =>
            Task.FromResult(1);

        public Task<int> RunInteractiveAsync(LaunchPlan plan, CancellationToken cancellationToken = default) =>
            Task.FromResult(1);

        public int Handoff(LaunchPlan plan) => 1;
    }
}
