using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>
/// Settings for the session ID manager. Every value has an in-code default, so
/// a missing file is a normal startup. <see cref="Load"/> reads the service's
/// own JSON file and puts any startup warnings in <see cref="Warnings"/> for
/// the host to log. A bad value never stops the service.
/// </summary>
/// <remarks>
/// The classifier owns the structural conditions, non-streaming and exactly
/// one message. Only the two numeric thresholds are configurable here. The
/// settings file carries no secret material.
/// </remarks>
public sealed record ServiceSettings
{
    /// <summary>Name of the service's config file in the per-OS config directory.</summary>
    public const string ConfigFileName = "hshifter-sessionid-manager.json";

    /// <summary>Default upper bound on message text length for an auxiliary request.</summary>
    public const int DefaultMaxMessageTextCharacters = 240;

    /// <summary>Default upper bound on a positive limit field for an auxiliary request.</summary>
    public const int DefaultMaxLimitValue = 64;

    /// <summary>Default node cap, excluding the prefix tree's root sentinel.</summary>
    public const int DefaultNodeCap = 10_000;

    /// <summary>Default length of the recency window used when a chain diverges.</summary>
    public const int DefaultUnwindWindowMinutes = 30;

    /// <summary>Evidence logging is off until a config file turns it on.</summary>
    public const bool DefaultLoggingEnabled = false;

    /// <summary>Default evidence log file name.</summary>
    public const string DefaultLogSinkPath = "hshifter-sessionid-manager.ndjson";

    /// <summary>Default loopback listen port.</summary>
    public const int DefaultListenPort = 8420;

    /// <summary>Default route for the classify endpoint.</summary>
    public const string DefaultEndpointPath = "/classify";

    /// <summary>
    /// Identifier the health route returns as its <c>service</c> value. The
    /// launcher checks it so any process answering on the port does not count
    /// as this service.
    /// </summary>
    public const string HealthServiceIdentifier = "hshifter-sessionid-manager";

    private const string MaxMessageTextCharactersKey = "maxMessageTextCharacters";
    private const string MaxLimitValueKey = "maxLimitValue";
    private const string NodeCapKey = "nodeCap";
    private const string UnwindWindowMinutesKey = "unwindWindowMinutes";
    private const string LoggingEnabledKey = "loggingEnabled";
    private const string LogSinkPathKey = "logSinkPath";
    private const string ListenPortKey = "listenPort";
    private const string EndpointPathKey = "endpointPath";

    /// <summary>Maximum message text length that still classifies as auxiliary.</summary>
    [JsonPropertyName(MaxMessageTextCharactersKey)]
    public int MaxMessageTextCharacters { get; init; } = DefaultMaxMessageTextCharacters;

    /// <summary>Maximum positive limit field value that still classifies as auxiliary.</summary>
    [JsonPropertyName(MaxLimitValueKey)]
    public int MaxLimitValue { get; init; } = DefaultMaxLimitValue;

    /// <summary>Maximum number of prefix tree nodes, excluding the root sentinel.</summary>
    [JsonPropertyName(NodeCapKey)]
    public int NodeCap { get; init; } = DefaultNodeCap;

    /// <summary>Recency window applied when a registered chain diverges.</summary>
    public TimeSpan UnwindWindow { get; init; } = TimeSpan.FromMinutes(DefaultUnwindWindowMinutes);

    /// <summary>Whether the evidence log sink writes entries.</summary>
    [JsonPropertyName(LoggingEnabledKey)]
    public bool LoggingEnabled { get; init; } = DefaultLoggingEnabled;

    /// <summary>
    /// Path of the evidence log sink. A relative value is anchored to the
    /// config directory by the sink, not resolved against the working
    /// directory of the detached service process.
    /// </summary>
    [JsonPropertyName(LogSinkPathKey)]
    public string LogSinkPath { get; init; } = DefaultLogSinkPath;

    /// <summary>Port the host listens on for loopback requests.</summary>
    [JsonPropertyName(ListenPortKey)]
    public int ListenPort { get; init; } = DefaultListenPort;

    /// <summary>Route the host registers for classify calls.</summary>
    [JsonPropertyName(EndpointPathKey)]
    public string EndpointPath { get; init; } = DefaultEndpointPath;

