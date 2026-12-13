using System.Globalization;
using System.Text.Json;
using CliInvoke;
using HarnessShifter.Core.Settings;
using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.Core.Sessions;

/// <summary>
/// Starts the loopback session service on first need and leaves it running.
/// A health check on the service's configured port decides whether to start
/// it; a start is detached so the service keeps running after the launcher
/// exits. There is no stop operation: the service holds sessions in memory
/// and the user decides when to end it.
/// </summary>
/// <remarks>
/// Starting the service is best-effort: a missing executable or a service
/// that never answers reports <see langword="false"/> instead of throwing,
/// so a session-header misconfiguration can never abort an otherwise valid
/// launch. Callers print the base URL only on a <see langword="true"/> result.
/// </remarks>
public sealed class SessionServiceLauncher
{
    internal const string ServiceExecutableName = "hshifter-sessionid-manager";
    internal const string HealthPath = "/health";

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DefaultStartupTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DefaultStartupPollInterval = TimeSpan.FromMilliseconds(100);

    private readonly Func<ProcessConfiguration, int> _processStarter;
    private readonly Func<Uri, CancellationToken, Task<bool>> _healthProbe;
    private readonly TimeSpan _startupTimeout;
    private readonly TimeSpan _startupPollInterval;
    private readonly int _port;

    /// <param name="settingsDirectory">Directory holding the service's config file.</param>
    /// <param name="processStarter">Starts a process and returns its id; defaults to a detached start.</param>
    /// <param name="healthProbe">Reports whether the session service itself answers on its base URL.</param>
    /// <param name="startupTimeout">How long to wait for a just-started service to answer.</param>
    /// <param name="startupPollInterval">Delay between readiness probes after a start.</param>
    public SessionServiceLauncher(
        string? settingsDirectory = null,
        Func<ProcessConfiguration, int>? processStarter = null,
        Func<Uri, CancellationToken, Task<bool>>? healthProbe = null,
        TimeSpan? startupTimeout = null,
        TimeSpan? startupPollInterval = null)
    {
        string directory = settingsDirectory ?? SettingsStore.GetPlatformConfigDirectory();
        _port = ServiceSettings.Load(directory).ListenPort;
        BaseUri = new Uri($"http://127.0.0.1:{_port.ToString(CultureInfo.InvariantCulture)}/");
        _processStarter = processStarter ?? CliRun.FireAndForget;
        _healthProbe = healthProbe ?? ProbeAsync;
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

    /// <summary>The service's loopback base URL, built from its configured port.</summary>
    public Uri BaseUri { get; }

    /// <summary>
    /// Ensures the service answers on its health route, starting it when it
    /// does not. Returns whether the service is answering when this completes:
    /// a live instance is reused, a spawned one is polled until it answers or
    /// the startup timeout elapses, and any start failure (missing
    /// executable, bind failure, crash on startup) reports
    /// <see langword="false"/>. Nothing here stops a service, including one
    /// this launcher started.
    /// </summary>
    public async Task<bool> EnsureRunningAsync(CancellationToken cancellationToken = default)
    {
        Uri healthUri = new(BaseUri, HealthPath);
        if (await ProbeOnceAsync(healthUri, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        // The service outlives this launcher. It must not inherit the
        // launcher's standard handles, and nobody stays behind to drain
        // redirected pipes, so the shell connects stdin, stdout, and stderr
        // to the null device. On Unix, exec replaces the shell with the
        // service, and setsid where present also puts it in a new session.
        // The explicit --urls pin makes the child listen on the configured
        // port even when the inherited environment (ASPNETCORE_URLS) or a
        // stray appsettings.json in the working directory says otherwise:
        // command-line configuration outranks both.
        ProcessConfiguration configuration = BuildServiceConfiguration(_port);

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
            // Missing/unstartable executable: the optional session service
            // must not abort the launch. The caller warns and continues.
            return false;
        }

        DateTime deadline = DateTime.UtcNow + _startupTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await ProbeOnceAsync(healthUri, cancellationToken).ConfigureAwait(false))
            {
                return true;
            }

            await Task.Delay(_startupPollInterval, cancellationToken).ConfigureAwait(false);
        }

        return await ProbeOnceAsync(healthUri, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> ProbeOnceAsync(Uri healthUri, CancellationToken cancellationToken)
    {
        try
        {
            return await _healthProbe(healthUri, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static ProcessConfiguration BuildServiceConfiguration(int port)
    {
        string executable = ResolveServiceExecutable();
        string url = $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}";
        if (OperatingSystem.IsWindows())
        {
            // The Arguments string goes to cmd.exe unquoted as one tail. An
            // ArgumentList entry would be quoted as a single argument, and
            // cmd.exe /c would then treat the whole tail as a program name.
            // The outer quote pair around the whole command is required when
            // the executable path contains parentheses (for example under
            // "Program Files (x86)"): cmd.exe strips the first and last
            // quotes of this tail, leaving the inner quoted executable
            // intact, while an unquoted tail would be split at the
            // parentheses. Ordinary paths keep working because the stripped
            // pair held only the outer quotes.
            return new ProcessConfiguration(
                "cmd.exe",
                $"/c \"\"{executable}\" --urls {url} >NUL 2>&1 <NUL\"",
                outputRedirection: false);
        }

        string setsid = OperatingSystem.IsLinux() && File.Exists("/usr/bin/setsid")
            ? "/usr/bin/setsid "
            : string.Empty;
        return new ProcessConfiguration("/bin/sh")
        {
            ArgumentList =
            [
                "-c",
                $"exec {setsid}{QuoteForShell(executable)} --urls {url} </dev/null >/dev/null 2>&1",
            ],
            OutputRedirection = false,
        };
    }

    private static string QuoteForShell(string value) =>
        "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    // Release artifacts ship the service executable next to the launcher, so
    // prefer the sibling of this process over a PATH lookup (which finds
    // nothing when the launcher was invoked by absolute path from a
    // directory that is not on PATH). Fall back to the bare name so a
    // developer build with the service on PATH still works.
    private static string ResolveServiceExecutable()
    {
        string fileName = OperatingSystem.IsWindows()
            ? ServiceExecutableName + ".exe"
            : ServiceExecutableName;
        string sibling = Path.Combine(AppContext.BaseDirectory, fileName);
        return File.Exists(sibling) ? sibling : ServiceExecutableName;
    }

    private static async Task<bool> ProbeAsync(Uri healthUri, CancellationToken cancellationToken)
    {
        using HttpClient client = new() { Timeout = ProbeTimeout };

        try
        {
            using HttpResponseMessage response = await client
                .GetAsync(healthUri, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            // Any process can answer 2xx on this port; only the session
            // service's own health payload counts as the service.
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return IsExpectedHealthPayload(body);
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (JsonException)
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

    /// <summary>
    /// Checks the identity and version declared by a 2xx health response. A
    /// foreign process on the port is not this service, and a service from a
    /// different build is not safe to reuse. Both cases report "not running"
    /// and the launcher starts its own sibling instead.
    /// </summary>
    internal static bool IsExpectedHealthPayload(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("status", out JsonElement status)
                && status.ValueKind == JsonValueKind.String
                && string.Equals(status.GetString(), "ok", StringComparison.Ordinal)
                && root.TryGetProperty("service", out JsonElement service)
                && service.ValueKind == JsonValueKind.String
                && string.Equals(service.GetString(), ServiceSettings.HealthServiceIdentifier, StringComparison.Ordinal)
                && root.TryGetProperty("version", out JsonElement version)
                && version.ValueKind == JsonValueKind.String
                && string.Equals(version.GetString(), SessionServiceVersion.Current, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
