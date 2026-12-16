using System.Globalization;

namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// Best-effort diagnostic log for one proxy lifetime: start with identity, the
/// first occurrence of each failure kind, and stop. Lines carry no request or
/// credential material, and the opt-out setting keeps the file off entirely.
/// </summary>
public sealed class ProxyDiagnosticLog
{
    /// <summary>Name of the log file in the per-OS config directory.</summary>
    public const string LogFileName = "hshifter-session-proxy.log";

    private readonly string _logPath;
    private readonly bool _enabled;
    private readonly Lock _gate = new();
    private readonly HashSet<ProxyDiagnosticKind> _reportedKinds = [];

    public ProxyDiagnosticLog(string? configDirectory = null, ProxySettings? settings = null)
    {
        ProxySettings effective = settings ?? ProxySettings.Load(configDirectory);
        _enabled = effective.DiagnosticLog;
        _logPath = Path.Combine(
            configDirectory ?? ProxySettings.GetPlatformConfigDirectory(),
            LogFileName);
    }

    /// <summary>Full path of the log file.</summary>
    public string LogPath => _logPath;

    /// <summary>Whether this log writes anything.</summary>
    public bool Enabled => _enabled;

    /// <summary>Writes the startup identity line.</summary>
    public void WriteStart(
        int pid,
        int port,
        string targetEndpoint,
        string protocol,
        string headerName,
        ProxyOrigin origin)
    {
        Write(
            $"start pid={pid.ToString(CultureInfo.InvariantCulture)} " +
            $"port={port.ToString(CultureInfo.InvariantCulture)} " +
            $"target={SanitizeEndpoint(targetEndpoint)} " +
            $"protocol={protocol} header={headerName} origin={origin}");
    }

    /// <summary>Writes the first occurrence of a failure kind only.</summary>
    public void WriteDegradation(ProxyDiagnosticKind kind)
    {
        lock (_gate)
        {
            if (!_reportedKinds.Add(kind))
            {
                return;
            }
        }

        Write($"degradation kind={kind}");
    }

    /// <summary>Writes the shutdown line.</summary>
    public void WriteStop() => Write("stop");

    private static string SanitizeEndpoint(string endpoint)
    {
        if (string.IsNullOrEmpty(endpoint))
        {
            return string.Empty;
        }

        int query = endpoint.IndexOf('?');
        int fragment = endpoint.IndexOf('#');
        int end = query < 0 ? fragment : fragment < 0 ? query : Math.Min(query, fragment);
        string text = end < 0 ? endpoint : endpoint[..end];

        int scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            int at = text.IndexOf('@', scheme + 3);
            if (at >= 0)
            {
                text = string.Concat(text.AsSpan(0, scheme + 3), text.AsSpan(at + 1));
            }
        }

        return text;
    }

    private void Write(string message)
    {
        if (!_enabled)
        {
            return;
        }

        try
        {
            lock (_gate)
            {
                string? directory = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                string timestamp = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                File.AppendAllText(_logPath, $"{timestamp} {message}{Environment.NewLine}");
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
