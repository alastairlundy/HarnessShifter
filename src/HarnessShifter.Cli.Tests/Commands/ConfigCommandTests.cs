using System.CommandLine;
using HarnessShifter.Cli.Commands;
using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Settings;
using HarnessShifter.Cli.Input;
using HarnessShifter.Cli.Models;
using HarnessShifter.Cli.Tests.Fakes;
using HarnessShifter.Cli.Tests.Wizard;
using HarnessShifter.Cli.Wizard.Abstractions;
using HarnessShifter.Core.Execution.Abstractions;
using HarnessShifter.Core.Launch.Abstractions;

namespace HarnessShifter.Cli.Tests.Commands;

public class ConfigCommandTests
{
    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-config-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static SettingsStore CreateSettingsStore(string tempDir, FakeSecureKeyStore? keyStore = null)
    {
        string settingsDir = Path.Combine(tempDir, "settings");
        Directory.CreateDirectory(settingsDir);
        return new SettingsStore(settingsDir, keyStore);
    }

    private static int InvokeConfig(
        SettingsStore store,
        string args,
        FakeSecureKeyStore? keyStore = null,
        IConsoleAbstraction? console = null,
        ITerminalProbe? terminalProbe = null,
        IConfirmationPrompt? confirmationPrompt = null)
    {
        IConsoleAbstraction effectiveConsole = console ?? new TestConsole();
        ConfigCommand cmd = new ConfigCommand(
            store,
            keyStore ?? new FakeSecureKeyStore(),
            confirmationPrompt ?? new ChoiceConfirmationPrompt(effectiveConsole),
            terminalProbe ?? new FakeTerminalProbe());
        RootCommand rootCmd = new RootCommand { cmd };
        ParseResult result = rootCmd.Parse(args);
        int previous = ConsoleErrorCapture.Depth.Value;
        bool ownsGate = previous == 0;
        ConsoleErrorCapture.Depth.Value = previous + 1;
        if (ownsGate)
        {
            ConsoleErrorCapture.Gate.Wait();
        }
        try
        {
            return result.Invoke();
        }
        finally
        {
            if (ownsGate)
            {
                ConsoleErrorCapture.Gate.Release();
            }
            ConsoleErrorCapture.Depth.Value = previous;
        }
    }

    private static string Fingerprint(SettingsStore store) =>
        Convert.ToBase64String(File.ReadAllBytes(store.SettingsFilePath));

