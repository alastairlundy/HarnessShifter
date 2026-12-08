using System.CommandLine;
using System.Reflection;
using HarnessShifter.Cli.Commands;
using HarnessShifter.Cli.Tests.Fakes;
using HarnessShifter.Core.Configuration;
using HarnessShifter.Core.Execution.Abstractions;
using HarnessShifter.Core.Launch;
using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Providers.Models;
using HarnessShifter.Core.Settings;

namespace HarnessShifter.Cli.Tests.Commands;

/// <summary>
/// `--version` is the field-identification seam: a bug report names its build
/// with it and the release smoke test executes it, so it must report the
/// pinned assembly informational version, exit 0, and never the
/// settings schemaVersion - different concepts, different surfaces. The flag
/// is driven through the real root command so the wiring itself is under
/// test, not a lookalike constructed by this suite.
/// </summary>
public class VersionFlagTests
{
    /// <summary>Exit code the stub wizard returns, so a wizard run is visible.</summary>
    private const int WizardExitCode = 42;

    private static (RootCommand Root, string TempDir, Func<bool> WizardCalled) CreateRoot()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-version-test-{Guid.NewGuid():N}");
        string settingsDir = Path.Combine(tempDir, "settings");
        Directory.CreateDirectory(settingsDir);
        string backupsDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(backupsDir);

        SettingsStore settingsStore = new SettingsStore(settingsDir, new FakeSecureKeyStore());
        BackupService backupService = new BackupService(backupsDir);
        LaunchOrchestrator orchestrator = new LaunchOrchestrator(
            new LaunchFlow(
                settingsStore,
                backupService,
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
                QualificationDeps.Lookup(tempDir), QualificationDeps.Validator,
                new ScriptedModelChoicePrompt(), new ApiKeyScrubList()));
        bool wizardCalled = false;
        RootCommand root = RootCommandFactory.Create(
            orchestrator,
            _ =>
            {
                wizardCalled = true;
                return Task.FromResult(WizardExitCode);
            },
            [],
            settingsStore,
            new FakeSecureKeyStore());

        return (root, tempDir, () => wizardCalled);
    }

    [Test]
    public async Task Version_flag_prints_the_assembly_informational_version_and_exits_zero()
    {
        (RootCommand root, string tempDir, Func<bool> wizardCalled) = CreateRoot();
        try
        {
            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(
                () => Task.FromResult(root.Parse("--version").Invoke())).ConfigureAwait(true);

            // Independent oracle: the attribute the build stamped on the
            // assembly from the csproj <Version>, not the value the factory
            // exposes. Whole-stream equality is forbidden here - Console.Out
            // is process-global and the capture gate only serializes tests
            // that capture, so a parallel test's output can land in the
            // window (see ConsoleOutputCapture). The version must still be
            // its own exact line, exactly once: a foreign line carrying the
            // settings schemaVersion or wizard text never matches, and the
            // flag printing anything other than the bare pin fails.
            string expected = typeof(RootCommandFactory).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
            string[] lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(lines).Contains(expected);
            await Assert.That(lines.Count(line => string.Equals(line, expected, StringComparison.Ordinal))).IsEqualTo(1);
            await Assert.That(wizardCalled()).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Informational_version_carries_the_pinned_version()
    {
        // The csproj pins Version, AssemblyVersion, and FileVersion to the same
        // value, and that pin is the whole informational version: SourceLink's
        // "+<sha>" suffix is switched off by
        // IncludeSourceRevisionInInformationalVersion=false, so exact equality
        // (not StartsWith) is the contract - any build metadata creeping back
        // onto the flag's output fails here. The oracle is the assembly's
        // AssemblyVersion - stamped from the same pin, but a different
        // attribute - so the check never needs editing on a version bump and
        // the two pins cannot silently drift apart. ToString(3) drops the
        // revision the compiler pads the four-part AssemblyVersion with.
        string assemblyVersion = typeof(RootCommandFactory).Assembly
            .GetName().Version!.ToString(3);
        await Assert.That(RootCommandFactory.InformationalVersion).IsEqualTo(assemblyVersion);
    }

    [Test]
    public async Task Version_flag_reports_not_the_settings_schema_version()
    {
        // Non-conflation guard: schemaVersion describes the settings
        // file's shape and belongs to `config get`; the assembly version is
        // the build's identity. They must never converge.
        string schemaVersion = LauncherSettings.CurrentSchemaVersion.ToString();
        await Assert.That(RootCommandFactory.InformationalVersion).IsNotEqualTo(schemaVersion);
    }

    [Test]
    public async Task Bare_invocation_still_runs_the_wizard()
    {
        // Regression guard for the wiring this suite now owns: moving the root
        // action into RootCommandFactory must not lose the no-args wizard
        // entry point that `--version` short-circuits.
        (RootCommand root, string tempDir, Func<bool> wizardCalled) = CreateRoot();
        try
        {
            int previous = ConsoleErrorCapture.Depth.Value;
            bool ownsGate = previous == 0;
            ConsoleErrorCapture.Depth.Value = previous + 1;
            if (ownsGate)
            {
                await ConsoleErrorCapture.Gate.WaitAsync().ConfigureAwait(true);
            }
            int exitCode;
            try
            {
                exitCode = await root.Parse([]).InvokeAsync().ConfigureAwait(true);
            }
            finally
            {
                if (ownsGate)
                {
                    ConsoleErrorCapture.Gate.Release();
                }
                ConsoleErrorCapture.Depth.Value = previous;
            }

            await Assert.That(exitCode).IsEqualTo(WizardExitCode);
            await Assert.That(wizardCalled()).IsTrue();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    private sealed class RefuseToLaunchRunner : ILaunchRunner
    {
        public Task<int> RunAsync(LaunchPlan plan, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("The version flag must never reach the launch runner.");
        }

        public Task<int> RunWithoutTimeoutAsync(LaunchPlan plan, CancellationToken cancellationToken = default)
        {
            return RunAsync(plan, cancellationToken);
        }

        public Task<int> RunInteractiveAsync(LaunchPlan plan, CancellationToken cancellationToken = default)
        {
            return RunAsync(plan, cancellationToken);
        }

        public int Handoff(LaunchPlan plan)
        {
            throw new InvalidOperationException("The version flag must never reach the launch runner.");
        }
    }
}
