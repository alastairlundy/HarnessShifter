using System.Globalization;
using System.Net;
using System.Net.Sockets;
using CliInvoke;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.Core.Sessions;

/// <summary>
/// Finds a Session Proxy for one launch. A live proxy whose target, protocol,
/// and header name match the launch is reused. Otherwise a new proxy spawns
/// detached on a free loopback port. Nothing here stops a proxy or changes
/// the target of a proxy that is already running.
/// </summary>
/// <remarks>
/// Starting a proxy is best effort. A missing executable or a proxy that
/// never answers gives back a null base URL instead of throwing, so a
/// session-header problem can never abort an otherwise valid launch. Callers
/// only print the proxy line when a base URL comes back.
/// </remarks>
public sealed class SessionProxyLauncher
{
    internal const string ProxyExecutableName = "hshifter-session-proxy";

    private static readonly TimeSpan DefaultStartupTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DefaultStartupPollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly Func<ProxyRegistryEntry, CancellationToken, Task<ProxyHealthPayload?>> DefaultProbe =
        new ProxyHealthProbe().ProbeAsync;

    private readonly string _configDirectory;
    private readonly Func<ProcessConfiguration, int> _processStarter;
    private readonly Func<ProxyRegistryEntry, CancellationToken, Task<ProxyHealthPayload?>> _healthProbe;
    private readonly Func<int> _portAllocator;
    private readonly TimeSpan _startupTimeout;
    private readonly TimeSpan _startupPollInterval;

    /// <param name="configDirectory">Directory holding the proxy registry and its config file.</param>
    /// <param name="processStarter">Starts a process and returns its id; defaults to a detached start.</param>
    /// <param name="healthProbe">Reads a proxy's health payload for a registry entry.</param>
    /// <param name="portAllocator">Picks a free loopback port for a new proxy.</param>
    /// <param name="startupTimeout">How long to wait for a spawned proxy to answer.</param>
    /// <param name="startupPollInterval">Delay between readiness probes after a spawn.</param>
    public SessionProxyLauncher(
        string? configDirectory = null,
        Func<ProcessConfiguration, int>? processStarter = null,
        Func<ProxyRegistryEntry, CancellationToken, Task<ProxyHealthPayload?>>? healthProbe = null,
        Func<int>? portAllocator = null,
        TimeSpan? startupTimeout = null,
        TimeSpan? startupPollInterval = null)
    {
        _configDirectory = configDirectory ?? ProxySettings.GetPlatformConfigDirectory();
        _processStarter = processStarter ?? CliRun.FireAndForget;
        _healthProbe = healthProbe ?? DefaultProbe;
        _portAllocator = portAllocator ?? AllocateFreePort;
        _startupTimeout = startupTimeout ?? DefaultStartupTimeout;
        _startupPollInterval = startupPollInterval ?? DefaultStartupPollInterval;
        if (_startupTimeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(startupTimeout), _startupTimeout, "Startup timeout cannot be negative.");
        }

