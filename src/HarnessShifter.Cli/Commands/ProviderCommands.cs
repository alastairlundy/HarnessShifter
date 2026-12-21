/*
    HarnessShifter - Copyright (c) Alastair Lundy 2026
    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using HarnessShifter.Cli.Input.Abstractions;

namespace HarnessShifter.Cli.Commands;

internal sealed class ProviderCommands : Command
{
    /// <summary>
    /// One description for both credential verbs' <c>--key-env</c> option, so the two spellings of the flag can never drift apart.
    /// </summary>
    private const string KeyEnvOptionDescription =
        "Environment variable holding the API key to save in the platform credential store; " +
        "read from this process's environment at invocation time. " +
        "Cannot be combined with --key";

    private readonly SettingsStore _settingsStore;
    private readonly ISecureKeyStore _keyStore;
    private readonly IKeyPrompt _keyPrompt;
    private readonly ApiKeySource _apiKeySource;

    internal ProviderCommands(SettingsStore settingsStore, ISecureKeyStore keyStore,
        IKeyPrompt keyPrompt, ApiKeySource? apiKeySource = null)
        : base("provider", "Manage saved providers")
    {
        _settingsStore = settingsStore;
        _keyStore = keyStore;
        _keyPrompt = keyPrompt;
        _apiKeySource = apiKeySource ?? new ApiKeySource();

        Add(CreateAddCommand());
        Add(CreateListCommand());
        Add(CreateRemoveCommand());
        Add(CreateSetKeyCommand());
        Add(CreateClearKeyCommand());
        Add(CreateModelCommand());
    }

    private Command CreateAddCommand()
    {
        Argument<string> nameArg = new("name")
        {
            Description = "The provider entry name; an existing entry with the same name is replaced",
        };
        Option<string?> endpointOption = new("--endpoint")
        {
            Description = "The provider endpoint URL (required)",
        };
        Option<string?> protocolOption = new("--protocol")
        {
            Description = "The protocol (openai-chat, openai-responses, anthropic) (required)",
        };
        Option<string?> keyOption = new("--key")
        {
            Description =
                "API key to save in the platform credential store; skips the interactive prompt. " +
                "Warning: the value is visible in your shell history - prefer the interactive prompt",
        };
        Option<string?> keyEnvOption = new("--key-env")
        {
            Description = KeyEnvOptionDescription,
        };

        Command command = new("add", "Create or replace a saved provider entry")
        {
            nameArg,
            endpointOption,
            protocolOption,
            keyOption,
            keyEnvOption,
        };

        command.SetAction(async (result, cancellationToken) =>
        {
            string name = result.GetRequiredValue(nameArg);
            string? endpoint = result.GetValue(endpointOption);
            string? protocol = result.GetValue(protocolOption);
            string? key = result.GetValue(keyOption);
            string? keyEnv = result.GetValue(keyEnvOption);

            // Key sourcing runs first: a flag conflict or a missing variable
            // fails before anything is read from or written to the settings
            // file, and never reaches the interactive prompt.
            ApiKeySourceResult keySource = _apiKeySource.Resolve(key, keyEnv);
            int? keySourceExitCode = await ReportKeySourceFailureAsync(keySource).ConfigureAwait(true);
            if (keySourceExitCode is { } usageError)
            {
                return usageError;
            }

            (LauncherSettings settings, int loadExitCode) =
                await ConfigCommand.TryLoadSettingsAsync(_settingsStore, cancellationToken).ConfigureAwait(true);
            if (loadExitCode != 0)
            {
                return loadExitCode;
            }

            if (endpoint is null && protocol is null)
            {
                await Console.Error.WriteLineAsync("provider add requires --endpoint and --protocol")
                    .ConfigureAwait(true);
                return (int)LaunchExitCode.UsageError;
            }

            ProviderResolutionResult resolution = ProviderResolution.Resolve(settings, name, endpoint, protocol,
                model: null);

            if (resolution is ProviderResolutionResult.Failed failed
                && failed.Failure != ProviderResolutionFailure.UnknownProviderName)
            {
                await Console.Error.WriteLineAsync(failed.Message).ConfigureAwait(true);
                return ExitCodeFor(failed.Failure);
            }

            // Parse the flags once, before the create-vs-update branch: the
            // both-flags guard above and Resolve's pairing and format checks
            // have already accepted both values; this single pattern proves
            // their non-nullness to the compiler.
            (Uri BaseUri, ProtocolKind DefaultProtocol)? overridePair =
                endpoint is { } endpointValue && protocol is { } protocolValue
                    ? (LaunchCommand.ParseEndpoint(endpointValue), LaunchCommand.ParseProtocol(protocolValue))
                    : null;

            // Resolved updates the saved entry in place; an unknown name (or
            // the unreachable EmptySettings - both flags are required above,
            // so a complete override always resolves) creates a new entry.
            bool isCreate = resolution is not ProviderResolutionResult.Resolved;
            Provider entry;
            Provider? originalEntry = null;
            if (resolution is ProviderResolutionResult.Resolved resolved)
            {
                // Selection by name only ever yields the provider case here:
                // an unknown name failed above, so no ad-hoc case can reach
                // this branch. Thrown instead of cast so the impossibility
                // stays locally verifiable.
                entry = resolved.Launch switch
                {
                    LaunchResolution.ProviderCase providerCase => providerCase.Provider,
                    _ => throw new InvalidOperationException(
                        "provider add resolved an ad-hoc launch for a named entry."),
                };
                int originalIndex = ConfigKeyResolver.IndexOfProvider(settings.Providers, entry.Name);
                if (originalIndex >= 0)
                {
                    originalEntry = settings.Providers[originalIndex];
                }
            }
            else if (overridePair is { } pair)
            {
                entry = new Provider
                {
                    Name = name,
                    BaseUri = pair.BaseUri,
                    DefaultProtocol = pair.DefaultProtocol,
                };
            }
            else
            {
                // Unreachable: the both-flags guard means the create path always
                // carries a parsed pair. Thrown instead of suppressed so the
                // compiler can verify the construction locally.
                throw new InvalidOperationException(
                    "provider add reached the create path without --endpoint and --protocol.");
            }

            string? secret = SecretOrPrompt(keySource, entry);

            string? refusalMessage = null;
            int refusalExitCode = 0;
            bool committed = false;

            // Store the credential and apply the entry while holding the
            // settings lock. The earlier snapshot can be stale by now, after
            // key sourcing and any prompt, so refuse to overwrite a provider
            // that another command changed or created in the meantime.
            int updateExitCode = await ConfigCommand.TryUpdateSettingsAsync(_settingsStore,
                async (current, token) =>
                {
                    int index = ConfigKeyResolver.IndexOfProvider(current.Providers, entry.Name);
                    if (isCreate)
                    {
                        if (index >= 0)
                        {
                            refusalMessage =
                                $"Provider '{entry.Name}' changed while the command was in progress; " +
                                "it was not created. Re-run the command.";
                            refusalExitCode = (int)LaunchExitCode.UsageError;
                            return null;
                        }
                    }
                    else if (index < 0
                             || originalEntry is null
                             || !MatchesProviderDefinition(current.Providers[index], originalEntry))
                    {
                        refusalMessage =
                            $"Provider '{entry.Name}' changed while the command was in progress; " +
                            "it was not updated. Re-run the command.";
                        refusalExitCode = (int)LaunchExitCode.UsageError;
                        return null;
                    }

                    Provider savedEntry = entry;
                    if (secret is not null)
                    {
                        string reference = KeyReference.ForProvider(entry.Name);
                        await _keyStore.StoreAsync(reference, secret, token).ConfigureAwait(false);
                        savedEntry = entry with { ApiKey = reference };
                    }

                    ConfigCommand.UpdateProvider(current, savedEntry);
                    committed = true;
                    return current;
                }, cancellationToken).ConfigureAwait(true);
            if (updateExitCode != 0)
            {
                return updateExitCode;
            }

            if (refusalMessage is not null)
            {
                await Console.Error.WriteLineAsync(refusalMessage).ConfigureAwait(true);
                return refusalExitCode;
            }

            if (!committed)
            {
                throw new InvalidOperationException("The provider addition update did not run.");
            }

            Console.WriteLine($"Provider '{entry.Name}' {(isCreate ? "created" : "updated")}.");
            if (isCreate)
            {
                Console.WriteLine($"Run '{ExecutableName.Value} config set defaultProvider {entry.Name}' to make it the default.");
            }

            return 0;
        });

        return command;
    }

    private Command CreateListCommand()
    {
        Command cmd = new("list", "List saved provider entries with the default marked");

        cmd.SetAction(async (result, cancellationToken) =>
        {
            (LauncherSettings settings, int loadExitCode) =
                await ConfigCommand.TryLoadSettingsAsync(_settingsStore, cancellationToken).ConfigureAwait(true);
            if (loadExitCode != 0)
            {
                return loadExitCode;
            }

            if (settings.Providers.Count == 0)
            {
                Console.WriteLine(
                    "No saved providers. " +
                    $"Run '{ExecutableName.Value} provider add <name> --endpoint <url> --protocol <protocol>' to add one.");
                return 0;
            }

            foreach (Provider entry in settings.Providers)
            {
                bool isDefault = !string.IsNullOrEmpty(settings.DefaultProvider)
                                 && string.Equals(settings.DefaultProvider, entry.Name, StringComparison.OrdinalIgnoreCase);

                string marker = isDefault ? "* " : "  ";
                Console.WriteLine(
                    $"{marker}{entry.Name}  {entry.BaseUri}  {ProviderResolution.ProtocolName(entry.DefaultProtocol)}");
            }

            if (string.IsNullOrEmpty(settings.DefaultProvider))
            {
                Console.WriteLine(
                    "(no default provider is set; " +
                    $"run '{ExecutableName.Value} config set defaultProvider <name>' to choose one)");
            }
            else
            {
                Console.WriteLine("(* = default provider)");
            }

            return 0;
        });

        return cmd;
    }

    private Command CreateRemoveCommand()
    {
        Argument<string> nameArg = new("name")
        {
            Description = "The saved provider entry to remove",
        };

        Command cmd = new("remove", "Delete a saved provider entry and its stored key") { nameArg };

        cmd.SetAction(async (result, cancellationToken) =>
        {
            string name = result.GetRequiredValue(nameArg);

            (LauncherSettings settings, int loadExitCode) =
                await ConfigCommand.TryLoadSettingsAsync(_settingsStore, cancellationToken).ConfigureAwait(true);
            if (loadExitCode != 0)
            {
                return loadExitCode;
            }

            ProviderResolutionResult resolution = ProviderResolution.ResolveEntry(settings, name);

            (Provider? entry, int resolutionExitCode) = await TryResolveEntryAsync(resolution)
                .ConfigureAwait(true);
            if (entry is null)
            {
                return resolutionExitCode;
            }

            string? refusalMessage = null;
            int refusalExitCode = 0;
            bool removed = false;
            string? credentialToDelete = null;
            string? keyFailure = null;

            // Validate eligibility against the record loaded inside the lock
            // instead of the earlier snapshot. A concurrent command may have
            // removed other entries, made this one the default, or replaced it.
            // The delegate only records the reference; deletion runs after the
            // settings save succeeds and before the lock is released, so a
            // failed save or a changed provider keeps its credential.
            int updateExitCode = await ConfigCommand.TryUpdateSettingsAsync(_settingsStore,
                (current, _) =>
                {
                    List<int> matches = [];
                    for (int i = 0; i < current.Providers.Count; i++)
                    {
                        if (string.Equals(current.Providers[i].Name, entry.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            matches.Add(i);
                        }
                    }

                    if (matches.Count == 0)
                    {
                        refusalMessage = $"unknown provider name '{entry.Name}'.";
                        refusalExitCode = (int)LaunchExitCode.UnknownProviderName;
                        return Task.FromResult<LauncherSettings?>(null);
                    }

                    if (current.Providers.Count == matches.Count)
                    {
                        refusalMessage =
                            $"Cannot remove '{entry.Name}': it is the last saved provider; " +
                            "settings must always keep at least one provider.";
                        refusalExitCode = (int)LaunchExitCode.UsageError;
                        return Task.FromResult<LauncherSettings?>(null);
                    }

                    if (string.Equals(current.DefaultProvider, entry.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        refusalMessage =
                            $"Cannot remove '{entry.Name}': it is the current default provider. " +
                            $"Run '{ExecutableName.Value} config set defaultProvider <name>' to choose a new default first.";
                        refusalExitCode = (int)LaunchExitCode.UsageError;
                        return Task.FromResult<LauncherSettings?>(null);
                    }

                    if (matches.Any(i => !MatchesProviderDefinition(current.Providers[i], entry)))
                    {
                        refusalMessage =
                            $"Provider '{entry.Name}' changed while the command was in progress; " +
                            "it was not removed. Re-run the command.";
                        refusalExitCode = (int)LaunchExitCode.UsageError;
                        return Task.FromResult<LauncherSettings?>(null);
                    }

                    bool deleteKey = matches.Any(i => KeyReference.IsReference(current.Providers[i].ApiKey));
                    for (int i = matches.Count - 1; i >= 0; i--)
                    {
                        current.Providers.RemoveAt(matches[i]);
                    }

                    credentialToDelete = deleteKey ? KeyReference.ForProvider(entry.Name) : null;
                    removed = true;
                    return Task.FromResult<LauncherSettings?>(current);
                },
                async token =>
                {
                    if (credentialToDelete is null)
                    {
                        return;
                    }

                    // The key-deletion failure is reported but must never block
                    // entry removal - a removed identity leaves the list either way,
                    // with the orphaned store record called out for the user.
                    try
                    {
                        await _keyStore.DeleteAsync(credentialToDelete, token)
                            .ConfigureAwait(false);
                    }
                    catch (SecureKeyStoreException ex)
                    {
                        keyFailure = ex.Message;
                    }
                },
                cancellationToken).ConfigureAwait(true);
            if (updateExitCode != 0)
            {
                return updateExitCode;
            }

            if (refusalMessage is not null)
            {
                await Console.Error.WriteLineAsync(refusalMessage).ConfigureAwait(true);
                return refusalExitCode;
            }

            if (!removed)
            {
                throw new InvalidOperationException("The provider removal update did not run.");
            }

            if (keyFailure is not null)
            {
                await Console.Error.WriteLineAsync(keyFailure).ConfigureAwait(true);
                Console.WriteLine($"Provider '{entry.Name}' removed.");
                return (int)LaunchExitCode.ConfigRestoreFailure;
            }

            Console.WriteLine($"Provider '{entry.Name}' removed.");
            return 0;
        });

        return cmd;
    }

    private Command CreateSetKeyCommand()
    {
        Argument<string> nameArg = new("name")
        {
            Description = "The saved provider entry whose key to set or replace",
        };
        Option<string?> keyOption = new("--key")
        {
            Description =
                "API key to save in the platform credential store; skips the interactive prompt. " +
                "Warning: the value is visible in your shell history - prefer the interactive prompt",
        };
        Option<string?> keyEnvOption = new("--key-env")
        {
            Description = KeyEnvOptionDescription,
        };

        Command cmd = new("set-key", "Set or replace the saved API key for a provider entry")
        {
            nameArg,
            keyOption,
            keyEnvOption,
        };

        cmd.SetAction(async (result, cancellationToken) =>
        {
            string name = result.GetRequiredValue(nameArg);
            string? key = result.GetValue(keyOption);
            string? keyEnv = result.GetValue(keyEnvOption);

            // Same shared sourcing rule as provider add: a failure here exits before the settings file is even loaded, so nothing is stored
            // and nothing is saved, and the prompt never runs.
            ApiKeySourceResult keySource = _apiKeySource.Resolve(key, keyEnv);
            int? keySourceExitCode = await ReportKeySourceFailureAsync(keySource).ConfigureAwait(true);
            if (keySourceExitCode is { } usageError)
            {
                return usageError;
            }

            (LauncherSettings settings, int loadExitCode) =
                await ConfigCommand.TryLoadSettingsAsync(_settingsStore, cancellationToken).ConfigureAwait(true);
            if (loadExitCode != 0)
            {
                return loadExitCode;
            }

            ProviderResolutionResult resolution = ProviderResolution.ResolveEntry(settings, name);

            (Provider? entry, int resolutionExitCode) = await TryResolveEntryAsync(resolution)
                .ConfigureAwait(true);
            if (entry is null)
            {
                return resolutionExitCode;
            }

            string? secret = SecretOrPrompt(keySource, entry);

            if (secret is null)
            {
                Console.WriteLine($"No API key entered; provider '{entry.Name}' was left unchanged.");
                return 0;
            }

            string reference = KeyReference.ForProvider(entry.Name);
            string? refusalMessage = null;
            int refusalExitCode = 0;
            bool committed = false;

            // Validate the current provider identity under the settings lock
            // before touching the credential store. The secret is stored under
            // a name-based reference, so writing it first could replace the
            // secret an existing entry references even if the commit below
            // then refused. Keeping validation, credential write, and settings
            // update in one lock means the current entry cannot change between
            // validation and commit.
            int updateExitCode = await ConfigCommand.TryUpdateSettingsAsync(_settingsStore,
                async (current, token) =>
                {
                    int index = ConfigKeyResolver.IndexOfProvider(current.Providers, entry.Name);
                    if (index < 0)
                    {
                        refusalMessage = $"unknown provider name '{entry.Name}'.";
                        refusalExitCode = (int)LaunchExitCode.UnknownProviderName;
                        return null;
                    }

                    Provider currentEntry = current.Providers[index];
                    if (!MatchesProviderDefinition(currentEntry, entry))
                    {
                        refusalMessage =
                            $"Provider '{entry.Name}' changed while the command was in progress; " +
                            "the API key was not saved. Re-run the command.";
                        refusalExitCode = (int)LaunchExitCode.UsageError;
                        return null;
                    }

                    await _keyStore.StoreAsync(reference, secret, token).ConfigureAwait(false);
                    current.Providers[index] = currentEntry with { ApiKey = reference };
                    committed = true;
                    return current;
                }, cancellationToken).ConfigureAwait(true);
            if (updateExitCode != 0)
            {
                return updateExitCode;
            }

            if (refusalMessage is not null)
            {
                await Console.Error.WriteLineAsync(refusalMessage).ConfigureAwait(true);
                return refusalExitCode;
            }

            if (!committed)
            {
                throw new InvalidOperationException("The set-key update did not run.");
            }

            Console.WriteLine($"API key for provider '{entry.Name}' saved.");
            return 0;
        });

        return cmd;
    }

    private Command CreateClearKeyCommand()
    {
        Argument<string> nameArg = new("name")
        {
            Description = "The saved provider entry whose key to clear",
        };

        Command cmd = new("clear-key", "Remove the saved API key from a provider entry") { nameArg };

        cmd.SetAction(async (result, cancellationToken) =>
        {
            string name = result.GetRequiredValue(nameArg);

            (LauncherSettings settings, int loadExitCode) =
                await ConfigCommand.TryLoadSettingsAsync(_settingsStore, cancellationToken).ConfigureAwait(true);
            if (loadExitCode != 0)
            {
                return loadExitCode;
            }

            ProviderResolutionResult resolution = ProviderResolution.ResolveEntry(settings, name);

            (Provider? entry, int resolutionExitCode) = await TryResolveEntryAsync(resolution)
                .ConfigureAwait(true);
            if (entry is null)
            {
                return resolutionExitCode;
            }

            if (entry.ApiKey is null)
            {
                // Idempotent on a keyless provider: no store entry, no settings write.
                Console.WriteLine($"Provider '{entry.Name}' has no saved key; nothing to clear.");
                return 0;
            }

            string? refusalMessage = null;
            int refusalExitCode = 0;
            string? deleteFailure = null;
            bool committed = false;

            // Validate the provider identity and delete the referenced credential
            // under the settings lock, so a replacement provider with the same name
            // cannot lose its key to this command's selection.
            int updateExitCode = await ConfigCommand.TryUpdateSettingsAsync(_settingsStore,
                async (current, token) =>
                {
                    int index = ConfigKeyResolver.IndexOfProvider(current.Providers, entry.Name);
                    if (index < 0)
                    {
                        refusalMessage = $"unknown provider name '{entry.Name}'.";
                        refusalExitCode = (int)LaunchExitCode.UnknownProviderName;
                        return null;
                    }

                    Provider currentEntry = current.Providers[index];
                    if (!MatchesProviderDefinition(currentEntry, entry))
                    {
                        refusalMessage =
                            $"Provider '{entry.Name}' changed while the command was in progress; " +
                            "the API key was not cleared. Re-run the command.";
                        refusalExitCode = (int)LaunchExitCode.UsageError;
                        return null;
                    }

                    // A legacy plaintext key predates the store and has no entry there, so only a reference is worth deleting from the credential store.
                    if (KeyReference.IsReference(entry.ApiKey))
                    {
                        try
                        {
                            await _keyStore.DeleteAsync(KeyReference.ForProvider(entry.Name), token)
                                .ConfigureAwait(false);
                        }
                        catch (SecureKeyStoreException ex)
                        {
                            deleteFailure = ex.Message;
                            return null;
                        }
                    }

                    current.Providers[index] = currentEntry with { ApiKey = null };
                    committed = true;
                    return current;
                }, cancellationToken).ConfigureAwait(true);
            if (updateExitCode != 0)
            {
                return updateExitCode;
            }

            if (refusalMessage is not null)
            {
                await Console.Error.WriteLineAsync(refusalMessage).ConfigureAwait(true);
                return refusalExitCode;
            }

            if (deleteFailure is not null)
            {
                await Console.Error.WriteLineAsync(deleteFailure).ConfigureAwait(true);
                return (int)LaunchExitCode.ConfigRestoreFailure;
            }

            if (!committed)
            {
                throw new InvalidOperationException("The clear-key update did not run.");
            }

            Console.WriteLine($"API key for provider '{entry.Name}' cleared.");
            return 0;
        });

        return cmd;
    }

    private Command CreateModelCommand()
    {
        Command cmd = new("model", "Manage a provider's model catalog");
        cmd.Add(CreateModelAddCommand());
        cmd.Add(CreateModelRemoveCommand());
        cmd.Add(CreateModelListCommand());
        return cmd;
    }

    private Command CreateModelAddCommand()
    {
        Argument<string> providerArg = new("provider")
        {
            Description = "The provider whose model catalog to edit",
        };
        Argument<string> modelArg = new("model")
        {
            Description = "The model entry name to add",
        };
        Option<string?> protocolOption = new("--protocol")
        {
            Description =
                "Protocol override for this model (openai-chat, openai-responses, anthropic); " +
                "omit to inherit the provider default",
        };
        Option<string?> endpointOption = new("--endpoint")
        {
            Description =
                "Endpoint override for this model (https:// URL, or http:// for localhost or an IP address); " +
                "omit to inherit the provider default endpoint",
        };

        Command cmd = new("add", "Add a model entry to a provider's catalog")
        {
            providerArg,
            modelArg,
            protocolOption,
            endpointOption,
        };

        cmd.SetAction(async (result, cancellationToken) =>
        {
            string providerName = result.GetRequiredValue(providerArg);
            string modelName = result.GetRequiredValue(modelArg);
            string? protocol = result.GetValue(protocolOption);
            string? endpoint = result.GetValue(endpointOption);

            (LauncherSettings settings, int loadExitCode) =
                await ConfigCommand.TryLoadSettingsAsync(_settingsStore, cancellationToken).ConfigureAwait(true);
            if (loadExitCode != 0)
            {
                return loadExitCode;
            }

            ProtocolKind? protocolOverride = null;
            if (protocol is not null)
            {
                ProtocolKind? kind = ProviderResolution.TryParseProtocol(protocol);
                if (kind is null)
                {
                    await Console.Error.WriteLineAsync(
                            $"Invalid protocol '{protocol}'. Must be one of: openai-chat, openai-responses, anthropic")
                        .ConfigureAwait(true);
                    return (int)LaunchExitCode.UsageError;
                }

                protocolOverride = kind;
            }

            // Same endpoint rule provider add enforces through
            // LaunchCommand.ParseEndpoint: an unsafe URL is a usage error here,
            // before the entry is resolved or anything is written.
            Uri? endpointOverride = null;
            if (endpoint is not null)
            {
                if (!EndpointValidator.TryParse(endpoint, out Uri? parsedEndpoint))
                {
                    await Console.Error.WriteLineAsync(EndpointValidator.ErrorMessage(endpoint))
                        .ConfigureAwait(true);
                    return (int)LaunchExitCode.UsageError;
                }

                endpointOverride = parsedEndpoint;
            }

            ProviderResolutionResult resolution = ProviderResolution.ResolveEntry(settings, providerName);

            (Provider? entry, int resolutionExitCode) = await TryResolveEntryAsync(resolution)
                .ConfigureAwait(true);
            if (entry is null)
            {
                return resolutionExitCode;
            }

            // Entry names are unique within a provider, matched with the same case-insensitive rule launch resolution uses.
            if (entry.Models.Any(m => string.Equals(m.Name, modelName, StringComparison.OrdinalIgnoreCase)))
            {
                await Console.Error.WriteLineAsync(
                        $"model '{modelName}' is already listed for provider '{entry.Name}'.")
                    .ConfigureAwait(true);
                return (int)LaunchExitCode.UsageError;
            }

            string? refusalMessage = null;
            int refusalExitCode = 0;
            bool committed = false;
            int updateExitCode = await ConfigCommand.TryUpdateSettingsAsync(_settingsStore, current =>
            {
                int index = ConfigKeyResolver.IndexOfProvider(current.Providers, entry.Name);
                if (index < 0)
                {
                    refusalMessage = $"unknown provider name '{entry.Name}'.";
                    refusalExitCode = (int)LaunchExitCode.UnknownProviderName;
                    return null;
                }

                Provider currentEntry = current.Providers[index];
                if (!MatchesModelTarget(currentEntry, entry))
                {
                    refusalMessage =
                        $"Provider '{entry.Name}' changed while the command was in progress; " +
                        $"model '{modelName}' was not added. Re-run the command.";
                    refusalExitCode = (int)LaunchExitCode.UsageError;
                    return null;
                }

                if (currentEntry.Models.Any(m => string.Equals(m.Name, modelName, StringComparison.OrdinalIgnoreCase)))
                {
                    refusalMessage = $"model '{modelName}' is already listed for provider '{entry.Name}'.";
                    refusalExitCode = (int)LaunchExitCode.UsageError;
                    return null;
                }

                current.Providers[index] = currentEntry with
                {
                    Models =
                    [
                        .. currentEntry.Models,
                        new ModelEntry
                        {
                            Name = modelName,
                            Protocol = protocolOverride,
                            Endpoint = endpointOverride,
                        },
                    ],
                };
                committed = true;
                return current;
            }, cancellationToken).ConfigureAwait(true);
            if (updateExitCode != 0)
            {
                return updateExitCode;
            }

            if (refusalMessage is not null)
            {
                await Console.Error.WriteLineAsync(refusalMessage).ConfigureAwait(true);
                return refusalExitCode;
            }

            if (!committed)
            {
                throw new InvalidOperationException("The model addition update did not run.");
            }

            Console.WriteLine($"Model '{modelName}' added to provider '{entry.Name}'.");
            return 0;
        });

        return cmd;
    }

    private Command CreateModelRemoveCommand()
    {
        Argument<string> providerArg = new("provider")
        {
            Description = "The provider whose model catalog to edit",
        };
        Argument<string> modelArg = new("model")
        {
            Description = "The model entry name to remove",
        };

        Command cmd = new("remove", "Remove a model entry from a provider's catalog")
        {
            providerArg,
            modelArg,
        };

        cmd.SetAction(async (result, cancellationToken) =>
        {
            string providerName = result.GetRequiredValue(providerArg);
            string modelName = result.GetRequiredValue(modelArg);

            (LauncherSettings settings, int loadExitCode) =
                await ConfigCommand.TryLoadSettingsAsync(_settingsStore, cancellationToken).ConfigureAwait(true);
            if (loadExitCode != 0)
            {
                return loadExitCode;
            }

            ProviderResolutionResult resolution = ProviderResolution.ResolveEntry(settings, providerName);

            (Provider? entry, int resolutionExitCode) = await TryResolveEntryAsync(resolution)
                .ConfigureAwait(true);
            if (entry is null)
            {
                return resolutionExitCode;
            }

            ModelEntry? resolvedModel = entry.Models.FirstOrDefault(
                m => string.Equals(m.Name, modelName, StringComparison.OrdinalIgnoreCase));
            if (resolvedModel is null)
            {
                await Console.Error.WriteLineAsync(
                        $"model '{modelName}' is not listed for provider '{entry.Name}'.")
                    .ConfigureAwait(true);
                return (int)LaunchExitCode.UsageError;
            }

            string? refusalMessage = null;
            int refusalExitCode = 0;
            bool removed = false;
            int updateExitCode = await ConfigCommand.TryUpdateSettingsAsync(_settingsStore, current =>
            {
                int index = ConfigKeyResolver.IndexOfProvider(current.Providers, entry.Name);
                if (index < 0)
                {
                    refusalMessage = $"unknown provider name '{entry.Name}'.";
                    refusalExitCode = (int)LaunchExitCode.UnknownProviderName;
                    return null;
                }

                Provider currentEntry = current.Providers[index];
                ModelEntry? currentModel = currentEntry.Models.FirstOrDefault(
                    m => string.Equals(m.Name, modelName, StringComparison.OrdinalIgnoreCase));
                if (!MatchesModelTarget(currentEntry, entry)
                    || currentModel is null
                    || !MatchesModelEntry(currentModel, resolvedModel))
                {
                    refusalMessage =
                        $"Provider '{entry.Name}' changed while the command was in progress; " +
                        $"model '{modelName}' was not removed. Re-run the command.";
                    refusalExitCode = (int)LaunchExitCode.UsageError;
                    return null;
                }

                current.Providers[index] = currentEntry with
                {
                    Models = currentEntry.Models
                        .Where(m => !string.Equals(m.Name, modelName, StringComparison.OrdinalIgnoreCase))
                        .ToList(),
                };
                removed = true;
                return current;
            }, cancellationToken).ConfigureAwait(true);
            if (updateExitCode != 0)
            {
                return updateExitCode;
            }

            if (refusalMessage is not null)
            {
                await Console.Error.WriteLineAsync(refusalMessage).ConfigureAwait(true);
                return refusalExitCode;
            }

            if (!removed)
            {
                throw new InvalidOperationException("The model removal update did not run.");
            }

            Console.WriteLine($"Model '{modelName}' removed from provider '{entry.Name}'.");
            return 0;
        });

        return cmd;
    }

    private Command CreateModelListCommand()
    {
        Argument<string> providerArg = new("provider")
        {
            Description = "The provider whose model catalog to list",
        };

        Command cmd = new("list", "List a provider's model catalog") { providerArg };

        cmd.SetAction(async (result, cancellationToken) =>
        {
            string providerName = result.GetRequiredValue(providerArg);

            (LauncherSettings settings, int loadExitCode) =
                await ConfigCommand.TryLoadSettingsAsync(_settingsStore, cancellationToken).ConfigureAwait(true);
            if (loadExitCode != 0)
            {
                return loadExitCode;
            }

            ProviderResolutionResult resolution = ProviderResolution.ResolveEntry(settings, providerName);

            (Provider? entry, int resolutionExitCode) = await TryResolveEntryAsync(resolution)
                .ConfigureAwait(true);
            if (entry is null)
            {
                return resolutionExitCode;
            }

            if (entry.Models.Count == 0)
            {
                Console.WriteLine(
                    $"No models listed for provider '{entry.Name}'; any model launches on " +
                    $"{ProviderResolution.ProtocolName(entry.DefaultProtocol)}.");
                return 0;
            }

            Console.WriteLine($"Models for provider '{entry.Name}':");
            foreach (ModelEntry model in entry.Models)
            {
                string protocol = model.Protocol is { } overrideProtocol
                    ? ProviderResolution.ProtocolName(overrideProtocol)
                    : "(provider default)";
                string endpoint = model.Endpoint is { } overrideEndpoint
                    ? overrideEndpoint.ToString()
                    : "(provider default)";
                Console.WriteLine($"  {model.Name}  {protocol}  {endpoint}");
            }

            return 0;
        });

        return cmd;
    }

    /// <summary>
    /// Binds a no-override resolution to the saved entry for the config verbs (remove, set-key, clear-key) and the model
    /// sub-verbs: the <c>Resolved</c> variant proves the provider case non-null, <c>Failed</c> carries its own
    /// message and typed exit code, and <c>EmptySettings</c> is unreachable here - these verbs always pass the required
    /// name argument, so resolution either finds the entry or fails with the unknown-name class.
    /// </summary>
    private static async Task<(Provider? Entry, int ExitCode)> TryResolveEntryAsync(
        ProviderResolutionResult resolution)
    {
        switch (resolution)
        {
            case ProviderResolutionResult.Resolved { Launch: LaunchResolution.ProviderCase providerCase }:
                return (providerCase.Provider, 0);

            case ProviderResolutionResult.Failed failed:
                await Console.Error.WriteLineAsync(failed.Message).ConfigureAwait(true);
                return (null, ExitCodeFor(failed.Failure));

            default:
                await Console.Error.WriteLineAsync("No provider is configured.").ConfigureAwait(true);
                return (null, (int)LaunchExitCode.UsageError);
        }
    }

    /// <summary>
    /// Maps a failed key source to stderr plus the usage-error exit code - the command layer's side of the sourcing contract, shared by both
    /// credential verbs so no verb grows its own copy. Returns null when a source resolved or no source flag was given, letting the caller continue.
    /// </summary>
    private static async Task<int?> ReportKeySourceFailureAsync(ApiKeySourceResult source)
    {
        if (source is not ApiKeySourceResult.Failed failed)
        {
            return null;
        }

        await Console.Error.WriteLineAsync(failed.Message).ConfigureAwait(true);
        return (int)LaunchExitCode.UsageError;
    }

    /// <summary>
    /// The secret to store for <paramref name="entry"/>: the resolved source value when a flag supplied one, otherwise the
    /// interactive prompt. A failed source never reaches here - <see cref="ReportKeySourceFailureAsync"/>
    /// returns first - so there is no prompt fallback on failure.
    /// </summary>
    private string? SecretOrPrompt(ApiKeySourceResult source, Provider entry) =>
        source switch
        {
            ApiKeySourceResult.Resolved resolved => resolved.Secret,
            ApiKeySourceResult.Prompt => _keyPrompt.PromptForNewKey(entry.Name, entry.ApiKey is not null),
            _ => throw new InvalidOperationException("A failed key source reached the interactive prompt."),
        };

    /// <summary>
    /// True when the record loaded inside the lock still describes the same
    /// provider the command resolved before prompting. Every field must
    /// match, including the credential reference and the model catalog.
    /// A concurrent add or clear can replace the provider identity, and the
    /// per-model endpoints affect where a launch sends this key.
    /// </summary>
    private static bool MatchesProviderDefinition(Provider current, Provider resolved) =>
        string.Equals(current.Name, resolved.Name, StringComparison.OrdinalIgnoreCase)
        && Equals(current.BaseUri, resolved.BaseUri)
        && current.DefaultProtocol == resolved.DefaultProtocol
        && string.Equals(current.DefaultModel, resolved.DefaultModel, StringComparison.Ordinal)
        && string.Equals(current.SessionHeader, resolved.SessionHeader, StringComparison.Ordinal)
        && string.Equals(current.ApiKey, resolved.ApiKey, StringComparison.Ordinal)
        && current.Models.Count == resolved.Models.Count
        && current.Models.Zip(resolved.Models).All(pair => MatchesModelEntry(pair.First, pair.Second));

    private static bool MatchesModelEntry(ModelEntry current, ModelEntry resolved) =>
        string.Equals(current.Name, resolved.Name, StringComparison.OrdinalIgnoreCase)
        && current.Protocol == resolved.Protocol
        && Equals(current.Endpoint, resolved.Endpoint);

    /// <summary>
    /// True when the record loaded inside the lock still matches the provider
    /// a model addition resolved. The check includes the credential reference.
    /// Adding an endpoint override to a provider that gained or swapped its
    /// key must not route that key to the new endpoint. Excluding the model
    /// catalog lets concurrent additions of different models both commit.
    /// </summary>
    private static bool MatchesModelTarget(Provider current, Provider resolved) =>
        string.Equals(current.Name, resolved.Name, StringComparison.OrdinalIgnoreCase)
        && Equals(current.BaseUri, resolved.BaseUri)
        && current.DefaultProtocol == resolved.DefaultProtocol
        && string.Equals(current.DefaultModel, resolved.DefaultModel, StringComparison.Ordinal)
        && string.Equals(current.SessionHeader, resolved.SessionHeader, StringComparison.Ordinal)
        && string.Equals(current.ApiKey, resolved.ApiKey, StringComparison.Ordinal);

    private static int ExitCodeFor(ProviderResolutionFailure failure) =>
        failure is ProviderResolutionFailure.UnknownProviderName
            or ProviderResolutionFailure.DanglingDefaultProvider
            or ProviderResolutionFailure.AbsentDefaultProvider
            ? (int)LaunchExitCode.UnknownProviderName
            : (int)LaunchExitCode.UsageError;
}