/*
    HarnessShifter - Copyright (c) Alastair Lundy 2026
    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System.Globalization;
using HarnessShifter.Cli.Wizard;
using HarnessShifter.Core.Execution.Abstractions;
using HarnessShifter.Core.Launch.Abstractions;

namespace HarnessShifter.Cli.Commands;

public sealed class ConfigCommand : Command
{
    private readonly SettingsStore _settingsStore;
    private readonly ISecureKeyStore _keyStore;
    private readonly IConfirmationPrompt _confirmationPrompt;
    private readonly ITerminalProbe _terminalProbe;

    public ConfigCommand()
        : this(
            new SettingsStore(),
            SecureKeyStoreFactory.Create(SettingsStore.GetPlatformConfigDirectory()),
            new ChoiceConfirmationPrompt(new SpectreConsoleAbstraction()),
            new TerminalProbe())
    {
    }

    internal ConfigCommand(
        SettingsStore settingsStore,
        ISecureKeyStore keyStore,
        IConfirmationPrompt confirmationPrompt,
        ITerminalProbe terminalProbe)
        : base("config", "Show and manage saved default configuration")
    {
        _settingsStore = settingsStore;
        _keyStore = keyStore;
        _confirmationPrompt = confirmationPrompt;
        _terminalProbe = terminalProbe;

        Add(CreateShowCommand());
        Add(CreateGetCommand());
        Add(CreateSetCommand());
        Add(CreateClearCommand());
        Add(CreateResetCommand());
        Add(CreatePathCommand());
    }

    private Command CreateShowCommand()
    {
        Command command = new("show", "Display the current defaults and the output capture cap");

        command.SetAction(async (result, cancellationToken) =>
        {
            (LauncherSettings settings, int loadExitCode) =
                await TryLoadSettingsAsync(_settingsStore, cancellationToken).ConfigureAwait(true);
            if (loadExitCode != 0)
            {
                return loadExitCode;
            }

            Provider? backend = ResolveDefaultProvider(settings);

            if (backend is null)
            {
                Console.WriteLine("No default provider configured.");
                if (settings.Providers.Count > 0)
                {
                    Console.WriteLine(
                        $"Run '{ExecutableName.Value} config set defaultProvider <name>' to select one of the saved entries.");
                }
                else
                {
                    Console.WriteLine(
                        $"Run '{ExecutableName.Value} provider add <name> --endpoint <url> --protocol <protocol>' " +
                        "to create one.");
                }
            }
            else
            {
                Console.WriteLine($"Endpoint: {backend.BaseUri}");
                Console.WriteLine($"Protocol: {FormatProtocol(backend.DefaultProtocol)}");
                Console.WriteLine($"Saved key: {(string.IsNullOrEmpty(backend.ApiKey) ? "(not set)" : "(set)")}");
                Console.WriteLine($"Default model: {backend.DefaultModel ?? "(not set)"}");
            }

            // Launch ignores a stored cap outside the supported range and
            // uses the default. Show displays that default for a negative
            // or over-ceiling value. A stored 0 is in range, so show
            // displays 0.
            long effectiveCap = settings.MaxCapturedOutputBytes is { } storedCap
                && storedCap >= 0
                && storedCap <= ConfigKeyResolver.MaxCapturedOutputBytesCeiling
                    ? storedCap
                    : ConfigKeyResolver.DefaultMaxCapturedOutputBytes;
            string effectiveCapText = effectiveCap.ToString(CultureInfo.InvariantCulture);
            Console.WriteLine($"maxCapturedOutputBytes: {effectiveCapText}");
            return 0;
        });

        return command;
    }

    private Command CreatePathCommand()
    {
        // Read-only by construction: the path is a property of the store, so
        // the action never loads (and therefore never migrates or writes) the
        // settings file, and reports only that location - never the
        // credential-store one.
        Command command = new("path", "Print the settings file path");
        command.SetAction(_ =>
        {
            Console.WriteLine(_settingsStore.SettingsFilePath);
            return 0;
        });
        return command;
    }

    private Command CreateGetCommand()
    {
        Argument<string> keyArg = new("key")
        {
            Description =
                "The typed settings key: defaultProvider, defaultReasoningLevel, " +
                "maxCapturedOutputBytes, schemaVersion, providers, providers.<name>.endpoint, " +
                "providers.<name>.protocol, providers.<name>.defaultModel, or " +
                "providers.<name>.sessionHeader",
        };

        Command cmd = new("get", "Read a non-secret setting by its typed key") { keyArg };

        cmd.SetAction(async (result, cancellationToken) =>
        {
            string key = result.GetRequiredValue(keyArg);

            (LauncherSettings settings, int loadExitCode) =
                await TryLoadSettingsAsync(_settingsStore, cancellationToken).ConfigureAwait(true);
            if (loadExitCode != 0)
            {
                return loadExitCode;
            }

            ConfigKeyResult read = ConfigKeyResolver.Get(settings, key);
            if (!read.IsSuccess)
            {
                await Console.Error.WriteLineAsync(read.Message).ConfigureAwait(true);
                return ExitCodeFor(read.Failure);
            }

            Console.WriteLine(read.Value);
            return 0;
        });

        return cmd;
    }

    private Command CreateSetCommand()
    {
        Argument<string> keyArg = new("key")
        {
            Description =
                "The typed settings key: defaultProvider, defaultReasoningLevel, " +
                "maxCapturedOutputBytes, providers.<name>.endpoint, providers.<name>.protocol, " +
                "providers.<name>.defaultModel, or providers.<name>.sessionHeader",
        };
        Argument<string> valueArg = new("value")
        {
            Description = "The new value for the key",
        };

        Command command = new("set", "Write a non-secret setting by its typed key") { keyArg, valueArg };

        command.SetAction(async (result, cancellationToken) =>
        {
            string key = result.GetRequiredValue(keyArg);
            string value = result.GetRequiredValue(valueArg);

            return await RunConfigUpdateAsync(
                current => ConfigKeyResolver.Set(current, key, value),
                "config set",
                cancellationToken).ConfigureAwait(true);
        });

        return command;
    }

    private Command CreateClearCommand()
    {
        Argument<string> keyArg = new("key")
        {
            Description = "The default to clear: defaultReasoningLevel, defaultModel, or maxCapturedOutputBytes",
        };
        Argument<string?> providerArg = new("provider")
        {
            Description =
                "For defaultModel, the provider whose default model to clear; " +
                "omit to clear every provider's default model",
            Arity = ArgumentArity.ZeroOrOne,
        };

        Command command = new("clear", "Clear a saved default without removing provider entries")
        {
            keyArg,
            providerArg,
        };

        command.SetAction(async (result, cancellationToken) =>
        {
            string key = result.GetRequiredValue(keyArg);
            string? provider = result.GetValue(providerArg);

            return await RunConfigUpdateAsync(
                current => ConfigKeyResolver.Clear(current, key, provider),
                "config clear",
                cancellationToken).ConfigureAwait(true);
        });

        return command;
    }

    // Applies one typed-key update to the record as loaded inside the
    // settings lock. A snapshot loaded earlier can be stale by the time
    // this update runs. Saving that snapshot could overwrite a concurrent
    // write, such as a new capture cap, with stale values. An
    // already-satisfied update returns null from the delegate, and
    // UpdateAsync skips the update save. Load-time recovery or migration
    // may already have rewritten the file first.
    private async Task<int> RunConfigUpdateAsync(
        Func<LauncherSettings, ConfigKeyResult> apply,
        string actionName,
        CancellationToken cancellationToken)
    {
        (_, int loadExitCode) =
            await TryLoadSettingsAsync(_settingsStore, cancellationToken).ConfigureAwait(true);
        if (loadExitCode != 0)
        {
            return loadExitCode;
        }

        ConfigKeyResult? result = null;
        int updateExitCode = await TryUpdateSettingsAsync(_settingsStore, current =>
        {
            result = apply(current);
            if (result.IsSuccess && !result.AlreadySatisfied && result.Settings is null)
            {
                throw new InvalidOperationException($"A successful {actionName} must carry the settings snapshot to persist.");
            }

            return result.IsSuccess && !result.AlreadySatisfied ? result.Settings : null;
        }, cancellationToken).ConfigureAwait(true);
        if (updateExitCode != 0)
        {
            return updateExitCode;
        }

        if (result is null)
        {
            throw new InvalidOperationException($"The {actionName} update did not run.");
        }

        if (!result.IsSuccess)
        {
            await Console.Error.WriteLineAsync(result.Message).ConfigureAwait(true);
            return ExitCodeFor(result.Failure);
        }

        Console.WriteLine(result.Message);
        return 0;
    }

    private Command CreateResetCommand()
    {
        Option<bool> yesOption = new("--yes")
        {
            Description =
                "Skip the Yes/No confirmation and wipe the saved configuration without a prompt",
        };

        Command command = new("reset", "Remove every saved provider, default, and stored key")
        {
            yesOption,
        };

        command.SetAction(async (result, cancellationToken) =>
        {
            bool skipConfirmation = result.GetValue(yesOption);

            // A wipe is destructive: without an explicit --yes it is only
            // offered where a person can answer the selection prompt. This
            // gate runs before any settings load, so declining (or refusing)
            // leaves the file - including any load-time migration - untouched.
            if (!skipConfirmation && !_terminalProbe.IsInteractiveTerminal)
            {
                await Console.Error.WriteLineAsync(
                    "config reset needs an interactive terminal to confirm. " +
                    "Re-run with 'config reset --yes' to wipe the saved configuration without a prompt.")
                    .ConfigureAwait(true);
                return (int)LaunchExitCode.UsageError;
            }

            if (!skipConfirmation)
            {
                bool confirmed = await _confirmationPrompt.ConfirmAsync(
                        "Reset all saved providers, defaults, and stored keys? This cannot be undone.",
                        cancellationToken)
                    .ConfigureAwait(true);
                if (!confirmed)
                {
                    Console.WriteLine("Reset cancelled; nothing was changed.");
                    return 0;
                }
            }

            return await WipeSettingsAsync(cancellationToken).ConfigureAwait(true);
        });

        return command;
    }

    private async Task<int> WipeSettingsAsync(CancellationToken cancellationToken)
    {
        // Same semantics as 'provider remove': a stored reference is deleted
        // while a legacy plaintext key has no record to remove, and a
        // credential-store failure is reported but never blocks the wipe.
        // The delegate records the references and clears the settings; the
        // credentials are deleted only after that save succeeds, while the
        // settings lock is still held. A failed save leaves every credential
        // in place.
        List<(string ProviderName, string Reference)> credentialsToDelete = [];
        List<string> keyFailures = [];
        int exitCode = await TryWipeSettingsAsync(credentialsToDelete, keyFailures, cancellationToken)
            .ConfigureAwait(true);
        if (exitCode != 0)
        {
            return exitCode;
        }

        Console.WriteLine("Saved configuration reset.");
        if (keyFailures.Count > 0)
        {
            await Console.Error.WriteLineAsync(
                string.Join(Environment.NewLine, keyFailures)).ConfigureAwait(true);
            return (int)LaunchExitCode.ConfigRestoreFailure;
        }

        return 0;
    }

    private async Task<int> TryWipeSettingsAsync(
        List<(string ProviderName, string Reference)> credentialsToDelete,
        List<string> keyFailures,
        CancellationToken cancellationToken)
    {
        bool updateRan = false;
        try
        {
            await _settingsStore.UpdateAsync(
                (current, _) =>
                {
                    credentialsToDelete.Clear();
                    foreach (Provider provider in current.Providers)
                    {
                        if (KeyReference.IsReference(provider.ApiKey))
                        {
                            credentialsToDelete.Add(
                                (provider.Name, KeyReference.ForProvider(provider.Name)));
                        }
                    }

                    updateRan = true;
                    return Task.FromResult<LauncherSettings?>(current with
                    {
                        Providers = [],
                        DefaultProvider = string.Empty,
                        DefaultReasoningLevel = string.Empty,
                        MaxCapturedOutputBytes = null,
                    });
                },
                token => DeleteWipedCredentialsAsync(credentialsToDelete, keyFailures, token),
                cancellationToken).ConfigureAwait(true);
            return 0;
        }
        catch (Exception ex) when (ex is UnsupportedSettingsSchemaException
                                   or SettingsFileFormatException
                                   or SecureKeyStoreException
                                   or IOException
                                   or UnauthorizedAccessException)
        {
            return await ReportWipeFailureAsync(ex, updateRan).ConfigureAwait(true);
        }
    }

    private async Task<int> ReportWipeFailureAsync(Exception ex, bool updateRan)
    {
        string message;
        int exitCode;
        if (ex is UnsupportedSettingsSchemaException)
        {
            message = ex.Message;
            exitCode = (int)LaunchExitCode.UnsupportedSettingsSchema;
        }
        else if (ex is SettingsFileFormatException or SecureKeyStoreException)
        {
            message = ex.Message;
            exitCode = (int)LaunchExitCode.ConfigRestoreFailure;
        }
        else
        {
            message = updateRan
                ? $"Settings save failed: {ex.Message} No stored keys were deleted."
                : $"Settings load failed: {ex.Message}";
            exitCode = (int)LaunchExitCode.ConfigRestoreFailure;
        }

        await Console.Error.WriteLineAsync(message).ConfigureAwait(true);
        return exitCode;
    }

    private async Task DeleteWipedCredentialsAsync(
        List<(string ProviderName, string Reference)> credentialsToDelete,
        List<string> keyFailures,
        CancellationToken cancellationToken)
    {
        foreach ((string providerName, string reference) in credentialsToDelete)
        {
            try
            {
                await _keyStore.DeleteAsync(reference, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SecureKeyStoreException ex)
            {
                keyFailures.Add(
                    $"{ex.Message} Orphaned credential: provider '{providerName}', " +
                    $"reference '{reference}'. Remove it manually.");
            }
        }
    }

    /// <summary>
    /// Maps typed key failures to the documented exit-code contract: only the
    /// default-pointer write has its own class (unknown provider name = 8);
    /// every other addressing failure is a usage error (2).
    /// </summary>
    internal static int ExitCodeFor(ConfigKeyFailure failure) =>
        failure == ConfigKeyFailure.UnknownProviderName
            ? (int)LaunchExitCode.UnknownProviderName
            : (int)LaunchExitCode.UsageError;

    internal static async Task<(LauncherSettings Settings, int ExitCode)> TryLoadSettingsAsync(
        SettingsStore settingsStore,
        CancellationToken cancellationToken)
    {
        try
        {
            LauncherSettings settings = await settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            return (settings, 0);
        }
        catch (UnsupportedSettingsSchemaException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return (new LauncherSettings(), (int)LaunchExitCode.UnsupportedSettingsSchema);
        }
        catch (SettingsFileFormatException ex)
        {
            await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(true);
            return (new LauncherSettings(), (int)LaunchExitCode.ConfigRestoreFailure);
        }
        catch (SecureKeyStoreException ex)
        {
            await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(true);
            return (new LauncherSettings(), (int)LaunchExitCode.ConfigRestoreFailure);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The load-time migration writes (backup marker, temp file,
            // atomic move); an operational fault there is surfaced as a
            // message - no stack trace - and mapped to the documented
            // ConfigRestoreFailure rather than escaping as an unhandled
            // exception with an exit code outside the contract.
            await Console.Error.WriteLineAsync($"Settings load failed: {ex.Message}").ConfigureAwait(true);
            return (new LauncherSettings(), (int)LaunchExitCode.ConfigRestoreFailure);
        }
    }

    internal static Task<int> TryUpdateSettingsAsync(
        SettingsStore settingsStore,
        Func<LauncherSettings, LauncherSettings?> update,
        CancellationToken cancellationToken) =>
        TryUpdateSettingsAsync(
            settingsStore,
            (current, _) => Task.FromResult(update(current)),
            afterSave: null,
            cancellationToken);

    internal static Task<int> TryUpdateSettingsAsync(
        SettingsStore settingsStore,
        Func<LauncherSettings, CancellationToken, Task<LauncherSettings?>> update,
        CancellationToken cancellationToken) =>
        TryUpdateSettingsAsync(settingsStore, update, afterSave: null, cancellationToken);

    internal static async Task<int> TryUpdateSettingsAsync(
        SettingsStore settingsStore,
        Func<LauncherSettings, CancellationToken, Task<LauncherSettings?>> update,
        Func<CancellationToken, Task>? afterSave,
        CancellationToken cancellationToken)
    {
        try
        {
            await settingsStore.UpdateAsync(update, afterSave, cancellationToken).ConfigureAwait(false);
            return 0;
        }
        catch (UnsupportedSettingsSchemaException ex)
        {
            await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(true);
            return (int)LaunchExitCode.UnsupportedSettingsSchema;
        }
        catch (SettingsFileFormatException ex)
        {
            await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(true);
            return (int)LaunchExitCode.ConfigRestoreFailure;
        }
        catch (SecureKeyStoreException ex)
        {
            await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(true);
            return (int)LaunchExitCode.ConfigRestoreFailure;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync($"Settings load failed: {ex.Message}").ConfigureAwait(true);
            return (int)LaunchExitCode.ConfigRestoreFailure;
        }
    }

    internal static Provider? ResolveDefaultProvider(LauncherSettings settings)
    {
        if (!string.IsNullOrEmpty(settings.DefaultProvider))
        {
            return settings.Providers.FirstOrDefault(b =>
                string.Equals(b.Name, settings.DefaultProvider, StringComparison.OrdinalIgnoreCase));
        }

        return settings.Providers.FirstOrDefault();
    }

    internal static void UpdateProvider(LauncherSettings settings, Provider updated)
    {
        int index = ConfigKeyResolver.IndexOfProvider(settings.Providers, updated.Name);

        if (index >= 0)
        {
            settings.Providers[index] = updated;
        }
        else
        {
            settings.Providers.Add(updated);
        }
    }

    private static string FormatProtocol(ProtocolKind protocol) => protocol switch
    {
        ProtocolKind.OpenAiChat => "openai-chat",
        ProtocolKind.OpenAiResponses => "openai-responses",
        ProtocolKind.Anthropic => "anthropic",
        _ => protocol.ToString(),
    };
}