        if (_startupPollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(startupPollInterval), _startupPollInterval, "Startup poll interval must be positive.");
        }
    }

    /// <summary>
    /// Reuses a compatible proxy or starts one, and gives back the loopback
    /// base URL the harness should send to. A null result means no proxy is
    /// available and the launch proceeds against the real endpoint.
    /// </summary>
    public async Task<Uri?> EnsureAvailableAsync(
        string targetEndpoint,
        string protocol,
        string headerName,
        CancellationToken cancellationToken = default)
    {
        ProxyRegistry registry = new(_configDirectory, new DelegateHealthProbe(_healthProbe));
        IReadOnlyList<ProxyRegistryEntry> live = await registry
            .ReadLiveAsync(cancellationToken).ConfigureAwait(false);
        foreach (ProxyRegistryEntry entry in live)
        {
            ProxyHealthPayload? payload = await ProbeOnceAsync(entry, cancellationToken).ConfigureAwait(false);
            if (IsCompatible(payload, targetEndpoint, protocol, headerName))
            {
                return BaseUri(entry.Port);
            }
        }

        int port = _portAllocator();
        ProcessConfiguration configuration = BuildProxyConfiguration(
            port, targetEndpoint, protocol, headerName, ProxyOrigin.Launcher);
        try
        {
            _processStarter(configuration);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }

        ProxyRegistryEntry started = new(
            0, port, targetEndpoint, protocol, headerName, ProxyOrigin.Launcher, DateTimeOffset.UtcNow);
        DateTime deadline = DateTime.UtcNow + _startupTimeout;
        while (DateTime.UtcNow < deadline)
        {
            ProxyHealthPayload? payload = await ProbeOnceAsync(started, cancellationToken).ConfigureAwait(false);
            if (IsCompatible(payload, targetEndpoint, protocol, headerName))
            {
                return BaseUri(port);
            }

            await Task.Delay(_startupPollInterval, cancellationToken).ConfigureAwait(false);
        }

        ProxyHealthPayload? final = await ProbeOnceAsync(started, cancellationToken).ConfigureAwait(false);
        return IsCompatible(final, targetEndpoint, protocol, headerName) ? BaseUri(port) : null;
    }

    /// <summary>
    /// Checks the identity and version a proxy declares in its health reply.
    /// A foreign process or a proxy from another build is not safe to reuse.
    /// </summary>
    internal static bool IsExpectedHealthPayload(ProxyHealthPayload payload) =>
        string.Equals(payload.Status, "ok", StringComparison.Ordinal)
        && string.Equals(payload.Service, ProxySettings.HealthServiceIdentifier, StringComparison.Ordinal)
        && string.Equals(payload.Version, SessionServiceVersion.Current, StringComparison.Ordinal);

    private static bool IsCompatible(
        ProxyHealthPayload? payload, string targetEndpoint, string protocol, string headerName) =>
        payload is not null
        && IsExpectedHealthPayload(payload)
        && string.Equals(payload.TargetEndpoint, targetEndpoint, StringComparison.Ordinal)
        && string.Equals(payload.Protocol, protocol, StringComparison.Ordinal)
        && string.Equals(payload.HeaderName, headerName, StringComparison.Ordinal);

    internal static Uri BaseUri(int port) =>
        new($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/");

    private async Task<ProxyHealthPayload?> ProbeOnceAsync(
        ProxyRegistryEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            return await _healthProbe(entry, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static int AllocateFreePort()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    // The proxy outlives the process that starts it and must not inherit
    // standard handles. Nobody stays behind to drain redirected pipes. The
    // shell connects all three handles to the null device. On Unix, exec
    // replaces the shell with the proxy, and setsid where present also puts it
    // in a new session. The explicit --urls pin makes the child bind the
    // chosen port even when an inherited ASPNETCORE_URLS or a stray
    // appsettings.json says otherwise. Command-line configuration outranks
    // both.
    // A manually started proxy gets no --origin. The binary defaults to Manual,
    // which leaves the proxy running until someone stops it. The launch path
    // passes Launcher so the binary applies its idle window.
    internal static ProcessConfiguration BuildProxyConfiguration(
        int port,
        string targetEndpoint,
        string protocol,
        string headerName,
        ProxyOrigin origin = ProxyOrigin.Launcher)
    {
        string originArgument = origin == ProxyOrigin.Manual ? string.Empty : " --origin launcher";
        string executable = ResolveProxyExecutable();
        string url = $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}";
        if (OperatingSystem.IsWindows())
        {
            // cmd.exe /c strips the outer quote pair from its command tail.
            // Keeping another pair around the executable survives that strip
            // even when its path contains parentheses. The endpoint is quoted
            // because a URL can carry a shell metacharacter such as '&'.
            string arguments = $"--endpoint \"{targetEndpoint}\" --protocol {protocol} "
                + $"--header {headerName}{originArgument} --urls {url}";
            return new ProcessConfiguration(
                "cmd.exe",
                $"/c \"\"{executable}\" {arguments} >NUL 2>&1 <NUL\"",
                outputRedirection: false);
        }

        // setsid can fork, which would replace the waited-for pid with one
        // that exits while the proxy keeps running. Only launcher spawns need
        // a new session, so manual spawns exec the proxy directly.
        string setsid = origin == ProxyOrigin.Launcher
            && OperatingSystem.IsLinux()
            && File.Exists("/usr/bin/setsid")
                ? "/usr/bin/setsid "
                : string.Empty;
        return new ProcessConfiguration("/bin/sh")
        {
            ArgumentList =
            [
                "-c",
                $"exec {setsid}{QuoteForShell(executable)} --endpoint {QuoteForShell(targetEndpoint)} "
                    + $"--protocol {QuoteForShell(protocol)} --header {QuoteForShell(headerName)}"
                    + $"{originArgument} --urls {QuoteForShell(url)} </dev/null >/dev/null 2>&1",
            ],
            OutputRedirection = false,
        };
    }

    private static string QuoteForShell(string value) =>
        "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    // Release artifacts ship the proxy next to the launcher, so prefer the
    // sibling of this process over a PATH lookup, which finds nothing when
    // the launcher was started by absolute path from another directory. Fall
    // back to the bare name so a developer build with the proxy on PATH works.
    private static string ResolveProxyExecutable()
    {
        string fileName = OperatingSystem.IsWindows()
            ? ProxyExecutableName + ".exe"
            : ProxyExecutableName;
        string sibling = Path.Combine(AppContext.BaseDirectory, fileName);
        return File.Exists(sibling) ? sibling : ProxyExecutableName;
    }

    private sealed class DelegateHealthProbe(
        Func<ProxyRegistryEntry, CancellationToken, Task<ProxyHealthPayload?>> probe) : IProxyHealthProbe
    {
        public Task<ProxyHealthPayload?> ProbeAsync(
            ProxyRegistryEntry entry, CancellationToken cancellationToken) =>
            probe(entry, cancellationToken);
    }
}
