using System.Globalization;
using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.Core.Settings;

/// <summary>
/// The closed typed key set over <see cref="LauncherSettings"/>: exactly
/// <c>defaultProvider</c>, <c>defaultReasoningLevel</c>,
/// <c>maxCapturedOutputBytes</c>, read-only
/// <c>schemaVersion</c> and <c>providers</c> (names only), and the per-entry
/// fields <c>providers.&lt;name&gt;.endpoint</c>,
/// <c>providers.&lt;name&gt;.protocol</c>,
/// <c>providers.&lt;name&gt;.defaultModel</c>, and
/// <c>providers.&lt;name&gt;.sessionHeader</c>. Nothing here addresses secret
/// material, provider creation/deletion, or raw JSON paths - unknown or
/// unaddressable keys are usage errors. Model entries are deliberately not
/// scriptable: the catalog belongs to the <c>provider model</c> verbs.
/// </summary>
public static class ConfigKeyResolver
{
    /// <summary>The per-stream cap used when no value is stored.</summary>
    internal const long DefaultMaxCapturedOutputBytes = 4_194_304;

    /// <summary>The largest cap value accepted at set time and at launch time.</summary>
    internal const long MaxCapturedOutputBytesCeiling = 1_073_741_824;

    private static readonly string[] WritableProviderFields =
        ["endpoint", "protocol", "defaultModel", "sessionHeader"];