    /// <summary>
    /// Warnings from the last load. Each entry names the key that fell back and
    /// the default that replaced it. The host logs these at startup.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>
    /// Reads <paramref name="configDirectory"/>, or the per-OS HarnessShifter
    /// config directory when it is null. A missing file, bad JSON, or a bad
    /// value produces the in-code default for that value and a warning in
    /// <see cref="Warnings"/>. This method does not throw for config problems.
    /// </summary>
    public static ServiceSettings Load(string? configDirectory = null)
    {
        string path = GetConfigFilePath(configDirectory);
        if (!File.Exists(path))
        {
            return new ServiceSettings();
        }

        List<string> warnings = [];
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            return Read(document.RootElement, warnings);
        }
        catch (JsonException exception)
        {
            warnings.Add($"Session settings: cannot parse {ConfigFileName} ({exception.Message}); using defaults.");
            return new ServiceSettings { Warnings = warnings };
        }
        catch (IOException exception)
        {
            warnings.Add($"Session settings: cannot read {ConfigFileName} ({exception.Message}); using defaults.");
            return new ServiceSettings { Warnings = warnings };
        }
        catch (UnauthorizedAccessException exception)
        {
            warnings.Add($"Session settings: cannot read {ConfigFileName} ({exception.Message}); using defaults.");
            return new ServiceSettings { Warnings = warnings };
        }
    }

    /// <summary>Returns the full path of the service's config file.</summary>
    public static string GetConfigFilePath(string? configDirectory = null) =>
        Path.Combine(configDirectory ?? GetPlatformConfigDirectory(), ConfigFileName);

    /// <summary>
    /// Returns the per-OS HarnessShifter config directory. The launcher keeps
    /// its own settings file in the same directory.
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

    private static ServiceSettings Read(JsonElement root, List<string> warnings)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            warnings.Add($"Session settings: {ConfigFileName} must contain a JSON object; using defaults.");
            return new ServiceSettings { Warnings = warnings };
        }

        return new ServiceSettings
        {
            MaxMessageTextCharacters = ReadPositiveInt(root, MaxMessageTextCharactersKey, DefaultMaxMessageTextCharacters, warnings),
            MaxLimitValue = ReadPositiveInt(root, MaxLimitValueKey, DefaultMaxLimitValue, warnings),
            NodeCap = ReadPositiveInt(root, NodeCapKey, DefaultNodeCap, warnings),
            UnwindWindow = TimeSpan.FromMinutes(ReadPositiveInt(root, UnwindWindowMinutesKey, DefaultUnwindWindowMinutes, warnings)),
            LoggingEnabled = ReadBool(root, LoggingEnabledKey, DefaultLoggingEnabled, warnings),
            LogSinkPath = ReadText(root, LogSinkPathKey, DefaultLogSinkPath, warnings),
            ListenPort = ReadInt(root, ListenPortKey, DefaultListenPort, 1, IPEndPoint.MaxPort, warnings),
            EndpointPath = ReadEndpointPath(root, EndpointPathKey, DefaultEndpointPath, warnings),
            Warnings = warnings,
        };
    }

    private static int ReadPositiveInt(JsonElement root, string key, int fallback, List<string> warnings) =>
        ReadInt(root, key, fallback, minimum: 1, maximum: int.MaxValue, warnings);

    private static int ReadInt(
        JsonElement root,
        string key,
        int fallback,
        int minimum,
        int maximum,
        List<string> warnings)
    {
        if (!root.TryGetProperty(key, out JsonElement value))
        {
            return fallback;
        }

        if (value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out int parsed)
            && parsed >= minimum
            && parsed <= maximum)
        {
            return parsed;
        }

        Warn(warnings, key, value, fallback.ToString(CultureInfo.InvariantCulture));
        return fallback;
    }

    private static bool ReadBool(JsonElement root, string key, bool fallback, List<string> warnings)
    {
        if (!root.TryGetProperty(key, out JsonElement value))
        {
            return fallback;
        }

        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return value.GetBoolean();
        }

        Warn(warnings, key, value, fallback ? "true" : "false");
        return fallback;
    }

    private static string ReadText(JsonElement root, string key, string fallback, List<string> warnings)
    {
        if (!root.TryGetProperty(key, out JsonElement value))
        {
            return fallback;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            string? text = value.GetString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
        }

        Warn(warnings, key, value, fallback);
        return fallback;
    }

    private static string ReadEndpointPath(JsonElement root, string key, string fallback, List<string> warnings)
    {
        if (!root.TryGetProperty(key, out JsonElement value))
        {
            return fallback;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            string? text = value.GetString();
            if (IsValidEndpointPath(text))
            {
                return text!;
            }
        }

        Warn(warnings, key, value, fallback);
        return fallback;
    }

    // A bad value must never stop the service, so anything the host's route
    // parser would reject (unbalanced or empty template parameters,
    // whitespace, query/fragment markers, empty segments) falls back here
    // instead of throwing at MapPost time.
    private static bool IsValidEndpointPath(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.StartsWith('/'))
        {
            return false;
        }

        if (text.Any(character =>
            char.IsWhiteSpace(character) || char.IsControl(character) || character is '?' or '#'))
        {
            return false;
        }

        if (text.Length > 1 && text.Contains("//", StringComparison.Ordinal))
        {
            return false;
        }

        int parameterStart = -1;
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (character == '{')
            {
                if (parameterStart >= 0)
                {
                    return false;
                }

                parameterStart = index + 1;
            }
            else if (character == '}')
            {
                if (parameterStart < 0
                    || !IsValidRouteParameter(text.AsSpan(parameterStart, index - parameterStart)))
                {
                    return false;
                }

                parameterStart = -1;
            }
        }

        return parameterStart < 0;
    }

    private static bool IsValidRouteParameter(ReadOnlySpan<char> parameter)
    {
        // Template forms: {name}, {name?}, {*name}, {name:constraint}, {name:constraint?}
        ReadOnlySpan<char> span = parameter.Trim();
        if (span.StartsWith("*"))
        {
            span = span[1..];
        }

        if (span.EndsWith("?"))
        {
            span = span[..^1];
        }

        int separator = span.IndexOf(':');
        ReadOnlySpan<char> name = separator >= 0 ? span[..separator] : span;
        if (name.IsEmpty || !name.ToString().All(character => char.IsLetterOrDigit(character) || character == '_'))
        {
            return false;
        }

        return separator < 0 || IsValidRouteConstraints(span[(separator + 1)..]);
    }

    // Unknown constraint names and bad constraint arguments fail here. Passing
    // them to the route matcher would throw at MapPost time instead, so the
    // caller falls back to the default endpoint path with a warning.
    private static bool IsValidRouteConstraints(ReadOnlySpan<char> constraints)
    {
        while (!constraints.IsEmpty)
        {
            int nameLength = 0;
            while (nameLength < constraints.Length && char.IsLetter(constraints[nameLength]))
            {
                nameLength++;
            }

            if (nameLength == 0)
            {
                return false;
            }

            ReadOnlySpan<char> name = constraints[..nameLength];
            ReadOnlySpan<char> rest = constraints[nameLength..];
            ReadOnlySpan<char> arguments = default;
            bool hasArguments = false;
            if (rest.StartsWith("("))
            {
                if (!TryReadConstraintArguments(rest, out arguments, out rest))
                {
                    return false;
                }

                hasArguments = true;
            }

            if (!IsValidRouteConstraint(name, arguments, hasArguments))
            {
                return false;
            }

            if (rest.IsEmpty)
            {
                return true;
            }

            if (!rest.StartsWith(":"))
            {
                return false;
            }

            constraints = rest[1..];
        }

        return false;
    }

    private static bool TryReadConstraintArguments(
        ReadOnlySpan<char> rest,
        out ReadOnlySpan<char> arguments,
        out ReadOnlySpan<char> remainder)
    {
        int depth = 0;
        for (int index = 0; index < rest.Length; index++)
        {
            char character = rest[index];
            if (character == '\\' && index + 1 < rest.Length)
            {
                index++;
                continue;
            }

            if (character == '(')
            {
                depth++;
            }
            else if (character == ')')
            {
                depth--;
                if (depth == 0)
                {
                    arguments = rest[1..index];
                    remainder = rest[(index + 1)..];
                    return true;
                }
            }
        }

        arguments = default;
        remainder = default;
        return false;
    }

    private static bool IsValidRouteConstraint(ReadOnlySpan<char> name, ReadOnlySpan<char> arguments, bool hasArguments)
    {
        if (IsNoArgumentConstraint(name))
        {
            return !hasArguments;
        }

        if (name.Equals("minlength", StringComparison.OrdinalIgnoreCase)
            || name.Equals("maxlength", StringComparison.OrdinalIgnoreCase))
        {
            return hasArguments && TryReadNonNegativeInt(arguments, out _);
        }

        if (name.Equals("length", StringComparison.OrdinalIgnoreCase))
        {
            return hasArguments
                && (TryReadNonNegativeInt(arguments, out _)
                    || TryReadOrderedIntPair(arguments));
        }

        if (name.Equals("min", StringComparison.OrdinalIgnoreCase)
            || name.Equals("max", StringComparison.OrdinalIgnoreCase))
        {
            return hasArguments
                && long.TryParse(arguments, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        }

        if (name.Equals("range", StringComparison.OrdinalIgnoreCase))
        {
            return hasArguments && TryReadOrderedPair(arguments, allowNegative: true);
        }

        if (name.Equals("regex", StringComparison.OrdinalIgnoreCase))
        {
            return hasArguments && IsValidRegexPattern(arguments);
        }

        return false;
    }

    private static bool IsValidRegexPattern(ReadOnlySpan<char> arguments)
    {
        if (arguments.IsEmpty)
        {
            return false;
        }

        try
        {
            _ = new Regex(arguments.ToString(), RegexOptions.None, TimeSpan.FromSeconds(1));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsNoArgumentConstraint(ReadOnlySpan<char> name) =>
        name.Equals("alpha", StringComparison.OrdinalIgnoreCase)
        || name.Equals("bool", StringComparison.OrdinalIgnoreCase)
        || name.Equals("datetime", StringComparison.OrdinalIgnoreCase)
        || name.Equals("decimal", StringComparison.OrdinalIgnoreCase)
        || name.Equals("double", StringComparison.OrdinalIgnoreCase)
        || name.Equals("file", StringComparison.OrdinalIgnoreCase)
        || name.Equals("float", StringComparison.OrdinalIgnoreCase)
        || name.Equals("guid", StringComparison.OrdinalIgnoreCase)
        || name.Equals("int", StringComparison.OrdinalIgnoreCase)
        || name.Equals("long", StringComparison.OrdinalIgnoreCase)
        || name.Equals("nonfile", StringComparison.OrdinalIgnoreCase)
        || name.Equals("required", StringComparison.OrdinalIgnoreCase);

    private static bool TryReadNonNegativeInt(ReadOnlySpan<char> text, out int value) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 0;

    // The length constraint takes int bounds (like its single-value form);
    // a pair outside int range would fail when the route matcher parses it.
    // The range constraint below keeps its long parser.
    private static bool TryReadOrderedIntPair(ReadOnlySpan<char> arguments)
    {
        int separator = arguments.IndexOf(',');
        if (separator < 0 || arguments[(separator + 1)..].IndexOf(',') >= 0)
        {
            return false;
        }

        ReadOnlySpan<char> first = arguments[..separator].Trim();
        ReadOnlySpan<char> second = arguments[(separator + 1)..].Trim();
        return int.TryParse(first, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minimum)
            && int.TryParse(second, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maximum)
            && minimum >= 0
            && maximum >= 0
            && minimum <= maximum;
    }

    private static bool TryReadOrderedPair(ReadOnlySpan<char> arguments, bool allowNegative)
    {
        int separator = arguments.IndexOf(',');
        if (separator < 0 || arguments[(separator + 1)..].IndexOf(',') >= 0)
        {
            return false;
        }

        ReadOnlySpan<char> first = arguments[..separator].Trim();
        ReadOnlySpan<char> second = arguments[(separator + 1)..].Trim();
        return long.TryParse(first, NumberStyles.Integer, CultureInfo.InvariantCulture, out long minimum)
            && long.TryParse(second, NumberStyles.Integer, CultureInfo.InvariantCulture, out long maximum)
            && minimum <= maximum
            && (allowNegative || (minimum >= 0 && maximum >= 0));
    }

    private static void Warn(List<string> warnings, string key, JsonElement value, string fallback) =>
        warnings.Add($"Session settings: '{key}' has invalid value '{value.GetRawText()}'; using default {fallback}.");
}
