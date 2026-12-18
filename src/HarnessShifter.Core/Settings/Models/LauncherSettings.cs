using System.Text.Json.Serialization;

namespace HarnessShifter.Core.Settings;

public sealed record LauncherSettings
{
    /// <summary>
    /// The schema version this build reads and writes. Version 1 is the legacy
    /// plaintext-key shape and version 2 the legacy <c>backends</c> shape.
    /// Version 3 is the current shape without <c>maxCapturedOutputBytes</c>,
    /// and version 4 adds that field. <see cref="SettingsStore.LoadAsync"/>
    /// migrates older versions forward on read, so a fresh object and every
    /// file this tool writes carry the current version.
    /// </summary>
    public const int CurrentSchemaVersion = 4;

    [JsonPropertyName("providers")]
    public IList<Provider> Providers { get; init; } = [];

    [JsonPropertyName("defaultProvider")]
    public string DefaultProvider { get; init; } = string.Empty;

    /// <summary>
    /// The launcher-wide reasoning level saved by <c>--persist reasoning</c> or
    /// <c>config set defaultReasoningLevel</c>. A plain value only: the launcher
    /// applies it when a launch carries no per-run level, and writes that
    /// precedence rule elsewhere. Older builds that ignore unknown keys keep
    /// loading a file that carries it.
    /// </summary>
    [JsonPropertyName("defaultReasoningLevel")]
    public string DefaultReasoningLevel { get; init; } = string.Empty;

    /// <summary>
    /// Per-stream cap, in bytes, on harness output captured during a print-mode
    /// launch. Absent or null selects the 4 MiB default; zero disables the cap;
    /// a positive value is the cap in bytes. The launch flow applies the
    /// default and validates the value; GUI launches are exempt. This model
    /// stores the JSON value as-is.
    /// </summary>
    [JsonPropertyName("maxCapturedOutputBytes")]
    public long? MaxCapturedOutputBytes { get; set; }

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
}
