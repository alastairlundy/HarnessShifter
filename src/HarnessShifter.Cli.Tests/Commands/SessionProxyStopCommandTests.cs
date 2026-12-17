using System.CommandLine;
using HarnessShifter.Cli.Commands;
using HarnessShifter.Cli.Models;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.Cli.Tests.Commands;

public class SessionProxyStopCommandTests
{
    private const string Target = "https://api.example.com/v1";
    private const string OtherTarget = "https://other.example.com/v1";

    [Test]
    public async Task Stop_without_a_target_stops_every_live_proxy()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-stop-all-").FullName;
        try
        {
            FixedProbe probe = new(_ => true);
            await SeedAsync(directory, probe, Entry(101, 43210, Target), Entry(102, 43211, OtherTarget))
                .ConfigureAwait(true);
            List<int> stopped = [];
            SessionProxyStopCommand command = new(directory, probe, stopped.Add);

            (int exitCode, string error) = await InvokeAsync(command).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.Ok);
            await Assert.That(stopped).IsEquivalentTo([101, 102]);
            ProxyRegistry registry = new(directory, probe);
            IReadOnlyList<ProxyRegistryEntry> remaining = await registry.ReadLiveAsync().ConfigureAwait(true);
            await Assert.That(remaining).IsEmpty();
            await Assert.That(error).Contains("Stopped 2 session proxy processes.", StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task Stop_with_a_target_stops_only_the_exact_endpoint()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-stop-one-").FullName;
        try
        {
            FixedProbe probe = new(_ => true);
            await SeedAsync(directory, probe, Entry(101, 43210, Target), Entry(102, 43211, OtherTarget))
                .ConfigureAwait(true);
            List<int> stopped = [];
            SessionProxyStopCommand command = new(directory, probe, stopped.Add);

            (int exitCode, string error) = await InvokeAsync(command, Target).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.Ok);
            await Assert.That(stopped).IsEquivalentTo([101]);
            ProxyRegistry registry = new(directory, probe);
            IReadOnlyList<ProxyRegistryEntry> remaining = await registry.ReadLiveAsync().ConfigureAwait(true);
            await Assert.That(remaining.Count).IsEqualTo(1);
            await Assert.That(ProxyTargetIdentity.Matches(remaining[0].TargetEndpoint, OtherTarget)).IsTrue();
            await Assert.That(error).Contains("Stopped 1 session proxy process.", StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task Stop_matches_a_query_bearing_endpoint_by_fingerprint_only()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-stop-query-").FullName;
        try
        {
            const string endpoint = "https://api.example.com/v1?key=SECRET_QUERY_VALUE";
            FixedProbe probe = new(_ => true);
            await SeedAsync(directory, probe, Entry(101, 43210, endpoint)).ConfigureAwait(true);
            List<int> stopped = [];
            SessionProxyStopCommand command = new(directory, probe, stopped.Add);

            (int exitCode, string error) = await InvokeAsync(command, endpoint).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.Ok);
            await Assert.That(stopped).IsEquivalentTo([101]);
            await Assert.That(error).Contains("Stopped 1 session proxy process.", StringComparison.Ordinal);
            string registry = await File.ReadAllTextAsync(
                Path.Combine(directory, ProxyRegistry.RegistryFileName)).ConfigureAwait(true);
            await Assert.That(registry).DoesNotContain("SECRET_QUERY_VALUE", StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task Stop_with_a_different_query_stops_nothing()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-stop-query-miss-").FullName;
        try
        {
            FixedProbe probe = new(_ => true);
            await SeedAsync(directory, probe, Entry(101, 43210, Target + "?key=one")).ConfigureAwait(true);
            List<int> stopped = [];
            SessionProxyStopCommand command = new(directory, probe, stopped.Add);

            (int exitCode, string error) = await InvokeAsync(command, Target + "?key=two").ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.Ok);
            await Assert.That(stopped).IsEmpty();
            await Assert.That(error).Contains("No running session proxy to stop.", StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task Stop_with_a_near_miss_stops_nothing()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-stop-miss-").FullName;
        try
        {
            FixedProbe probe = new(_ => true);
            await SeedAsync(directory, probe, Entry(101, 43210, Target)).ConfigureAwait(true);
            List<int> stopped = [];
            SessionProxyStopCommand command = new(directory, probe, stopped.Add);

            (int exitCode, string error) = await InvokeAsync(command, Target + "/").ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.Ok);
            await Assert.That(stopped).IsEmpty();
            await Assert.That(error).Contains("No running session proxy to stop.", StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task Stop_prunes_dead_entries_before_stopping()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-stop-prune-").FullName;
        try
        {
            FixedProbe seedProbe = new(_ => true);
            await SeedAsync(directory, seedProbe, Entry(101, 43210, Target), Entry(102, 43211, OtherTarget))
                .ConfigureAwait(true);
            FixedProbe stopProbe = new(entry => entry.Port != 43210);
            List<int> stopped = [];
            SessionProxyStopCommand command = new(directory, stopProbe, stopped.Add);

            int exitCode = (await InvokeAsync(command).ConfigureAwait(true)).ExitCode;

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.Ok);
            await Assert.That(stopped).IsEquivalentTo([102]);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task Stop_with_nothing_running_exits_zero_with_a_message()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-stop-empty-").FullName;
        try
        {
            FixedProbe probe = new(_ => true);
            List<int> stopped = [];
            SessionProxyStopCommand command = new(directory, probe, stopped.Add);

            (int exitCode, string error) = await InvokeAsync(command).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.Ok);
            await Assert.That(stopped).IsEmpty();
            await Assert.That(error).Contains("No running session proxy to stop.", StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task Stop_rejects_an_extra_argument()
    {
        string directory = Directory.CreateTempSubdirectory("hshifter-stop-usage-").FullName;
        try
        {
            SessionProxyStopCommand command = new(directory, new FixedProbe(_ => true), _ => { });

            (int exitCode, string error) = await InvokeAsync(command, Target, OtherTarget).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
            await Assert.That(error).Contains("Unrecognized arguments", StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static Task<(int ExitCode, string Error)> InvokeAsync(
        SessionProxyStopCommand command, params string[] arguments)
    {
        string[] fullArguments = ["stop", .. arguments];
        return ConsoleErrorCapture.RunAsync(
            () => new RootCommand { command }.Parse(fullArguments).InvokeAsync());
    }

    private static ProxyRegistryEntry Entry(int pid, int port, string target) =>
        new(pid, port, target, "openai-chat", "X-Session-Id", ProxyOrigin.Manual, DateTimeOffset.UtcNow);

    private static async Task SeedAsync(string directory, IProxyHealthProbe probe, params ProxyRegistryEntry[] entries)
    {
        ProxyRegistry registry = new(directory, probe);
        foreach (ProxyRegistryEntry entry in entries)
        {
            await registry.AddAsync(entry).ConfigureAwait(true);
        }
    }

    private sealed class FixedProbe(Func<ProxyRegistryEntry, bool> alive) : IProxyHealthProbe
    {
        public Task<ProxyHealthPayload?> ProbeAsync(ProxyRegistryEntry entry, CancellationToken cancellationToken) =>
            Task.FromResult(alive(entry)
                ? new ProxyHealthPayload(
                    "ok",
                    ProxySettings.HealthServiceIdentifier,
                    SessionServiceVersion.Current,
                    entry.TargetEndpoint,
                    entry.Protocol,
                    entry.HeaderName,
                    8420,
                    entry.Origin)
                : null);
    }
}