    /// <summary>Reads a typed key. Fails with <see cref="ConfigKeyFailure.UnknownKey"/> for anything outside the set.</summary>
    public static ConfigKeyResult Get(LauncherSettings settings, string key)
    {
        if (string.Equals(key, "defaultProvider", StringComparison.Ordinal))
        {
            return Ok(settings.DefaultProvider);
        }

        if (string.Equals(key, "defaultReasoningLevel", StringComparison.Ordinal))
        {
            return Ok(settings.DefaultReasoningLevel);
        }

        if (string.Equals(key, "maxCapturedOutputBytes", StringComparison.Ordinal))
        {
            return Ok(settings.MaxCapturedOutputBytes?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
        }

        if (string.Equals(key, "schemaVersion", StringComparison.Ordinal))
        {
            return Ok(settings.SchemaVersion.ToString(CultureInfo.InvariantCulture));
        }

        if (string.Equals(key, "providers", StringComparison.Ordinal))
        {
            // Names only - never endpoint, protocol, or key values.
            return Ok(string.Join(Environment.NewLine, settings.Providers.Select(b => b.Name)));
        }

        if (TryParseProviderFieldKey(key, out string name, out string field))
        {
            if (!WritableProviderFields.Contains(field, StringComparer.Ordinal))
            {
                return Fail(ConfigKeyFailure.UnknownKey, UnknownKeyMessage(key));
            }

            Result<Provider> found = FindProvider(settings, name);
            if (!found.Success)
            {
                return Fail(ConfigKeyFailure.UnaddressableKey, UnaddressableMessage(key, name));
            }

            Provider entry = found.Value;
            return field switch
            {
                "endpoint" => Ok(entry.BaseUri.ToString()),
                "protocol" => Ok(ProviderResolution.ProtocolName(entry.DefaultProtocol)),
                "defaultModel" => Ok(entry.DefaultModel ?? string.Empty),
                _ => Ok(entry.SessionHeader ?? string.Empty),
            };
        }

        return Fail(ConfigKeyFailure.UnknownKey, UnknownKeyMessage(key));
    }

    /// <summary>
    /// Writes a typed key. Mutates nothing on failure; on success either
    /// returns the updated settings snapshot (persist it) or marks the write
    /// <see cref="ConfigKeyResult.AlreadySatisfied"/> when no change was needed.
    /// </summary>
    public static ConfigKeyResult Set(LauncherSettings settings, string key, string value)
    {
        if (string.Equals(key, "defaultProvider", StringComparison.Ordinal))
        {
            return SetDefaultProvider(settings, value);
        }

        if (string.Equals(key, "defaultReasoningLevel", StringComparison.Ordinal))
        {
            // A plain global value: neither the provider-switch validation the
            // default pointer carries nor a config-file backup applies here -
            // this is a launcher-settings write, not a harness config action.
            return SetDefaultReasoningLevel(settings, value);
        }

        if (string.Equals(key, "maxCapturedOutputBytes", StringComparison.Ordinal))
        {
            return SetMaxCapturedOutputBytes(settings, value);
        }

        if (string.Equals(key, "schemaVersion", StringComparison.Ordinal))
        {
            return Fail(
                ConfigKeyFailure.ReadOnlyKey,
                "'schemaVersion' is read-only; it is stamped by the settings loader.");
        }

        if (string.Equals(key, "providers", StringComparison.Ordinal))
        {
            return Fail(
                ConfigKeyFailure.ReadOnlyKey,
                "'providers' is read-only; provider creation and deletion are not key-addressable - " +
                $"use '{ExecutableName.Value} provider add' and '{ExecutableName.Value} provider remove'.");
        }

        if (TryParseProviderFieldKey(key, out string name, out string field))
        {
            if (!WritableProviderFields.Contains(field, StringComparer.Ordinal))
            {
                return Fail(ConfigKeyFailure.UnknownKey, UnknownKeyMessage(key));
            }

            Result<Provider> found = FindProvider(settings, name);
            if (!found.Success)
            {
                return Fail(ConfigKeyFailure.UnaddressableKey, UnaddressableMessage(key, name));
            }

            return SetProviderField(settings, found.Value, key, field, value);
        }

        return Fail(ConfigKeyFailure.UnknownKey, UnknownKeyMessage(key));
    }

    /// <summary>
    /// Clears a global default or the capture cap. <c>defaultReasoningLevel</c>
    /// and <c>maxCapturedOutputBytes</c> are global and take no provider;
    /// <c>defaultModel</c> is scoped to one named provider, or to every provider
    /// when no name is supplied. Nothing outside the addressed value changes,
    /// and a clear of an already-empty value is idempotent.
    /// </summary>
    public static ConfigKeyResult Clear(LauncherSettings settings, string key, string? provider = null)
    {
        if (string.Equals(key, "defaultReasoningLevel", StringComparison.Ordinal))
        {
            return ClearReasoningLevel(settings, provider);
        }

        if (string.Equals(key, "maxCapturedOutputBytes", StringComparison.Ordinal))
        {
            return ClearMaxCapturedOutputBytes(settings, provider);
        }

        if (string.Equals(key, "defaultModel", StringComparison.Ordinal))
        {
            return provider is null
                ? ClearEveryDefaultModel(settings)
                : ClearOneDefaultModel(settings, provider);
        }

        return Fail(
            ConfigKeyFailure.UnknownKey,
            $"Unknown settings key '{key}' for 'config clear'. Clearable keys: " +
            "defaultReasoningLevel, defaultModel, maxCapturedOutputBytes.");
    }

    private static ConfigKeyResult ClearMaxCapturedOutputBytes(LauncherSettings settings, string? provider)
    {
        if (provider is not null)
        {
            return Fail(
                ConfigKeyFailure.InvalidValue,
                "'maxCapturedOutputBytes' is a global setting; do not name a provider.");
        }

        const string message = "maxCapturedOutputBytes cleared; the default applies.";
        if (settings.MaxCapturedOutputBytes is null)
        {
            return Cleared(settings, message);
        }

        return new ConfigKeyResult
        {
            Settings = settings with { MaxCapturedOutputBytes = null },
            Message = message,
        };
    }

    private static ConfigKeyResult ClearReasoningLevel(LauncherSettings settings, string? provider)
    {
        if (provider is not null)
        {
            return Fail(
                ConfigKeyFailure.InvalidValue,
                "'defaultReasoningLevel' is a global setting; do not name a provider.");
        }

        const string message = "Default reasoning level cleared.";
        if (string.IsNullOrEmpty(settings.DefaultReasoningLevel))
        {
            return Cleared(settings, message);
        }

        return new ConfigKeyResult
        {
            Settings = settings with { DefaultReasoningLevel = string.Empty },
            Message = message,
        };
    }

    private static ConfigKeyResult ClearOneDefaultModel(LauncherSettings settings, string provider)
    {
        int index = IndexOfProvider(settings.Providers, provider);
        if (index < 0)
        {
            return Fail(ConfigKeyFailure.UnknownProviderName, $"unknown provider name '{provider}'.");
        }

        Provider entry = settings.Providers[index];
        string message = $"Default model cleared for provider '{entry.Name}'.";
        if (entry.DefaultModel is null)
        {
            return Cleared(settings, message);
        }

        settings.Providers[index] = entry with { DefaultModel = null };
        return new ConfigKeyResult { Settings = settings, Message = message };
    }

    private static ConfigKeyResult ClearEveryDefaultModel(LauncherSettings settings)
    {
        const string message = "Default model cleared for all providers.";
        if (settings.Providers.All(b => b.DefaultModel is null))
        {
            return Cleared(settings, message);
        }

        for (int index = 0; index < settings.Providers.Count; index++)
        {
            settings.Providers[index] = settings.Providers[index] with { DefaultModel = null };
        }

        return new ConfigKeyResult { Settings = settings, Message = message };
    }

    private static ConfigKeyResult Cleared(LauncherSettings settings, string message) =>
        new() { AlreadySatisfied = true, Settings = settings, Message = message };

    private static ConfigKeyResult SetProviderField(
        LauncherSettings settings, Provider entry, string key, string field, string value)
    {
        switch (field)
        {
            case "endpoint":
                if (!EndpointValidator.TryParse(value, out Uri? uri))
                {
                    return Fail(ConfigKeyFailure.InvalidValue, EndpointValidator.ErrorMessage(value));
                }

                return ApplyField(settings, entry, key, entry with { BaseUri = uri });

            case "protocol":
                ProtocolKind? kind = ProviderResolution.TryParseProtocol(value);
                if (kind is null)
                {
                    return Fail(
                        ConfigKeyFailure.InvalidValue,
                        $"Invalid protocol '{value}'. Must be one of: {string.Join(", ", ProtocolParser.Names)}");
                }

                return ApplyField(settings, entry, key, entry with { DefaultProtocol = kind.Value });

            case "sessionHeader":
                // An empty value is the built-in opt-out, so a user can undo
                // a header without editing the settings file by hand.
                if (string.IsNullOrWhiteSpace(value))
                {
                    return ApplyField(settings, entry, key, entry with { SessionHeader = null })
                        with { Message = $"{key} unset; no session header is sent." };
                }

                if (!SessionHeaderValidator.IsValid(value))
                {
                    return Fail(
                        ConfigKeyFailure.InvalidValue,
                        $"Invalid session header '{value}': use an HTTP header name made of letters, " +
                        "digits, and !#$%&'*+-.^_`|~ characters.");
                }

                return ApplyField(settings, entry, key, entry with { SessionHeader = value });

            default:
                return ApplyField(settings, entry, key, entry with { DefaultModel = value });
        }
    }

    /// <summary>
    /// Writes the global reasoning default verbatim: no provider-scoping, no
    /// validation against a provider list, and no backup markers. Idempotent -
    /// re-writing the same level marks the write already satisfied.
    /// </summary>
    private static ConfigKeyResult SetDefaultReasoningLevel(LauncherSettings settings, string value)
    {
        if (string.Equals(settings.DefaultReasoningLevel, value, StringComparison.Ordinal))
        {
            return new ConfigKeyResult
            {
                AlreadySatisfied = true,
                Settings = settings,
                Message = $"Default reasoning level set to '{value}'.",
            };
        }

        return new ConfigKeyResult
        {
            Settings = settings with { DefaultReasoningLevel = value },
            Message = $"Default reasoning level set to '{value}'.",
        };
    }

    /// <summary>
    /// Stores a plain non-negative byte count. Only digits parse, and the
    /// ceiling is fixed here and cannot be configured. A refusal leaves the
    /// settings untouched.
    /// </summary>
    private static ConfigKeyResult SetMaxCapturedOutputBytes(LauncherSettings settings, string value)
    {
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long bytes)
            || bytes > MaxCapturedOutputBytesCeiling)
        {
            return Fail(
                ConfigKeyFailure.InvalidValue,
                $"Invalid maxCapturedOutputBytes '{value}': use a whole number of bytes from 0 to {MaxCapturedOutputBytesCeiling}.");
        }

