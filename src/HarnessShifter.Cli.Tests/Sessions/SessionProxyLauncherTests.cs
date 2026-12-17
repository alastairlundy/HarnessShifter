using System.Reflection;
using System.Text.Json;
using CliInvoke.Core;
using HarnessShifter.Core.Sessions;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.Cli.Tests.Sessions;

/// <summary>
/// The launcher's reuse and spawn rules with fakes for process starts and
/// health probes. No test binds a socket or starts a real proxy.
/// </summary>
public class SessionProxyLauncherTests
{
    private const string Target = "https://api.example.com/v1";
    private const string Protocol = "openai-chat";
    private const string Header = "X-Session-Id";

    [Test]
    public async Task EnsureAvailableAsync_reuses_a_compatible_proxy_without_starting_a_process()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-proxy-launcher-").FullName;
        try
        {
            WriteRegistry(directory, Entry(43210));
            int starts = 0;
            SessionProxyLauncher launcher = new(
                directory,
                processStarter: _ =>
                {
                    starts++;
                    return 1;
                },
                healthProbe: (_, _) => Task.FromResult<ProxyHealthPayload?>(Payload(43210)));

            Uri? baseUri = await launcher.EnsureAvailableAsync(Target, Protocol, Header).ConfigureAwait(true);

            await Assert.That(baseUri?.ToString()).IsEqualTo("http://127.0.0.1:43210/");
            await Assert.That(starts).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task EnsureAvailableAsync_does_not_reuse_a_version_mismatched_proxy()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-proxy-launcher-").FullName;
        try
        {
            WriteRegistry(directory, Entry(43210));
            int starts = 0;
            SessionProxyLauncher launcher = new(
                directory,
                processStarter: _ =>
                {
                    starts++;
                    return 2;
                },
                healthProbe: (entry, _) => Task.FromResult<ProxyHealthPayload?>(
                    entry.Port == 43210 ? Payload(43210, version: "0.0.0") : Payload(entry.Port)),
                portAllocator: () => 43211,
                startupTimeout: TimeSpan.Zero);

            Uri? baseUri = await launcher.EnsureAvailableAsync(Target, Protocol, Header).ConfigureAwait(true);

            await Assert.That(starts).IsEqualTo(1);
            await Assert.That(baseUri?.ToString()).IsEqualTo("http://127.0.0.1:43211/");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task EnsureAvailableAsync_does_not_reuse_a_proxy_with_a_different_target()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-proxy-launcher-").FullName;
        try
        {
            WriteRegistry(directory, Entry(43210));
            int starts = 0;
            SessionProxyLauncher launcher = new(
                directory,
                processStarter: _ =>
                {
                    starts++;
                    return 2;
                },
                healthProbe: (entry, _) => Task.FromResult<ProxyHealthPayload?>(
                    entry.Port == 43210
                        ? Payload(43210, target: "https://other.example.com/v1")
                        : Payload(entry.Port)),
                portAllocator: () => 43211,
                startupTimeout: TimeSpan.Zero);

            Uri? baseUri = await launcher.EnsureAvailableAsync(Target, Protocol, Header).ConfigureAwait(true);

            await Assert.That(starts).IsEqualTo(1);
            await Assert.That(baseUri?.ToString()).IsEqualTo("http://127.0.0.1:43211/");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task EnsureAvailableAsync_reuses_a_proxy_whose_health_carries_a_fingerprint()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-proxy-launcher-").FullName;
        try
        {
            WriteRegistry(directory, Entry(43210));
            int starts = 0;
            SessionProxyLauncher launcher = new(
                directory,
                processStarter: _ =>
                {
                    starts++;
                    return 1;
                },
                healthProbe: (_, _) => Task.FromResult<ProxyHealthPayload?>(Payload(43210) with
                {
                    TargetEndpoint = ProxyTargetIdentity.Fingerprint(Target),
                }));

            Uri? baseUri = await launcher.EnsureAvailableAsync(Target, Protocol, Header).ConfigureAwait(true);

            await Assert.That(baseUri?.ToString()).IsEqualTo("http://127.0.0.1:43210/");
            await Assert.That(starts).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task EnsureAvailableAsync_does_not_reuse_a_proxy_with_a_different_query()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-proxy-launcher-").FullName;
        try
        {
            const string requested = Target + "?key=requested";
            WriteRegistry(directory, Entry(43210));
            int starts = 0;
            SessionProxyLauncher launcher = new(
                directory,
                processStarter: _ =>
                {
                    starts++;
                    return 2;
                },
                healthProbe: (entry, _) => Task.FromResult<ProxyHealthPayload?>(
                    entry.Port == 43210
                        ? Payload(43210) with
                        {
                            TargetEndpoint = ProxyTargetIdentity.Fingerprint(Target + "?key=other"),
                        }
                        : Payload(entry.Port) with
                        {
                            TargetEndpoint = ProxyTargetIdentity.Fingerprint(requested),
                        }),
                portAllocator: () => 43211,
                startupTimeout: TimeSpan.Zero);

            Uri? baseUri = await launcher.EnsureAvailableAsync(requested, Protocol, Header).ConfigureAwait(true);

            await Assert.That(starts).IsEqualTo(1);
            await Assert.That(baseUri?.ToString()).IsEqualTo("http://127.0.0.1:43211/");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task EnsureAvailableAsync_does_not_reuse_a_proxy_with_a_different_protocol_or_header()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-proxy-launcher-").FullName;
        try
        {
            WriteRegistry(directory, Entry(43210));
            int starts = 0;
            SessionProxyLauncher launcher = new(
                directory,
                processStarter: _ =>
                {
                    starts++;
                    return 2;
                },
                healthProbe: (entry, _) => Task.FromResult<ProxyHealthPayload?>(
                    entry.Port == 43210
                        ? Payload(43210, protocol: "anthropic", header: "X-Other")
                        : Payload(entry.Port)),
                portAllocator: () => 43211,
                startupTimeout: TimeSpan.Zero);

            Uri? baseUri = await launcher.EnsureAvailableAsync(Target, Protocol, Header).ConfigureAwait(true);

            await Assert.That(starts).IsEqualTo(1);
            await Assert.That(baseUri?.ToString()).IsEqualTo("http://127.0.0.1:43211/");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task EnsureAvailableAsync_spawns_a_detached_proxy_with_the_real_base_in_argv()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-proxy-launcher-").FullName;
        try
        {
            ProcessConfiguration? started = null;
            SessionProxyLauncher launcher = new(
                directory,
                processStarter: configuration =>
                {
                    started = configuration;
                    return 5678;
                },
                healthProbe: (_, _) => Task.FromResult<ProxyHealthPayload?>(null),
                portAllocator: () => 43211,
                startupTimeout: TimeSpan.Zero);

            Uri? baseUri = await launcher.EnsureAvailableAsync(Target, Protocol, Header).ConfigureAwait(true);

            await Assert.That(baseUri).IsNull();
            await Assert.That(started).IsNotNull();
            await Assert.That(started!.TargetFilePath)
                .IsEqualTo(OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh");
            await Assert.That(started.OutputRedirection).IsFalse();
            string commandLine = started.Arguments + " " + string.Join(' ', started.ArgumentList);
            await Assert.That(commandLine.Contains(SessionProxyLauncher.ProxyExecutableName, StringComparison.Ordinal))
                .IsTrue();
            await Assert.That(commandLine.Contains(Target, StringComparison.Ordinal)).IsTrue();
            await Assert.That(commandLine.Contains(Protocol, StringComparison.Ordinal)).IsTrue();
            await Assert.That(commandLine.Contains(Header, StringComparison.Ordinal)).IsTrue();
            await Assert.That(commandLine.Contains("--origin launcher", StringComparison.Ordinal)).IsTrue();
            await Assert.That(commandLine.Contains("http://127.0.0.1:43211", StringComparison.Ordinal)).IsTrue();
            string nullDevice = OperatingSystem.IsWindows() ? ">NUL 2>&1 <NUL" : "</dev/null >/dev/null 2>&1";
            await Assert.That(commandLine.Contains(nullDevice, StringComparison.Ordinal)).IsTrue();
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task EnsureAvailableAsync_prunes_dead_entries_from_the_registry()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-proxy-launcher-").FullName;
        try
        {
            WriteRegistry(directory, Entry(40001), Entry(40002));
            SessionProxyLauncher launcher = new(
                directory,
                processStarter: _ => 2,
                healthProbe: (entry, _) => Task.FromResult<ProxyHealthPayload?>(
                    entry.Port == 40001 ? null : Payload(entry.Port)));

            Uri? baseUri = await launcher.EnsureAvailableAsync(Target, Protocol, Header).ConfigureAwait(true);

            await Assert.That(baseUri?.ToString()).IsEqualTo("http://127.0.0.1:40002/");
            string registry = File.ReadAllText(Path.Combine(directory, ProxyRegistry.RegistryFileName));
            await Assert.That(registry.Contains("40001", StringComparison.Ordinal)).IsFalse();
            await Assert.That(registry.Contains("40002", StringComparison.Ordinal)).IsTrue();
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task EnsureAvailableAsync_reports_null_instead_of_throwing_when_the_executable_is_missing()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-proxy-launcher-").FullName;
        try
        {
            SessionProxyLauncher launcher = new(
                directory,
                processStarter: _ => throw new System.ComponentModel.Win32Exception("No such file or directory"),
                healthProbe: (_, _) => Task.FromResult<ProxyHealthPayload?>(null),
                portAllocator: () => 43211);

            Uri? baseUri = await launcher.EnsureAvailableAsync(Target, Protocol, Header).ConfigureAwait(true);

            await Assert.That(baseUri).IsNull();
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task EnsureAvailableAsync_does_not_stop_a_proxy_it_started()
    {
        await Assert.That(typeof(SessionProxyLauncher)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Any(method => method.Name.Contains("Stop", StringComparison.Ordinal)
                || method.Name.Contains("Kill", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task A_health_payload_with_the_current_version_is_expected()
    {
        await Assert.That(SessionProxyLauncher.IsExpectedHealthPayload(Payload(43210))).IsTrue();
    }

    [Test]
    public async Task A_health_payload_from_another_version_is_not_expected()
    {
        await Assert.That(SessionProxyLauncher.IsExpectedHealthPayload(Payload(43210, version: "0.0.0"))).IsFalse();
    }

    [Test]
    public async Task A_health_payload_from_a_foreign_service_is_not_expected()
    {
        await Assert.That(SessionProxyLauncher.IsExpectedHealthPayload(
            Payload(43210) with { Service = "something-else" })).IsFalse();
    }

    [Test]
    public async Task A_health_payload_without_an_ok_status_is_not_expected()
    {
        await Assert.That(SessionProxyLauncher.IsExpectedHealthPayload(
            Payload(43210) with { Status = "starting" })).IsFalse();
    }

    private static ProxyRegistryEntry Entry(int port) => new(
        1000 + port, port, Target, Protocol, Header, ProxyOrigin.Launcher, DateTimeOffset.UtcNow);

    private static ProxyHealthPayload Payload(
        int port,
        string? version = null,
        string target = Target,
        string protocol = Protocol,
        string header = Header) => new(
        "ok",
        ProxySettings.HealthServiceIdentifier,
        version ?? SessionServiceVersion.Current,
        target,
        protocol,
        header,
        port,
        ProxyOrigin.Launcher);

    private static void WriteRegistry(string directory, params ProxyRegistryEntry[] entries)
    {
        List<ProxyRegistryEntry> list = [.. entries];
        string json = JsonSerializer.Serialize(list, ProxyJsonContext.Default.ListProxyRegistryEntry);
        File.WriteAllText(Path.Combine(directory, ProxyRegistry.RegistryFileName), json);
    }
}
