using System.Reflection;
using CliInvoke.Core;
using HarnessShifter.Core.Sessions;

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
            healthProbe: (_, _) => Task.FromResult(false));

        try
        {
            await launcher.EnsureRunningAsync().ConfigureAwait(true);

            await Assert.That(started).IsNotNull();
            await Assert.That(started!.TargetFilePath).IsEqualTo("hshifter-sessionid-manager");
            await Assert.That(started.OutputRedirection).IsFalse();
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
            await launcher.EnsureRunningAsync().ConfigureAwait(true);
            await launcher.EnsureRunningAsync().ConfigureAwait(true);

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
}
