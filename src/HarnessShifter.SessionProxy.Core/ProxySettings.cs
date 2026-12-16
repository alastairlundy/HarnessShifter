using System.Text.Json;
using System.Text.Json.Serialization;

namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// Proxy settings from the proxy's own config file. A missing file is a normal
/// startup, and a bad value falls back to its in-code default. The file holds
/// no secret material.
/// </summary>
public sealed record ProxySettings(bool DiagnosticLog = true)
{
    /// <summary>Name of the proxy's config file in the per-OS config directory.</summary>
    public const string ConfigFileName = "hshifter-session-proxy.json";

    /// <summary>Diagnostic logging is on unless the config file turns it off.</summary>
    public const bool DefaultDiagnosticLog = true;

    /// <summary>Identifier the health route returns as its <c>service</c> value.</summary>
    public const string HealthServiceIdentifier = "hshifter-session-proxy";

    private const string DiagnosticLogKey = "diagnosticLog";

    /// <summary>Warnings from the last load, one for every value that fell back.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>
    /// Reads <paramref name="configDirectory"/>, or the per-OS HarnessShifter
    /// config directory when it is null. Config problems produce a default and
    /// a warning instead of an exception.
    /// </summary>
    public static ProxySettings Load(string? configDirectory = null)
    {
        string path = GetConfigFilePath(configDirectory);
        if (!File.Exists(path))
        {
            return new ProxySettings();
        }

        List<string> warnings = [];
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                warnings.Add($"Proxy settings: {ConfigFileName} must contain a JSON object; using defaults.");
                return new ProxySettings { Warnings = warnings };
            }

            bool diagnosticLog = ReadDiagnosticLog(document.RootElement, warnings);
            return new ProxySettings(diagnosticLog) { Warnings = warnings };
        }
        catch (JsonException exception)
        {
            warnings.Add($"Proxy settings: cannot parse {ConfigFileName} ({exception.Message}); using defaults.");
            return new ProxySettings { Warnings = warnings };
        }
        catch (IOException exception)
        {
            warnings.Add($"Proxy settings: cannot read {ConfigFileName} ({exception.Message}); using defaults.");
            return new ProxySettings { Warnings = warnings };
        }
        catch (UnauthorizedAccessException exception)
        {
            warnings.Add($"Proxy settings: cannot read {ConfigFileName} ({exception.Message}); using defaults.");
            return new ProxySettings { Warnings = warnings };
        }
    }

    /// <summary>Returns the full path of the proxy's config file.</summary>
    public static string GetConfigFilePath(string? configDirectory = null) =>
        Path.Combine(configDirectory ?? GetPlatformConfigDirectory(), ConfigFileName);

    /// <summary>
    /// Returns the per-OS HarnessShifter config directory. The service, the
    /// launcher, and the proxy all keep their state files here.
    /// </summary>
    public static string GetPlatformConfigDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "HarnessShifter");
        }

        if (OperatingSystem.IsMacOS())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", "HarnessShifter");
        }

        string? xdgConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrEmpty(xdgConfig))
        {
            return Path.Combine(xdgConfig, "HarnessShifter");
        }

        string linuxHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(linuxHome, ".config", "HarnessShifter");
    }

    private static bool ReadDiagnosticLog(JsonElement root, List<string> warnings)
    {
        if (!root.TryGetProperty(DiagnosticLogKey, out JsonElement value))
        {
            return DefaultDiagnosticLog;
        }

        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return value.GetBoolean();
        }

        warnings.Add(
            $"Proxy settings: '{DiagnosticLogKey}' has invalid value '{value.GetRawText()}'; " +
            $"using default {(DefaultDiagnosticLog ? "true" : "false")}.");
        return DefaultDiagnosticLog;
    }
}