    [Test]
    public async Task TryLoadSettingsAsync_malformed_json_is_a_typed_refusal()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            await File.WriteAllTextAsync(store.SettingsFilePath, """{ "schemaVersion": 3, "providers": [ }""")
                .ConfigureAwait(true);
            string before = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);

            ((LauncherSettings Settings, int ExitCode) result, string error) =
                await ConsoleErrorCapture.RunAsync(() =>
                    ConfigCommand.TryLoadSettingsAsync(store, default)).ConfigureAwait(true);

            await Assert.That(result.ExitCode).IsEqualTo((int)LaunchExitCode.ConfigRestoreFailure);
            await Assert.That(result.Settings.Providers).IsEmpty();
            await Assert.That(error).Contains("not valid JSON");
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true))
                .IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    private static LauncherSettings SettingsWithProviders(string reasoning = "") => new()
    {
        Providers =
        [
            new Provider
            {
                Name = "work",
                BaseUri = new Uri("https://api.work.example/v1"),
                DefaultProtocol = ProtocolKind.OpenAiChat,
                ApiKey = "harness-shifter-key:work",
                DefaultModel = "gpt-4",
            },
            new Provider
            {
                Name = "other",
                BaseUri = new Uri("https://api.other.example/v1"),
                DefaultProtocol = ProtocolKind.Anthropic,
                ApiKey = "harness-shifter-key:other",
                DefaultModel = "claude-sonnet-5",
            },
        ],
        DefaultProvider = "work",
        DefaultReasoningLevel = reasoning,
    };

    [Test]
    public async Task Config_verbs_define_no_short_aliases()
    {
        ConfigCommand cmd = new ConfigCommand(
            CreateSettingsStore(CreateTempDir()),
            new FakeSecureKeyStore(),
            new ChoiceConfirmationPrompt(new TestConsole()),
            new FakeTerminalProbe());

        List<Command> subcommands = cmd.Subcommands.ToList();
        await Assert.That(subcommands).IsNotEmpty();

        foreach (Command sub in subcommands)
        {
            await Assert.That(sub.Aliases).IsEmpty();
            foreach (Option option in sub.Options)
            {
                await Assert.That(option.Aliases).IsEmpty();
            }
        }

        await Assert.That(cmd.Options).IsEmpty();
    }

    [Test]
    public async Task Config_surface_exposes_the_saved_default_verbs_with_no_backend_subcommand()
    {
        ConfigCommand cmd = new ConfigCommand(
            CreateSettingsStore(CreateTempDir()),
            new FakeSecureKeyStore(),
            new ChoiceConfirmationPrompt(new TestConsole()),
            new FakeTerminalProbe());

        List<string> verbs = cmd.Subcommands.Select(c => c.Name).ToList();

        await Assert.That(verbs).Contains("show");
        await Assert.That(verbs).Contains("get");
        await Assert.That(verbs).Contains("set");
        await Assert.That(verbs).Contains("clear");
        await Assert.That(verbs).Contains("reset");
        await Assert.That(verbs).Contains("path");
        // The provider surface moved to the top level: config carries
        // no backend subcommand and no deprecated alias.
        await Assert.That(verbs).DoesNotContain("backend");
        await Assert.That(verbs.Count).IsEqualTo(6);

        // Every verb must carry help text, not sit in the help output bare.
        foreach (Command verb in cmd.Subcommands)
        {
            await Assert.That(string.IsNullOrWhiteSpace(verb.Description)).IsFalse();
        }
    }

    [Test]
    public async Task Yes_option_belongs_to_reset_only()
    {
        ConfigCommand cmd = new ConfigCommand(
            CreateSettingsStore(CreateTempDir()),
            new FakeSecureKeyStore(),
            new ChoiceConfirmationPrompt(new TestConsole()),
            new FakeTerminalProbe());

        await Assert.That(cmd.Options).IsEmpty();
        foreach (Command verb in cmd.Subcommands)
        {
            bool hasYes = verb.Options.Any(option => string.Equals(option.Name, "--yes", StringComparison.OrdinalIgnoreCase));
            await Assert.That(hasYes).IsEqualTo(string.Equals(verb.Name, "reset", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Test]
    public async Task ResolveDefaultProvider_returns_default_provider_by_name()
    {
        LauncherSettings settings = new LauncherSettings
        {
            Providers =
            [
                new Provider
                {
                    Name = "other",
                    BaseUri = new Uri("https://other.example.com/v1"),
                    DefaultProtocol = ProtocolKind.Anthropic
                },
                new Provider
                {
                    Name = "default",
                    BaseUri = new Uri("https://api.example.com/v1"),
                    DefaultProtocol = ProtocolKind.OpenAiChat
                }
            ],
            DefaultProvider = "default"
        };

        Provider? backend = ConfigCommand.ResolveDefaultProvider(settings);

        await Assert.That(backend).IsNotNull();
        await Assert.That(backend.Name).IsEqualTo("default");
        await Assert.That(backend.BaseUri).IsEqualTo(new Uri("https://api.example.com/v1"));
    }

    [Test]
    public async Task ResolveDefaultProvider_returns_first_when_no_default_set()
    {
        LauncherSettings settings = new LauncherSettings
        {
            Providers =
            [
                new Provider
                {
                    Name = "first",
                    BaseUri = new Uri("https://first.example.com/v1"),
                    DefaultProtocol = ProtocolKind.OpenAiChat
                }
            ],
            DefaultProvider = string.Empty
        };

        Provider? backend = ConfigCommand.ResolveDefaultProvider(settings);

        await Assert.That(backend).IsNotNull();
        await Assert.That(backend.Name).IsEqualTo("first");
    }

    [Test]
    public async Task ResolveDefaultProvider_returns_null_when_no_providers()
    {
        LauncherSettings settings = new LauncherSettings();

        Provider? backend = ConfigCommand.ResolveDefaultProvider(settings);

        await Assert.That(backend).IsNull();
    }

    [Test]
    public async Task UpdateProvider_updates_existing_provider()
    {
        LauncherSettings settings = new LauncherSettings
        {
            Providers =
            [
                new Provider
                {
                    Name = "default",
                    BaseUri = new Uri("https://old.example.com/v1"),
                    DefaultProtocol = ProtocolKind.OpenAiChat
                }
            ],
            DefaultProvider = "default"
        };

        Provider updated = new Provider
        {
            Name = "default",
            BaseUri = new Uri("https://new.example.com/v1"),
            DefaultProtocol = ProtocolKind.Anthropic
        };

        ConfigCommand.UpdateProvider(settings, updated);

        await Assert.That(settings.Providers).Count().IsEqualTo(1);
        await Assert.That(settings.Providers[0].BaseUri).IsEqualTo(new Uri("https://new.example.com/v1"));
        await Assert.That(settings.Providers[0].DefaultProtocol).IsEqualTo(ProtocolKind.Anthropic);
    }

    [Test]
    public async Task UpdateProvider_adds_new_provider_when_not_exists()
    {
        LauncherSettings settings = new LauncherSettings
        {
            Providers = [],
            DefaultProvider = "new"
        };

        Provider newBackend = new Provider
        {
            Name = "new",
            BaseUri = new Uri("https://new.example.com/v1"),
            DefaultProtocol = ProtocolKind.OpenAiChat
        };

        ConfigCommand.UpdateProvider(settings, newBackend);

        await Assert.That(settings.Providers).Count().IsEqualTo(1);
        await Assert.That(settings.Providers[0].Name).IsEqualTo("new");
    }

    [Test]
    public async Task Show_verb_returns_zero()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            LauncherSettings settings = new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "default",
                        BaseUri = new Uri("https://api.example.com/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat,
                        ApiKey = "harness-shifter-key:default",
                        DefaultModel = "gpt-4"
                    }
                ],
                DefaultProvider = "default"
            };
            store.Save(settings);

            int exitCode = InvokeConfig(store, "config show");

            await Assert.That(exitCode).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Show_verb_no_provider_returns_zero()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            int exitCode = InvokeConfig(store, "config show");

            await Assert.That(exitCode).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Show_no_provider_hint_points_at_new_verbs()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            // ResolveDefaultProvider falls back to the first entry when the
            // pointer is empty, so the no-default hint only surfaces with a
            // genuinely empty backend list (or a dangling pointer).
            store.Save(new LauncherSettings());

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config show"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("No default provider configured.");
            await Assert.That(output).Contains("provider add");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Show_dangling_pointer_hint_points_at_defaultProvider_write()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.work.example/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat
                    }
                ],
                DefaultProvider = "ghost"
            });

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config show"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("No default provider configured.");
            await Assert.That(output).Contains("config set defaultProvider");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Path_verb_prints_the_settings_path_as_one_line_and_exits_zero()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config path"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            // The path must be its own exact line, exactly once -
            // whole-stream equality is forbidden (see ConsoleOutputCapture
            // on foreign output landing in the window): a label prefix, a
            // second line, or the credential-store location (declined for
            // this verb) fails here.
            string[] lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            await Assert.That(lines).Contains(store.SettingsFilePath);
            await Assert.That(lines.Count(line => string.Equals(line, store.SettingsFilePath, StringComparison.Ordinal))).IsEqualTo(1);
            await Assert.That(output.Contains("HarnessShifter-keys.json")).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Path_verb_creates_no_settings_file()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            await Assert.That(File.Exists(store.SettingsFilePath)).IsFalse();
            string[] before = Directory.GetFileSystemEntries(store.SettingsDirectory);
            Array.Sort(before, StringComparer.Ordinal);

            (int exitCode, _) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config path"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(File.Exists(store.SettingsFilePath)).IsFalse();

            // The settings directory holds exactly what the store's own
            // construction left there - the verb adds nothing.
            string[] after = Directory.GetFileSystemEntries(store.SettingsDirectory);
            Array.Sort(after, StringComparer.Ordinal);
            await Assert.That(after).IsEquivalentTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Path_verb_leaves_an_existing_settings_file_untouched()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.work.example/v1"),
                        DefaultProtocol = ProtocolKind.Anthropic
                    }
                ],
                DefaultProvider = "work"
            });
            string before = Fingerprint(store);

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config path"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            // Same exact-line rule as the sibling path test: the whole
            // output may not carry a label, a second line, or a foreign
            // parallel-test line, but the path itself must appear once.
            string[] lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            await Assert.That(lines).Contains(store.SettingsFilePath);
            await Assert.That(lines.Count(line => string.Equals(line, store.SettingsFilePath, StringComparison.Ordinal))).IsEqualTo(1);
            await Assert.That(Fingerprint(store)).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Get_defaultProvider_reads_the_pointer()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.work.example/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat
                    }
                ],
                DefaultProvider = "work"
            });

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config get defaultProvider"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("work");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Get_schemaVersion_reads_the_stamped_version()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings());

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config get schemaVersion"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains(LauncherSettings.CurrentSchemaVersion.ToString());
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Get_providers_lists_names_only()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "default",
                        BaseUri = new Uri("https://api.example.com/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat,
                        ApiKey = "harness-shifter-key:default"
                    },
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.work.example/v1"),
                        DefaultProtocol = ProtocolKind.Anthropic
                    }
                ],
                DefaultProvider = "default"
            });

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config get providers"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("default");
            await Assert.That(output).Contains("work");
            await Assert.That(output.Contains("https://")).IsFalse();
            await Assert.That(output.Contains("harness-shifter-key")).IsFalse();
            await Assert.That(output.Contains("anthropic")).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Get_provider_fields_reads_each_typed_shape()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "default",
                        BaseUri = new Uri("https://api.example.com/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat,
                        DefaultModel = "gpt-4"
                    }
                ],
                DefaultProvider = "default"
            });

            (int endpointExit, string endpointOutput) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config get providers.default.endpoint"))).ConfigureAwait(true);
            (int protocolExit, string protocolOutput) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config get providers.default.protocol"))).ConfigureAwait(true);
            (int modelExit, string modelOutput) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config get providers.default.defaultModel"))).ConfigureAwait(true);

            await Assert.That(endpointExit).IsEqualTo(0);
            await Assert.That(endpointOutput).Contains("https://api.example.com/v1");
            await Assert.That(protocolExit).IsEqualTo(0);
            await Assert.That(protocolOutput).Contains("openai-chat");
            await Assert.That(modelExit).IsEqualTo(0);
            await Assert.That(modelOutput).Contains("gpt-4");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Get_unknown_key_returns_usage_error()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config get providers.default.apiKey"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
            await Assert.That(errorOutput).Contains("Unknown settings key");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Get_unaddressable_provider_key_returns_usage_error()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.work.example/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat
                    }
                ],
                DefaultProvider = "work"
            });

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config get providers.nope.endpoint"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
            await Assert.That(errorOutput).Contains("no provider entry named 'nope'");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_defaultProvider_persists_canonical_name_and_confirms()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.work.example/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat
                    },
                    new Provider
                    {
                        Name = "other",
                        BaseUri = new Uri("https://other.example.com/v1"),
                        DefaultProtocol = ProtocolKind.Anthropic
                    }
                ],
                DefaultProvider = string.Empty
            });

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config set defaultProvider WORK"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("Default provider set to 'work'.");

            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.DefaultProvider).IsEqualTo("work");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_defaultProvider_already_default_is_idempotent_and_leaves_file_unchanged()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            await File.WriteAllTextAsync(
                store.SettingsFilePath,
                """{"providers":[{"name":"work","baseUri":"https://api.example.com/v1","protocol":0}],"defaultProvider":"work","schemaVersion":3}""").ConfigureAwait(true);
            string before = Fingerprint(store);

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config set defaultProvider work"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("Default provider set to 'work'.");
            await Assert.That(Fingerprint(store)).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_defaultProvider_unknown_name_returns_exit_8_with_contract_message()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.work.example/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat
                    }
                ],
                DefaultProvider = string.Empty
            });

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config set defaultProvider nope"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UnknownProviderName);
            await Assert.That(errorOutput).Contains("unknown provider name 'nope'");

            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.DefaultProvider).IsEqualTo(string.Empty);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_schemaVersion_is_rejected_as_usage_error()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            await File.WriteAllTextAsync(
                store.SettingsFilePath,
                """{"providers":[],"defaultProvider":"","schemaVersion":3}""").ConfigureAwait(true);
            string before = Fingerprint(store);

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config set schemaVersion 99"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
            await Assert.That(errorOutput).Contains("read-only");
            await Assert.That(Fingerprint(store)).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_providers_is_rejected_as_usage_error()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.work.example/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat
                    }
                ],
                DefaultProvider = "work"
            });
            string before = Fingerprint(store);

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config set providers work"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
            await Assert.That(errorOutput).Contains("read-only");
            await Assert.That(Fingerprint(store)).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_provider_endpoint_persists_and_confirms()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://old.example.com/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat,
                        ApiKey = "harness-shifter-key:work",
                        DefaultModel = "gpt-4"
                    }
                ],
                DefaultProvider = "work"
            });

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(
                    store,
                    "config set providers.work.endpoint https://new.example.com/v1"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("providers.work.endpoint set to https://new.example.com/v1");

            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.Providers[0].BaseUri).IsEqualTo(new Uri("https://new.example.com/v1"));
            // A field write never disturbs the sibling fields or the key reference.
            await Assert.That(saved.Providers[0].DefaultProtocol).IsEqualTo(ProtocolKind.OpenAiChat);
            await Assert.That(saved.Providers[0].DefaultModel).IsEqualTo("gpt-4");
            await Assert.That(saved.Providers[0].ApiKey).IsEqualTo("harness-shifter-key:work");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_provider_protocol_persists()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.work.example/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat
                    }
                ],
                DefaultProvider = "work"
            });

            int exitCode = InvokeConfig(store, "config set providers.work.protocol anthropic");

            await Assert.That(exitCode).IsEqualTo(0);

            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.Providers[0].DefaultProtocol).IsEqualTo(ProtocolKind.Anthropic);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_provider_defaultModel_persists()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.work.example/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat
                    }
                ],
                DefaultProvider = "work"
            });

            int exitCode = InvokeConfig(store, "config set providers.work.defaultModel claude-sonnet-5");

            await Assert.That(exitCode).IsEqualTo(0);

            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.Providers[0].DefaultModel).IsEqualTo("claude-sonnet-5");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_unknown_key_returns_usage_error()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            await File.WriteAllTextAsync(
                store.SettingsFilePath,
                """{"providers":[{"name":"default","baseUri":"https://api.example.com/v1","protocol":0,"apiKey":"harness-shifter-key:default"}],"defaultProvider":"default","schemaVersion":3}""").ConfigureAwait(true);
            string before = Fingerprint(store);

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config set providers.default.apiKey sk-evil"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
            await Assert.That(errorOutput).Contains("Unknown settings key");
            // The hard boundary: no config set path can write secret material.
            await Assert.That(Fingerprint(store)).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_invalid_protocol_returns_usage_error()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.work.example/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat
                    }
                ],
                DefaultProvider = "work"
            });
            string before = Fingerprint(store);

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config set providers.work.protocol grpc"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
            await Assert.That(errorOutput).Contains("Invalid protocol 'grpc'");
            await Assert.That(Fingerprint(store)).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_invalid_endpoint_returns_usage_error()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.work.example/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat
                    }
                ],
                DefaultProvider = "work"
            });
            string before = Fingerprint(store);

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config set providers.work.endpoint not-a-url"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
            await Assert.That(errorOutput).Contains("Invalid endpoint 'not-a-url'");
            await Assert.That(Fingerprint(store)).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_unaddressable_provider_key_returns_usage_error()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.work.example/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat
                    }
                ],
                DefaultProvider = "work"
            });
            string before = Fingerprint(store);

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(
                    store,
                    "config set providers.nope.endpoint https://x.example/v1"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
            await Assert.That(errorOutput).Contains("no provider entry named 'nope'");
            await Assert.That(Fingerprint(store)).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Removed_config_verbs_no_longer_parse()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);

            string[] removed =
            [
                "config set-default-endpoint https://api.example.com/v1 openai-chat",
                "config set-default-model gpt-4",
                "config set-saved-key my-key",
                "config clear-saved-key"
            ];

            foreach (string args in removed)
            {
                (int exitCode, _) = await ConsoleErrorCapture.RunAsync(() =>
                    Task.FromResult(InvokeConfig(store, args))).ConfigureAwait(true);
                await Assert.That(exitCode is not 0).IsTrue();
            }
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Get_on_unsupported_schema_version_returns_exit_9()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            await File.WriteAllTextAsync(
                store.SettingsFilePath,
                """{ "backends": [], "defaultBackend": "", "schemaVersion": 4 }""").ConfigureAwait(true);
            string before = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config get defaultProvider"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UnsupportedSettingsSchema);
            await Assert.That(errorOutput).Contains("unsupported settings schema version");
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true)).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_on_unsupported_schema_version_returns_exit_9()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            await File.WriteAllTextAsync(
                store.SettingsFilePath,
                """{ "backends": [], "defaultBackend": "", "schemaVersion": 4 }""").ConfigureAwait(true);
            string before = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(
                    store,
                    "config set providers.work.endpoint https://api.example.com/v1"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UnsupportedSettingsSchema);
            await Assert.That(errorOutput).Contains("unsupported settings schema version");
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true)).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Show_on_unsupported_schema_version_returns_exit_9()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            await File.WriteAllTextAsync(
                store.SettingsFilePath,
                """{ "backends": [], "defaultBackend": "", "schemaVersion": 4 }""").ConfigureAwait(true);
            string before = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config show"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UnsupportedSettingsSchema);
            await Assert.That(errorOutput).Contains("unsupported settings schema version");
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true)).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Load_migration_write_failure_returns_config_restore_failure_not_a_crash()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            await File.WriteAllTextAsync(
                store.SettingsFilePath,
                """{"backends":[{"name":"work","baseUri":"https://api.example.com/v1","protocol":0}],"defaultBackend":"work","schemaVersion":2}""").ConfigureAwait(true);

            // Fail the migration rewrite (see SettingsStoreTests): the load
            // fault must surface as the documented ConfigRestoreFailure, not
            // as an unhandled exception with a stack trace and an exit code
            // outside the contract.
            Directory.CreateDirectory(store.SettingsFilePath + ".migrating");

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config show"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.ConfigRestoreFailure);
            await Assert.That(string.IsNullOrWhiteSpace(errorOutput)).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Show_migrates_a_v1_plaintext_file_before_reading_it()
    {
        string tempDir = CreateTempDir();
        try
        {
            FakeSecureKeyStore keyStore = new FakeSecureKeyStore();
            SettingsStore store = CreateSettingsStore(tempDir, keyStore);
            await File.WriteAllTextAsync(
                store.SettingsFilePath,
                """
                {
                  "backends": [
                    {
                      "name": "default",
                      "baseUri": "https://api.example.com/v1",
                      "protocol": 0,
                      "apiKey": "sk-legacy-plaintext"
                    }
                  ],
                  "defaultBackend": "default",
                  "schemaVersion": 1
                }
                """).ConfigureAwait(true);

            int exitCode = InvokeConfig(store, "config show");
            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(keyStore.StoreCallCount).IsEqualTo(1);
            await Assert.That(keyStore.Contains("harness-shifter-key:default")).IsTrue();

            string fileBytes = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);
            string expectedStamp = $"\"schemaVersion\": {LauncherSettings.CurrentSchemaVersion}";
            await Assert.That(fileBytes.Contains(expectedStamp)).IsTrue();
            await Assert.That(fileBytes.Contains("harness-shifter-key:default")).IsTrue();
            await Assert.That(fileBytes.Contains("sk-legacy-plaintext")).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task DefaultReasoningLevel_set_then_get_round_trips_through_the_cli()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(SettingsWithProviders());

            (int setExit, _) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config set defaultReasoningLevel high"))).ConfigureAwait(true);
            (int getExit, string getOutput) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config get defaultReasoningLevel"))).ConfigureAwait(true);

            await Assert.That(setExit).IsEqualTo(0);
            await Assert.That(getExit).IsEqualTo(0);
            await Assert.That(getOutput).Contains("high");
            await Assert.That((await store.LoadAsync().ConfigureAwait(true)).DefaultReasoningLevel).IsEqualTo("high");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Clear_defaultReasoningLevel_removes_only_the_reasoning_default()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(SettingsWithProviders("high"));

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config clear defaultReasoningLevel"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("Default reasoning level cleared.");
            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.DefaultReasoningLevel).IsEqualTo(string.Empty);
            await Assert.That(saved.DefaultProvider).IsEqualTo("work");
            await Assert.That(saved.Providers[0].DefaultModel).IsEqualTo("gpt-4");
            await Assert.That(saved.Providers[0].ApiKey).IsEqualTo("harness-shifter-key:work");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Clear_defaultModel_with_a_provider_clears_only_that_provider()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(SettingsWithProviders("high"));

            int exitCode = InvokeConfig(store, "config clear defaultModel WORK");

            await Assert.That(exitCode).IsEqualTo(0);
            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.Providers[0].DefaultModel).IsNull();
            await Assert.That(saved.Providers[1].DefaultModel).IsEqualTo("claude-sonnet-5");
            await Assert.That(saved.DefaultReasoningLevel).IsEqualTo("high");
            await Assert.That(saved.DefaultProvider).IsEqualTo("work");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Clear_defaultModel_without_a_provider_clears_every_provider()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(SettingsWithProviders());

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config clear defaultModel"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("all providers");
            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.Providers.All(provider => provider.DefaultModel is null)).IsTrue();
            await Assert.That(saved.Providers[0].ApiKey).IsEqualTo("harness-shifter-key:work");
            await Assert.That(saved.DefaultProvider).IsEqualTo("work");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Clear_defaultModel_with_an_unknown_provider_leaves_the_file_untouched()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(SettingsWithProviders());
            string before = Fingerprint(store);

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config clear defaultModel nope"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UnknownProviderName);
            await Assert.That(errorOutput).Contains("unknown provider name 'nope'");
            await Assert.That(Fingerprint(store)).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Reset_interactive_no_leaves_settings_and_credentials_untouched()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            FakeSecureKeyStore keyStore = new();
            keyStore.Seed("harness-shifter-key:work", "secret-work");
            keyStore.Seed("harness-shifter-key:other", "secret-other");
            store.Save(SettingsWithProviders("high"));
            string before = Fingerprint(store);
            TestConsole console = new();
            console.EnqueueChoice("No");

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(
                    store, "config reset", keyStore, console, new FakeTerminalProbe()))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(console.ChoiceCount).IsEqualTo(1);
            await Assert.That(console.Prompts[0].Choices.Select(choice => choice.Name)).IsEquivalentTo(["Yes", "No"]);
            await Assert.That(output).Contains("Reset cancelled");
            await Assert.That(Fingerprint(store)).IsEqualTo(before);
            await Assert.That(keyStore.Contains("harness-shifter-key:work")).IsTrue();
            await Assert.That(keyStore.Contains("harness-shifter-key:other")).IsTrue();
            await Assert.That(keyStore.DeleteCallCount).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Reset_non_interactive_without_yes_refuses_and_names_the_bypass()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            FakeSecureKeyStore keyStore = new();
            keyStore.Seed("harness-shifter-key:work", "secret-work");
            store.Save(SettingsWithProviders("high"));
            string before = Fingerprint(store);
            TestConsole console = new();

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(
                    store, "config reset", keyStore, console, new FakeTerminalProbe(false)))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
            await Assert.That(errorOutput).Contains("config reset --yes");
            await Assert.That(console.ChoiceCount).IsEqualTo(0);
            await Assert.That(Fingerprint(store)).IsEqualTo(before);
            await Assert.That(keyStore.Contains("harness-shifter-key:work")).IsTrue();
            await Assert.That(keyStore.DeleteCallCount).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Reset_with_yes_wipes_every_default_and_deletes_every_stored_key()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            FakeSecureKeyStore keyStore = new();
            keyStore.Seed("harness-shifter-key:work", "secret-work");
            keyStore.Seed("harness-shifter-key:other", "secret-other");
            store.Save(SettingsWithProviders("high") with { MaxCapturedOutputBytes = 8_388_608 });
            TestConsole console = new();

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(
                    store, "config reset --yes", keyStore, console, new FakeTerminalProbe(false)))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("Saved configuration reset.");
            await Assert.That(console.ChoiceCount).IsEqualTo(0);
            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.Providers).IsEmpty();
            await Assert.That(saved.DefaultProvider).IsEqualTo(string.Empty);
            await Assert.That(saved.DefaultReasoningLevel).IsEqualTo(string.Empty);
            await Assert.That(saved.MaxCapturedOutputBytes).IsNull();
            await Assert.That(keyStore.Contains("harness-shifter-key:work")).IsFalse();
            await Assert.That(keyStore.Contains("harness-shifter-key:other")).IsFalse();
            await Assert.That(keyStore.DeleteCallCount).IsEqualTo(2);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Reset_interactive_yes_wipes_after_the_selection()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            FakeSecureKeyStore keyStore = new();
            keyStore.Seed("harness-shifter-key:work", "secret-work");
            keyStore.Seed("harness-shifter-key:other", "secret-other");
            store.Save(SettingsWithProviders("high") with { MaxCapturedOutputBytes = 8_388_608 });
            TestConsole console = new();
            console.EnqueueChoice("Yes");

            int exitCode = InvokeConfig(
                store, "config reset", keyStore, console, new FakeTerminalProbe());

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(console.ChoiceCount).IsEqualTo(1);
            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.Providers).IsEmpty();
            await Assert.That(saved.DefaultReasoningLevel).IsEqualTo(string.Empty);
            await Assert.That(saved.MaxCapturedOutputBytes).IsNull();
            await Assert.That(keyStore.DeleteCallCount).IsEqualTo(2);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Reset_reports_a_settings_save_failure_without_claiming_a_reset()
    {
        string tempDir = CreateTempDir();
        SettingsStore store = CreateSettingsStore(tempDir);
        string settingsPath = store.SettingsFilePath;
        try
        {
            FakeSecureKeyStore keyStore = new();
            keyStore.Seed("harness-shifter-key:work", "secret-work");
            store.Save(SettingsWithProviders());
            // A read-only file lets the load through and makes the final
            // write throw UnauthorizedAccessException.
            File.SetAttributes(settingsPath, FileAttributes.ReadOnly);

            ((int exitCode, string output), string errorOutput) =
                await ConsoleErrorCapture.RunAsync(
                    () => ConsoleOutputCapture.RunAsync(() =>
                        Task.FromResult(InvokeConfig(
                            store, "config reset --yes", keyStore, null, new FakeTerminalProbe())))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.ConfigRestoreFailure);
            await Assert.That(errorOutput).Contains("Settings save failed");
            await Assert.That(errorOutput).Contains("No stored keys were deleted");
            await Assert.That(output).DoesNotContain("Saved configuration reset.");
            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.Providers).IsNotEmpty();
            await Assert.That(keyStore.Contains("harness-shifter-key:work")).IsTrue();
            await Assert.That(keyStore.DeleteCallCount).IsEqualTo(0);
        }
        finally
        {
            if (File.Exists(settingsPath))
            {
                File.SetAttributes(settingsPath, FileAttributes.Normal);
            }
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Reset_save_failure_preserves_credentials_without_attempting_deletion()
    {
        string tempDir = CreateTempDir();
        SettingsStore store = CreateSettingsStore(tempDir);
        string settingsPath = store.SettingsFilePath;
        try
        {
            FakeSecureKeyStore keyStore = new() { FailDelete = true };
            keyStore.Seed("harness-shifter-key:work", "secret-work");
            keyStore.Seed("harness-shifter-key:other", "secret-other");
            store.Save(SettingsWithProviders());
            File.SetAttributes(settingsPath, FileAttributes.ReadOnly);

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(
                    store, "config reset --yes", keyStore, null, new FakeTerminalProbe()))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.ConfigRestoreFailure);
            await Assert.That(errorOutput).Contains("Settings save failed");
            await Assert.That(errorOutput).DoesNotContain("Orphaned credential");
            await Assert.That(keyStore.DeleteCallCount).IsEqualTo(0);
            await Assert.That(keyStore.Contains("harness-shifter-key:work")).IsTrue();
            await Assert.That(keyStore.Contains("harness-shifter-key:other")).IsTrue();
        }
        finally
        {
            if (File.Exists(settingsPath))
            {
                File.SetAttributes(settingsPath, FileAttributes.Normal);
            }
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Reset_reports_a_credential_deletion_failure_but_still_wipes()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            FakeSecureKeyStore keyStore = new() { FailDelete = true };
            keyStore.Seed("harness-shifter-key:work", "secret-work");
            store.Save(SettingsWithProviders());

            (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(
                    store, "config reset --yes", keyStore, null, new FakeTerminalProbe()))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.ConfigRestoreFailure);
            await Assert.That(string.IsNullOrWhiteSpace(errorOutput)).IsFalse();
            await Assert.That(errorOutput).Contains("reference 'harness-shifter-key:work'");
            await Assert.That(errorOutput).Contains("reference 'harness-shifter-key:other'");
            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.Providers).IsEmpty();
            await Assert.That(saved.DefaultProvider).IsEqualTo(string.Empty);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Config_key_help_text_names_maxCapturedOutputBytes_on_get_set_and_clear()
    {
        ConfigCommand cmd = new ConfigCommand(
            CreateSettingsStore(CreateTempDir()),
            new FakeSecureKeyStore(),
            new ChoiceConfirmationPrompt(new TestConsole()),
            new FakeTerminalProbe());

        Dictionary<string, Command> verbs = cmd.Subcommands.ToDictionary(verb => verb.Name, StringComparer.Ordinal);
        foreach (string verbName in new[] { "get", "set", "clear" })
        {
            string description = verbs[verbName].Arguments.First().Description ?? string.Empty;
            await Assert.That(description.Contains("maxCapturedOutputBytes")).IsTrue();
        }
    }

    [Test]
    public async Task Unknown_key_messages_name_maxCapturedOutputBytes()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);

            (_, string getError) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config get notAKey"))).ConfigureAwait(true);
            (_, string clearError) = await ConsoleErrorCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config clear notAKey"))).ConfigureAwait(true);

            await Assert.That(getError).Contains("maxCapturedOutputBytes");
            await Assert.That(clearError).Contains("maxCapturedOutputBytes");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_maxCapturedOutputBytes_persists_a_positive_value()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings());

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config set maxCapturedOutputBytes 8388608"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("maxCapturedOutputBytes set to 8388608");
            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.MaxCapturedOutputBytes).IsEqualTo(8_388_608L);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_maxCapturedOutputBytes_zero_is_stored_as_zero()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings());

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config set maxCapturedOutputBytes 0"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("maxCapturedOutputBytes set to 0");
            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.MaxCapturedOutputBytes).IsEqualTo(0L);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Set_maxCapturedOutputBytes_refusals_are_usage_errors_and_leave_the_file_unchanged()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings());
            string before = Fingerprint(store);
            string[] refused = ["1M", "1KB", "1073741825", "1.5", "-1"];

            foreach (string value in refused)
            {
                (int exitCode, string errorOutput) = await ConsoleErrorCapture.RunAsync(() =>
                    Task.FromResult(InvokeConfig(store, $"config set maxCapturedOutputBytes {value}"))).ConfigureAwait(true);

                await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
                await Assert.That(errorOutput).Contains("Invalid maxCapturedOutputBytes");
                await Assert.That(Fingerprint(store)).IsEqualTo(before);
            }

            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.MaxCapturedOutputBytes).IsNull();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Get_maxCapturedOutputBytes_reads_the_stored_value()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings { MaxCapturedOutputBytes = 8_388_608 });

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config get maxCapturedOutputBytes"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("8388608");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Get_unset_maxCapturedOutputBytes_reads_empty_not_the_default()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings());

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config get maxCapturedOutputBytes"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            string defaultCap = ConfigKeyResolver.DefaultMaxCapturedOutputBytes.ToString();
            await Assert.That(output.Contains(defaultCap)).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Show_with_no_provider_displays_the_effective_default_cap()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings());

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config show"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("No default provider configured.");
            string defaultCap = ConfigKeyResolver.DefaultMaxCapturedOutputBytes.ToString();
            await Assert.That(output).Contains($"maxCapturedOutputBytes: {defaultCap}");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Show_with_no_provider_displays_the_stored_cap()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings { MaxCapturedOutputBytes = 8_388_608 });

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config show"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("No default provider configured.");
            await Assert.That(output).Contains("maxCapturedOutputBytes: 8388608");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Show_with_a_provider_also_displays_the_cap()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(SettingsWithProviders() with { MaxCapturedOutputBytes = 1_048_576 });

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config show"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("Endpoint:");
            await Assert.That(output).Contains("maxCapturedOutputBytes: 1048576");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Show_with_a_negative_stored_cap_displays_the_default_the_launch_would_use()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings { MaxCapturedOutputBytes = -1 });

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config show"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            string defaultCap = ConfigKeyResolver.DefaultMaxCapturedOutputBytes.ToString();
            await Assert.That(output).Contains($"maxCapturedOutputBytes: {defaultCap}");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Show_with_a_stored_zero_cap_displays_zero()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings { MaxCapturedOutputBytes = 0 });

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config show"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("maxCapturedOutputBytes: 0");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Clear_maxCapturedOutputBytes_removes_the_stored_value()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings { MaxCapturedOutputBytes = 8_388_608 });

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config clear maxCapturedOutputBytes"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("maxCapturedOutputBytes cleared");
            LauncherSettings saved = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(saved.MaxCapturedOutputBytes).IsNull();

            (_, string showOutput) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config show"))).ConfigureAwait(true);
            string defaultCap = ConfigKeyResolver.DefaultMaxCapturedOutputBytes.ToString();
            await Assert.That(showOutput).Contains($"maxCapturedOutputBytes: {defaultCap}");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Clear_unset_maxCapturedOutputBytes_is_idempotent_and_leaves_the_file_unchanged()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = CreateSettingsStore(tempDir);
            store.Save(new LauncherSettings());
            string before = Fingerprint(store);

            (int exitCode, string output) = await ConsoleOutputCapture.RunAsync(() =>
                Task.FromResult(InvokeConfig(store, "config clear maxCapturedOutputBytes"))).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(output).Contains("maxCapturedOutputBytes cleared");
            await Assert.That(Fingerprint(store)).IsEqualTo(before);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }
}
