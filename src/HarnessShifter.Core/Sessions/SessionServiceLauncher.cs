using System.Net;
using System.Text.Json;
using CliInvoke;
using HarnessShifter.Core.Settings;

namespace HarnessShifter.Core.Sessions;

/// <summary>
/// Starts the loopback session service on first need and leaves it running.
/// A health check on the service's configured port decides whether to start
/// it; a start is detached so the service keeps running after the launcher
/// exits. There is no stop operation: the service holds sessions in memory
/// and the user decides when to end it.
/// </summary>
public sealed class SessionServiceLauncher
{
    internal const string ServiceExecutableName = "hshifter-sessionid-manager";
    internal const string HealthPath = "/health";

    // The service owns this file and these keys. The launcher reads only the
    // listen port so both processes use the same address without sharing code.
    private const string ServiceConfigFileName = "hshifter-sessionid-manager.json";
    private const string ListenPortKey = "listenPort";
    private const int DefaultListenPort = 8420;

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(1);

    private readonly Func<ProcessConfiguration, int> _processStarter;
    private readonly Func<Uri, CancellationToken, Task<bool>> _healthProbe;

    /// <param name="settingsDirectory">Directory holding the service's config file.</param>
    /// <param name="processStarter">Starts a process and returns its id; defaults to a detached start.</param>
    /// <param name="healthProbe">Reports whether the service answers on its base URL.</param>
    public SessionServiceLauncher(
        string? settingsDirectory = null,
        Func<ProcessConfiguration, int>? processStarter = null,
        Func<Uri, CancellationToken, Task<bool>>? healthProbe = null)
    {
        string directory = settingsDirectory ?? SettingsStore.GetPlatformConfigDirectory();
        int port = ReadListenPort(directory);
        BaseUri = new Uri($"http://127.0.0.1:{port.ToString(System.Globalization.CultureInfo.InvariantCulture)}/");
        _processStarter = processStarter ?? CliRun.FireAndForget;
        _healthProbe = healthProbe ?? ProbeAsync;
    }

    /// <summary>The service's loopback base URL, built from its configured port.</summary>
    public Uri BaseUri { get; }

    /// <summary>
    /// Starts the service when the health check fails. A live instance is
    /// reused; nothing here stops a service, including one this launcher
    /// started.
    /// </summary>
    public async Task EnsureRunningAsync(CancellationToken cancellationToken = default)
    {
        if (await _healthProbe(new Uri(BaseUri, HealthPath), cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        // A detached start cannot redirect output because no process stays
        // behind to drain the pipes, and the caller does not wait for an exit code.
        ProcessConfiguration configuration = new(ServiceExecutableName)
        {
            OutputRedirection = false,
        };
        _processStarter(configuration);
    }

    private static int ReadListenPort(string directory)
    {
        string path = Path.Combine(directory, ServiceConfigFileName);
        if (!File.Exists(path))
        {
            return DefaultListenPort;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.TryGetProperty(ListenPortKey, out JsonElement element)
                && element.TryGetInt32(out int port)
                && port is >= 1 and <= IPEndPoint.MaxPort)
            {
                return port;
            }
        }
        catch (JsonException)
        {
            // The host falls back to the same default on a bad config file.
        }
        catch (IOException)
        {
            // Use the default when the file cannot be read.
        }
        catch (UnauthorizedAccessException)
        {
            // Use the default when the file cannot be read.
        }

        return DefaultListenPort;
    }

    private static async Task<bool> ProbeAsync(Uri healthUri, CancellationToken cancellationToken)
    {
        using HttpClient client = new() { Timeout = ProbeTimeout };

        try
        {
            using HttpResponseMessage response = await client
                .GetAsync(healthUri, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The probe's own timeout means the service is not answering;
            // cancellation from the caller belongs to the caller.
            return false;
        }
    }
}
