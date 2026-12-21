using System.Text.Json;

namespace HarnessShifter.Core.Settings;

/// <summary>
/// Failure raised when the settings file cannot be parsed as JSON at all, as
/// distinct from a readable document whose declared schema version this build
/// does not support (<see cref="UnsupportedSettingsSchemaException"/>). The
/// message carries the path and the parse position only - never the raw JSON
/// text, which could contain a credential - and states that the file was left
/// untouched. Callers map this to exit code 7 (ConfigRestoreFailure).
/// </summary>
public sealed class SettingsFileFormatException : Exception
{
    private SettingsFileFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public static SettingsFileFormatException Invalid(string path, JsonException innerException) =>
        new(
            $"The settings file '{path}' is not valid JSON " +
            $"(line {innerException.LineNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}, " +
            $"byte {innerException.BytePositionInLine?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}). " +
            "The file was left untouched. Fix or delete it, then try again.",
            innerException);
}
