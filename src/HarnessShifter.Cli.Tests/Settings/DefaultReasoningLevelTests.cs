using System.CommandLine;
using System.Text.Json;
using HarnessShifter.Cli.Commands;
using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Settings;

namespace HarnessShifter.Cli.Tests.Settings;

/// <summary>
/// The launcher-settings reasoning default: its round trip through the store,
/// the typed-key read/write surface both write paths share, and the
/// <c>--persist</c> vocabulary that gained exactly one value.
/// </summary>
public class DefaultReasoningLevelTests
{
    private static LauncherSettings SettingsWith(string level = "") =>
        new()
        {
            Providers =
            [
                new Provider
                {
                    Name = "default",
                    BaseUri = new Uri("https://api.example.com/v1"),
                    DefaultProtocol = ProtocolKind.OpenAiChat,
                    DefaultModel = "gpt-4",
                    ApiKey = "harness-shifter-key:default",
                },
            ],
            DefaultProvider = "default",
            DefaultReasoningLevel = level,
        };

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Test]
    public async Task DefaultReasoningLevel_round_trips_through_the_store()
    {
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = new(tempDir);
            store.Save(SettingsWith("high"));

            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);

            await Assert.That(loaded.DefaultReasoningLevel).IsEqualTo("high");
            using JsonDocument document = JsonDocument.Parse(
                await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true));
            await Assert.That(
                    document.RootElement.GetProperty("defaultReasoningLevel").GetString())
                .IsEqualTo("high");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Store_loads_a_file_carrying_the_key_and_an_unknown_key()
    {
        // Schema tolerance is the existing loader behaviour: a build that does
        // not know a key leaves it alone rather than refusing the whole file.
        string tempDir = CreateTempDir();
        try
        {
            SettingsStore store = new(tempDir);
            await File.WriteAllTextAsync(
                store.SettingsFilePath,
                """
                {
                  "providers": [],
                  "defaultProvider": "",
                  "defaultReasoningLevel": "medium",
                  "someFutureKey": "ignored",
                  "schemaVersion": 3
                }
                """).ConfigureAwait(true);

            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);

            await Assert.That(loaded.DefaultReasoningLevel).IsEqualTo("medium");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Config_get_defaultReasoningLevel_reads_the_saved_value()
    {
        ConfigKeyResult result = ConfigKeyResolver.Get(SettingsWith("xhigh"), "defaultReasoningLevel");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value).IsEqualTo("xhigh");
    }

    [Test]
    public async Task Config_get_defaultReasoningLevel_is_empty_when_unset()
    {
        ConfigKeyResult result = ConfigKeyResolver.Get(SettingsWith(), "defaultReasoningLevel");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Config_set_defaultReasoningLevel_writes_the_value_without_touching_providers()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "defaultReasoningLevel", "low");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.AlreadySatisfied).IsFalse();
        await Assert.That(result.Settings).IsNotNull();
        await Assert.That(result.Settings.DefaultReasoningLevel).IsEqualTo("low");
        // No provider-switch validation or mutation on this plain global key.
        await Assert.That(result.Settings.DefaultProvider).IsEqualTo("default");
        await Assert.That(result.Settings.Providers[0].DefaultModel).IsEqualTo("gpt-4");
        await Assert.That(result.Settings.Providers[0].ApiKey).IsEqualTo("harness-shifter-key:default");
    }

    [Test]
    public async Task Config_set_defaultReasoningLevel_is_idempotent()
    {
        ConfigKeyResult result = ConfigKeyResolver.Set(SettingsWith("high"), "defaultReasoningLevel", "high");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.AlreadySatisfied).IsTrue();
        await Assert.That(result.Settings).IsNotNull();
        await Assert.That(result.Settings.DefaultReasoningLevel).IsEqualTo("high");
    }

    [Test]
    public async Task Config_set_and_get_defaultReasoningLevel_round_trip_a_written_value()
    {
        LauncherSettings settings = SettingsWith();
        ConfigKeyResult written = ConfigKeyResolver.Set(settings, "defaultReasoningLevel", "minimal");

        ConfigKeyResult read = ConfigKeyResolver.Get(written.Settings!, "defaultReasoningLevel");

        await Assert.That(read.IsSuccess).IsTrue();
        await Assert.That(read.Value).IsEqualTo("minimal");
    }

    [Test]
    public async Task Persist_option_accepts_reasoning_alongside_config_and_model()
    {
        LaunchCommand command = new();
        ParseResult result = command.Parse(
            "launch opencode --persist config model reasoning");

        await Assert.That(result.Errors).IsEmpty();
        IReadOnlyList<string> parsed = LaunchCommand.ParsePersistValues(
            result.GetValue(LaunchCommand.PersistOption)!);
        await Assert.That(parsed).Contains("config");
        await Assert.That(parsed).Contains("model");
        await Assert.That(parsed).Contains("reasoning");
    }

    [Test]
    public async Task Persist_option_accepts_reasoning_in_a_comma_list()
    {
        IReadOnlyList<string> parsed = LaunchCommand.ParsePersistValues(["config,reasoning"]);

        await Assert.That(parsed).Contains("config");
        await Assert.That(parsed).Contains("reasoning");
    }

    [Test]
    public async Task Persist_option_still_rejects_values_outside_the_three_member_family()
    {
        LaunchCommand command = new();
        ParseResult result = command.Parse("launch opencode --persist backend");

        await Assert.That(result.Errors).IsNotEmpty();
        await Assert.That(result.Errors[0].Message).Contains("config, model, reasoning");
    }
}