        return new ConfigKeyResult
        {
            Settings = settings with { MaxCapturedOutputBytes = bytes },
            Message = $"maxCapturedOutputBytes set to {bytes.ToString(CultureInfo.InvariantCulture)}.",
        };
    }

    /// <summary>
    /// The sole write path for the default pointer: validates the name against
    /// the saved entries (exit-8 class on failure, via the caller's mapping of
    /// <see cref="ConfigKeyFailure.UnknownProviderName"/>), succeeds idempotently
    /// when already default, and stores the canonical entry name.
    /// </summary>
    private static ConfigKeyResult SetDefaultProvider(LauncherSettings settings, string value)
    {
        ProviderResolutionResult resolution = ProviderResolution.ResolveEntry(settings, value);

        Provider entry;
        switch (resolution)
        {
            case ProviderResolutionResult.Resolved { Launch: LaunchResolution.ProviderCase providerCase }:
                entry = providerCase.Provider;
                break;

            case ProviderResolutionResult.Failed failed:
                // With no overrides supplied this failure is always the unknown-name class.
                return Fail(ConfigKeyFailure.UnknownProviderName, failed.Message);

            default:
                // EmptySettings is unreachable: the written value is a required
                // name, so resolution either finds the entry or fails.
                return Fail(ConfigKeyFailure.UnknownProviderName, $"unknown provider name '{value}'.");
        }

        if (string.Equals(settings.DefaultProvider, entry.Name, StringComparison.OrdinalIgnoreCase))
        {
            return new ConfigKeyResult
            {
                AlreadySatisfied = true,
                Settings = settings,
                Message = $"Default provider set to '{entry.Name}'.",
            };
        }

        return new ConfigKeyResult
        {
            Settings = settings with { DefaultProvider = entry.Name },
            Message = $"Default provider set to '{entry.Name}'.",
        };
    }

    private static ConfigKeyResult ApplyField(LauncherSettings settings, Provider entry, string key, Provider updated)
    {
        // Field writes never create entries and never touch ApiKey: only the
        // addressed field changes.
        int index = IndexOfProvider(settings.Providers, entry.Name);

        if (index >= 0)
        {
            settings.Providers[index] = updated;
        }
        else
        {
            settings.Providers.Add(updated);
        }

        return new ConfigKeyResult
        {
            Settings = settings,
            Message = $"{key} set to {DescribeField(key, updated)}",
        };
    }

    private static string DescribeField(string key, Provider updated) =>
        key.EndsWith(".endpoint", StringComparison.Ordinal)
            ? updated.BaseUri.ToString()
            : key.EndsWith(".protocol", StringComparison.Ordinal)
                ? ProviderResolution.ProtocolName(updated.DefaultProtocol)
                : key.EndsWith(".sessionHeader", StringComparison.Ordinal)
                    ? updated.SessionHeader ?? string.Empty
                    : updated.DefaultModel ?? string.Empty;

    /// <summary>
    /// Splits <c>providers.&lt;name&gt;.&lt;field&gt;</c> into its two trailing
    /// segments. False for anything else, including keys with extra dots or a
    /// missing field segment.
    /// </summary>
    private static bool TryParseProviderFieldKey(string key, out string name, out string field)
    {
        name = string.Empty;
        field = string.Empty;

        const string prefix = "providers.";
        if (!key.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        string rest = key[prefix.Length..];
        int separator = rest.IndexOf('.');
        if (separator <= 0 || separator == rest.Length - 1)
        {
            return false;
        }

        name = rest[..separator];
        field = rest[(separator + 1)..];
        return !field.Contains('.', StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Case-insensitive provider-name lookup over the entries list. Returns the
    /// zero-based index, or -1 when no entry matches.
    /// </summary>
    internal static int IndexOfProvider(IList<Provider> providers, string name)
    {
        for (int index = 0; index < providers.Count; index++)
        {
            if (string.Equals(providers[index].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private static Result<Provider> FindProvider(LauncherSettings settings, string name) =>
        settings.Providers.FirstOrDefault(b =>
            string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)) is { } match
            ? Result.Ok(match)
            : Result.Fail<Provider>("");

    private static ConfigKeyResult Ok(string value) =>
        new() { Value = value, Message = value };

    private static ConfigKeyResult Fail(ConfigKeyFailure failure, string message) =>
        new() { Failure = failure, Message = message };

    private static string UnknownKeyMessage(string key) =>
        $"Unknown settings key '{key}'. Valid keys: defaultProvider, defaultReasoningLevel, " +
        "maxCapturedOutputBytes, schemaVersion, providers, providers.<name>.endpoint, " +
        "providers.<name>.protocol, providers.<name>.defaultModel, providers.<name>.sessionHeader.";

    private static string UnaddressableMessage(string key, string name) =>
        $"Unknown settings key '{key}': no provider entry named '{name}'. " +
        $"Provider creation is not key-addressable; use '{ExecutableName.Value} provider add'.";
}
