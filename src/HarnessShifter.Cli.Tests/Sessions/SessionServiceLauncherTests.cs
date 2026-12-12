using System.Reflection;
using CliInvoke.Core;
using HarnessShifter.Core.Sessions;
using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.Cli.Tests.Sessions;

public class SessionServiceLauncherTests
{
    [Test]
    public async Task EnsureRunningAsync_starts_a_detached_process_when_health_fails()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-session-launcher-").FullName;
        ProcessConfiguration? started = null;
        SessionServiceLauncher launcher = new(
            directory,
            processStarter: configuration =>
            {
                started = configuration;
                return 4321;
            },
            healthProbe: (_, _) => Task.FromResult(false),
            startupTimeout: TimeSpan.FromMilliseconds(200),
            startupPollInterval: TimeSpan.FromMilliseconds(10));

        try
        {
            bool running = await launcher.EnsureRunningAsync().ConfigureAwait(true);

            // The fake service never answers, so the start is reported as
            // not running (without throwing) after the startup timeout.
            await Assert.That(running).IsFalse();
            await Assert.That(started).IsNotNull();
            await Assert.That(started!.TargetFilePath)
                .IsEqualTo(OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh");
            await Assert.That(started.OutputRedirection).IsFalse();
            string commandLine = started.Arguments + " " + string.Join(' ', started.ArgumentList);
            await Assert.That(commandLine.Contains(SessionServiceLauncher.ServiceExecutableName, StringComparison.Ordinal)).IsTrue();
            await Assert.That(commandLine.Contains("--urls", StringComparison.Ordinal)).IsTrue();
            await Assert.That(commandLine.Contains("http://127.0.0.1:8420", StringComparison.Ordinal)).IsTrue();
            string nullDevice = OperatingSystem.IsWindows() ? ">NUL 2>&1 <NUL" : "</dev/null >/dev/null 2>&1";
            await Assert.That(commandLine.Contains(nullDevice, StringComparison.Ordinal)).IsTrue();
            if (OperatingSystem.IsWindows())
            {
                // The outer quote pair keeps a path containing parentheses
                // intact through cmd.exe /c quote stripping.
                await Assert.That(commandLine.StartsWith("/c \"\"", StringComparison.Ordinal)).IsTrue();
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task EnsureRunningAsync_reuses_a_live_instance_without_starting_a_process()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-session-launcher-").FullName;
        int starts = 0;
        SessionServiceLauncher launcher = new(
            directory,
            processStarter: _ =>
            {
                starts++;
                return 4321;
            },
            healthProbe: (_, _) => Task.FromResult(true));

        try
        {
            await launcher.EnsureRunningAsync().ConfigureAwait(true);

            await Assert.That(starts).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task EnsureRunningAsync_does_not_stop_a_service_it_started()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-session-launcher-").FullName;
        int starts = 0;
        bool answering = false;
        SessionServiceLauncher launcher = new(
            directory,
            processStarter: _ =>
            {
                starts++;
                answering = true;
                return 4321;
            },
            healthProbe: (_, _) => Task.FromResult(answering));

        try
        {
            bool first = await launcher.EnsureRunningAsync().ConfigureAwait(true);
            bool second = await launcher.EnsureRunningAsync().ConfigureAwait(true);

            await Assert.That(first).IsTrue();
            await Assert.That(second).IsTrue();
            await Assert.That(starts).IsEqualTo(1);
            await Assert.That(typeof(SessionServiceLauncher)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Any(method => method.Name.Contains("Stop", StringComparison.Ordinal)
                    || method.Name.Contains("Kill", StringComparison.Ordinal))).IsFalse();
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task EnsureRunningAsync_reports_false_instead_of_throwing_when_the_executable_is_missing()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-session-launcher-").FullName;
        SessionServiceLauncher launcher = new(
            directory,
            processStarter: _ => throw new System.ComponentModel.Win32Exception("No such file or directory"),
            healthProbe: (_, _) => Task.FromResult(false));

        try
        {
            bool running = await launcher.EnsureRunningAsync().ConfigureAwait(true);

            await Assert.That(running).IsFalse();
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task BaseUri_and_health_probe_use_the_configured_port()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-session-launcher-").FullName;
        File.WriteAllText(Path.Combine(directory, "hshifter-sessionid-manager.json"), """{"listenPort":9123}""");
        Uri? probed = null;
        SessionServiceLauncher launcher = new(
            directory,
            processStarter: _ => 4321,
            healthProbe: (uri, _) =>
            {
                probed = uri;
                return Task.FromResult(true);
            });

        try
        {
            await launcher.EnsureRunningAsync().ConfigureAwait(true);

            await Assert.That(launcher.BaseUri.ToString()).IsEqualTo("http://127.0.0.1:9123/");
            await Assert.That(probed?.ToString()).IsEqualTo("http://127.0.0.1:9123/health");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task BaseUri_falls_back_to_the_default_port_on_a_bad_config_file()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-session-launcher-").FullName;
        File.WriteAllText(Path.Combine(directory, "hshifter-sessionid-manager.json"), "{not json");

        try
        {
            SessionServiceLauncher launcher = new(directory);

            await Assert.That(launcher.BaseUri.ToString()).IsEqualTo("http://127.0.0.1:8420/");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task Health_payload_with_the_current_service_and_version_is_reused()
    {
        string body = HealthPayload(SessionServiceVersion.Current);

        await Assert.That(SessionServiceLauncher.IsExpectedHealthPayload(body)).IsTrue();
    }

    [Test]
    public async Task Health_payload_from_another_version_is_not_reused()
    {
        string body = HealthPayload("0.0.0");

        await Assert.That(SessionServiceLauncher.IsExpectedHealthPayload(body)).IsFalse();
    }

    [Test]
    public async Task Health_payload_without_a_version_is_not_reused()
    {
        const string Body = """{"status":"ok","service":"hshifter-sessionid-manager"}""";

        await Assert.That(SessionServiceLauncher.IsExpectedHealthPayload(Body)).IsFalse();
    }

    [Test]
    public async Task Health_payload_from_a_foreign_service_is_not_reused()
    {
        string body = HealthPayload(SessionServiceVersion.Current)
            .Replace(ServiceSettings.HealthServiceIdentifier, "something-else", StringComparison.Ordinal);

        await Assert.That(SessionServiceLauncher.IsExpectedHealthPayload(body)).IsFalse();
    }

    [Test]
    public async Task Malformed_health_payload_is_not_reused()
    {
        await Assert.That(SessionServiceLauncher.IsExpectedHealthPayload("{not json")).IsFalse();
    }

    private static string HealthPayload(string version) =>
        $$"""{"status":"ok","service":"hshifter-sessionid-manager","version":"{{version}}"}""";
}
