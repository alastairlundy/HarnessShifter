using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Settings;

namespace HarnessShifter.Cli.Tests.Settings;

public class ConfigKeyResolverTests
{
    private static LauncherSettings SettingsWith(
        string defaultProvider = "default",
        string? apiKey = "harness-shifter-key:default",
        string? defaultModel = "gpt-4") =>
        new()
        {
            Providers =
            [
                new Provider
                {
                    Name = "default",
                    BaseUri = new Uri("https://api.example.com/v1"),
                    DefaultProtocol = ProtocolKind.OpenAiChat,
                    ApiKey = apiKey,
                    DefaultModel = defaultModel
                },
                new Provider
                {
                    Name = "work",
                    BaseUri = new Uri("https://api.work.example/v1"),
                    DefaultProtocol = ProtocolKind.Anthropic
                }
            ],
            DefaultProvider = defaultProvider
        };

    [Test]
    public async Task Get_defaultProvider_returns_the_pointer()
    {
        ConfigKeyResult result = ConfigKeyResolver.Get(SettingsWith(), "defaultProvider");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value).IsEqualTo("default");
    }

    [Test]
    public async Task Get_schemaVersion_returns_the_stamped_version()
    {
        ConfigKeyResult result = ConfigKeyResolver.Get(SettingsWith(), "schemaVersion");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value).IsEqualTo(LauncherSettings.CurrentSchemaVersion.ToString());
    }

    [Test]
    public async Task Get_providers_returns_names_only_never_endpoint_protocol_or_key_values()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Get(settings, "providers");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value).IsNotNull();
        await Assert.That(result.Value).Contains("default");
        await Assert.That(result.Value).Contains("work");
        await Assert.That(result.Value.Contains("https://")).IsFalse();
        await Assert.That(result.Value.Contains("openai")).IsFalse();
        await Assert.That(result.Value.Contains("anthropic")).IsFalse();
        await Assert.That(result.Value.Contains("harness-shifter-key")).IsFalse();
    }

    [Test]
    public async Task Get_provider_fields_round_trip_each_shape()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult endpoint = ConfigKeyResolver.Get(settings, "providers.default.endpoint");
        ConfigKeyResult protocol = ConfigKeyResolver.Get(settings, "providers.default.protocol");
        ConfigKeyResult model = ConfigKeyResolver.Get(settings, "providers.default.defaultModel");

        await Assert.That(endpoint.Value).IsEqualTo("https://api.example.com/v1");
        await Assert.That(protocol.Value).IsEqualTo("openai-chat");
        await Assert.That(model.Value).IsEqualTo("gpt-4");
    }

    [Test]
    public async Task Get_provider_field_with_unset_model_reads_empty_not_null()
    {
        ConfigKeyResult result = ConfigKeyResolver.Get(SettingsWith(defaultModel: null), "providers.default.defaultModel");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Get_session_header_reads_each_provider_independently()
    {
        LauncherSettings settings = SettingsWith();
        ConfigKeyResolver.Set(settings, "providers.default.sessionHeader", "X-Session-Id");
        ConfigKeyResolver.Set(settings, "providers.work.sessionHeader", "X-Conversation-Id");

        await Assert.That(ConfigKeyResolver.Get(settings, "providers.default.sessionHeader").Value)
            .IsEqualTo("X-Session-Id");
        await Assert.That(ConfigKeyResolver.Get(settings, "providers.work.sessionHeader").Value)
            .IsEqualTo("X-Conversation-Id");
        await Assert.That(ConfigKeyResolver.Get(settings, "providers.default.sessionHeader").IsSuccess).IsTrue();
    }

    [Test]
    public async Task Get_unset_session_header_reads_empty()
    {
        ConfigKeyResult result = ConfigKeyResolver.Get(SettingsWith(), "providers.default.sessionHeader");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Get_unknown_key_is_a_usage_error()
    {
        ConfigKeyResult result = ConfigKeyResolver.Get(SettingsWith(), "providers.default.apiKey");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.UnknownKey);
    }

    [Test]
    public async Task Get_unaddressable_provider_key_is_a_usage_error()
    {
        ConfigKeyResult result = ConfigKeyResolver.Get(SettingsWith(), "providers.nope.endpoint");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.UnaddressableKey);
    }

    [Test]
    public async Task Get_malformed_dotted_key_is_unknown()
    {
        ConfigKeyResult result = ConfigKeyResolver.Get(SettingsWith(), "providers.default");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.UnknownKey);
    }

    [Test]
    public async Task Set_defaultProvider_persists_the_canonical_entry_name()
    {
        LauncherSettings settings = SettingsWith(defaultProvider: string.Empty);

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "defaultProvider", "WORK");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.AlreadySatisfied).IsFalse();
        // The pointer stores the canonical entry name, not the typed casing.
        await Assert.That(result.Settings).IsNotNull();
        await Assert.That(result.Settings.DefaultProvider).IsEqualTo("work");
        await Assert.That(result.Message).Contains("'work'");
    }

    [Test]
    public async Task Set_defaultProvider_already_default_is_idempotent()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "defaultProvider", "default");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.AlreadySatisfied).IsTrue();
        await Assert.That(result.Settings).IsNotNull();
        await Assert.That(result.Settings.DefaultProvider).IsEqualTo("default");
    }

    [Test]
    public async Task Set_defaultProvider_unknown_name_is_the_exit_8_failure_class()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "defaultProvider", "nope");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.UnknownProviderName);
        // The contract message from provider resolution, not a bespoke string.
        await Assert.That(result.Message).Contains("unknown provider name 'nope'");
    }

    [Test]
    public async Task Set_schemaVersion_is_read_only()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "schemaVersion", "99");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.ReadOnlyKey);
    }

    [Test]
    public async Task Set_providers_is_read_only()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "providers", "default");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.ReadOnlyKey);
    }

    [Test]
    public async Task Set_provider_endpoint_persists_and_leaves_other_fields_untouched()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(
            settings, "providers.work.endpoint", "https://new.example.com/v1");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Settings).IsNotNull();
        Provider updated = result.Settings.Providers.Single(b => string.Equals(b.Name, "work", StringComparison.Ordinal));
        await Assert.That(updated.BaseUri).IsEqualTo(new Uri("https://new.example.com/v1"));
        await Assert.That(updated.DefaultProtocol).IsEqualTo(ProtocolKind.Anthropic);
        await Assert.That(updated.DefaultModel).IsNull();
        await Assert.That(updated.ApiKey).IsNull();
        // The sibling default entry is untouched.
        await Assert.That(result.Settings.Providers[0].BaseUri).IsEqualTo(new Uri("https://api.example.com/v1"));
    }

    [Test]
    public async Task Set_provider_protocol_persists()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "providers.default.protocol", "anthropic");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Settings).IsNotNull();
        await Assert.That(result.Settings.Providers[0].DefaultProtocol).IsEqualTo(ProtocolKind.Anthropic);
        await Assert.That(result.Settings.Providers[0].BaseUri).IsEqualTo(new Uri("https://api.example.com/v1"));
    }

    [Test]
    public async Task Set_provider_defaultModel_persists()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "providers.default.defaultModel", "claude-sonnet-5");
        await Assert.That(result.Settings).IsNotNull();
        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Settings.Providers[0].DefaultModel).IsEqualTo("claude-sonnet-5");
    }

    [Test]
    public async Task Set_session_header_persists_without_touching_sibling_fields()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(
            settings, "providers.default.sessionHeader", "X-Session-Id");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Settings).IsNotNull();
        Provider updated = result.Settings.Providers[0];
        await Assert.That(updated.SessionHeader).IsEqualTo("X-Session-Id");
        await Assert.That(updated.DefaultModel).IsEqualTo("gpt-4");
        await Assert.That(updated.ApiKey).IsEqualTo("harness-shifter-key:default");
        await Assert.That(result.Settings.Providers[1].SessionHeader).IsNull();
    }

    [Test]
    public async Task Set_empty_session_header_unsets_it()
    {
        LauncherSettings settings = SettingsWith();
        ConfigKeyResolver.Set(settings, "providers.default.sessionHeader", "X-Session-Id");

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "providers.default.sessionHeader", "  ");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Settings).IsNotNull();
        await Assert.That(result.Settings.Providers[0].SessionHeader).IsNull();
        await Assert.That(ConfigKeyResolver.Get(result.Settings, "providers.default.sessionHeader").Value)
            .IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Set_invalid_session_header_fails_without_mutating()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(
            settings, "providers.default.sessionHeader", "X Session:Id");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.InvalidValue);
        await Assert.That(result.Settings).IsNull();
        await Assert.That(settings.Providers[0].SessionHeader).IsNull();
    }

    [Test]
    public async Task Set_session_header_rejects_non_token_characters_and_accepts_token_punctuation()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult slash = ConfigKeyResolver.Set(
            settings, "providers.default.sessionHeader", "X/Session");
        await Assert.That(slash.IsSuccess).IsFalse();
        await Assert.That(slash.Failure).IsEqualTo(ConfigKeyFailure.InvalidValue);

        ConfigKeyResult unicode = ConfigKeyResolver.Set(
            settings, "providers.default.sessionHeader", "X-Séssion");
        await Assert.That(unicode.IsSuccess).IsFalse();

        ConfigKeyResult token = ConfigKeyResolver.Set(
            settings, "providers.default.sessionHeader", "X-Custom_1|v2");
        await Assert.That(token.IsSuccess).IsTrue();
        await Assert.That(ConfigKeyResolver.Get(settings, "providers.default.sessionHeader").Value)
            .IsEqualTo("X-Custom_1|v2");
    }

    [Test]
    public async Task Set_invalid_endpoint_is_an_invalid_value()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "providers.default.endpoint", "not-a-url");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.InvalidValue);
    }

    [Test]
    public async Task Set_invalid_protocol_is_an_invalid_value()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "providers.default.protocol", "grpc");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.InvalidValue);
    }

    [Test]
    public async Task Set_unknown_key_is_a_usage_error()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "providers.default.apiKey", "sk-secret");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.UnknownKey);
        // The hard boundary: no config set key can write secret material.
        await Assert.That(settings.Providers[0].ApiKey).IsEqualTo("harness-shifter-key:default");
    }

    [Test]
    public async Task Set_unaddressable_provider_key_is_a_usage_error()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "providers.nope.endpoint", "https://x.example/v1");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.UnaddressableKey);
        await Assert.That(settings.Providers).Count().IsEqualTo(2);
    }

    [Test]
    public async Task Set_provider_field_never_mutates_on_failure()
    {
        LauncherSettings settings = SettingsWith();
        string before = settings.Providers[0].BaseUri.ToString();

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "providers.default.endpoint", "not-a-url");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(settings.Providers[0].BaseUri.ToString()).IsEqualTo(before);
    }

    [Test]
    public async Task Get_model_level_key_is_outside_the_closed_set()
    {
        // Models are deliberately not scriptable through config: the
        // model catalogue is owned by the `provider model` verbs.
        ConfigKeyResult result = ConfigKeyResolver.Get(SettingsWith(), "providers.default.models");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.UnknownKey);
    }

    [Test]
    public async Task Set_model_level_key_is_outside_the_closed_set()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Set(settings, "providers.default.models", "gpt-5");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.UnknownKey);
        await Assert.That(settings.Providers[0].Models).IsEmpty();
    }

    [Test]
    public async Task Clear_defaultReasoningLevel_removes_only_the_reasoning_default()
    {
        LauncherSettings settings = SettingsWith() with { DefaultReasoningLevel = "high" };

        ConfigKeyResult result = ConfigKeyResolver.Clear(settings, "defaultReasoningLevel");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.AlreadySatisfied).IsFalse();
        await Assert.That(result.Settings).IsNotNull();
        await Assert.That(result.Settings.DefaultReasoningLevel).IsEqualTo(string.Empty);
        await Assert.That(result.Settings.DefaultProvider).IsEqualTo("default");
        await Assert.That(result.Settings.Providers[0].DefaultModel).IsEqualTo("gpt-4");
        await Assert.That(result.Settings.Providers[0].ApiKey).IsEqualTo("harness-shifter-key:default");
    }

    [Test]
    public async Task Clear_defaultReasoningLevel_is_idempotent_and_rejects_a_provider()
    {
        ConfigKeyResult alreadyEmpty = ConfigKeyResolver.Clear(SettingsWith(), "defaultReasoningLevel");
        ConfigKeyResult scoped = ConfigKeyResolver.Clear(SettingsWith(), "defaultReasoningLevel", "default");

        await Assert.That(alreadyEmpty.IsSuccess).IsTrue();
        await Assert.That(alreadyEmpty.AlreadySatisfied).IsTrue();
        await Assert.That(scoped.IsSuccess).IsFalse();
        await Assert.That(scoped.Failure).IsEqualTo(ConfigKeyFailure.InvalidValue);
    }

    [Test]
    public async Task Clear_defaultModel_with_a_provider_removes_only_that_model()
    {
        LauncherSettings settings = SettingsWith();
        settings.Providers[1] = settings.Providers[1] with { DefaultModel = "sonnet" };

        ConfigKeyResult result = ConfigKeyResolver.Clear(settings, "defaultModel", "DEFAULT");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Settings).IsNotNull();
        await Assert.That(result.Settings.Providers[0].DefaultModel).IsNull();
        await Assert.That(result.Settings.Providers[1].DefaultModel).IsEqualTo("sonnet");
        await Assert.That(result.Settings.Providers[0].ApiKey).IsEqualTo("harness-shifter-key:default");
    }

    [Test]
    public async Task Clear_defaultModel_without_a_provider_removes_every_model()
    {
        LauncherSettings settings = SettingsWith();
        settings.Providers[1] = settings.Providers[1] with { DefaultModel = "sonnet" };

        ConfigKeyResult result = ConfigKeyResolver.Clear(settings, "defaultModel");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Settings).IsNotNull();
        await Assert.That(result.Settings.Providers.All(provider => provider.DefaultModel is null)).IsTrue();
        await Assert.That(result.Settings.DefaultProvider).IsEqualTo("default");
    }

    [Test]
    public async Task Clear_defaultModel_unknown_provider_is_the_exit_8_failure_class()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Clear(settings, "defaultModel", "nope");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.UnknownProviderName);
        await Assert.That(settings.Providers[0].DefaultModel).IsEqualTo("gpt-4");
    }

    [Test]
    public async Task Clear_outside_the_two_defaults_is_unknown()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult result = ConfigKeyResolver.Clear(settings, "defaultProvider");

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.UnknownKey);
        await Assert.That(settings.DefaultProvider).IsEqualTo("default");
    }

    [Test]
    public async Task Get_maxCapturedOutputBytes_reads_the_stored_value()
    {
        LauncherSettings settings = SettingsWith() with { MaxCapturedOutputBytes = 8_388_608 };

        ConfigKeyResult result = ConfigKeyResolver.Get(settings, "maxCapturedOutputBytes");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value).IsEqualTo("8388608");
    }

    [Test]
    public async Task Get_unset_maxCapturedOutputBytes_reads_empty_not_the_default()
    {
        ConfigKeyResult result = ConfigKeyResolver.Get(SettingsWith(), "maxCapturedOutputBytes");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Set_maxCapturedOutputBytes_stores_zero_and_a_positive_integer_verbatim()
    {
        LauncherSettings settings = SettingsWith();

        ConfigKeyResult zero = ConfigKeyResolver.Set(settings, "maxCapturedOutputBytes", "0");
        await Assert.That(zero.IsSuccess).IsTrue();
        await Assert.That(zero.Settings).IsNotNull();
        await Assert.That(zero.Settings.MaxCapturedOutputBytes).IsEqualTo(0L);
        await Assert.That(zero.Message).Contains("maxCapturedOutputBytes set to 0");

        ConfigKeyResult positive = ConfigKeyResolver.Set(settings, "maxCapturedOutputBytes", "8388608");
        await Assert.That(positive.IsSuccess).IsTrue();
        await Assert.That(positive.Settings).IsNotNull();
        await Assert.That(positive.Settings.MaxCapturedOutputBytes).IsEqualTo(8_388_608L);
        // The write returns a snapshot; the caller's settings stay untouched.
        await Assert.That(settings.MaxCapturedOutputBytes).IsNull();
    }

    [Test]
    public async Task Set_maxCapturedOutputBytes_accepts_the_ceiling()
    {
        ConfigKeyResult result = ConfigKeyResolver.Set(SettingsWith(), "maxCapturedOutputBytes", "1073741824");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Settings).IsNotNull();
        await Assert.That(result.Settings.MaxCapturedOutputBytes).IsEqualTo(1_073_741_824L);
    }

    [Test]
    public async Task Set_maxCapturedOutputBytes_refuses_values_outside_the_accept_table()
    {
        string[] refused = ["-1", "1M", "1KB", "1073741825", "1.5", " 10", "+10", "", "abc"];
        LauncherSettings settings = SettingsWith();

        foreach (string value in refused)
        {
            ConfigKeyResult result = ConfigKeyResolver.Set(settings, "maxCapturedOutputBytes", value);

            await Assert.That(result.IsSuccess).IsFalse();
            await Assert.That(result.Failure).IsEqualTo(ConfigKeyFailure.InvalidValue);
            await Assert.That(result.Settings).IsNull();
            await Assert.That(settings.MaxCapturedOutputBytes).IsNull();
        }
    }

    [Test]
    public async Task Clear_maxCapturedOutputBytes_removes_the_stored_value()
    {
        LauncherSettings settings = SettingsWith() with { MaxCapturedOutputBytes = 8_388_608 };

        ConfigKeyResult result = ConfigKeyResolver.Clear(settings, "maxCapturedOutputBytes");

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.AlreadySatisfied).IsFalse();
        await Assert.That(result.Settings).IsNotNull();
        await Assert.That(result.Settings.MaxCapturedOutputBytes).IsNull();
        await Assert.That(result.Settings.DefaultProvider).IsEqualTo("default");
    }

    [Test]
    public async Task Clear_maxCapturedOutputBytes_is_idempotent_and_rejects_a_provider()
    {
        ConfigKeyResult alreadyUnset = ConfigKeyResolver.Clear(SettingsWith(), "maxCapturedOutputBytes");
        ConfigKeyResult scoped = ConfigKeyResolver.Clear(SettingsWith(), "maxCapturedOutputBytes", "default");

        await Assert.That(alreadyUnset.IsSuccess).IsTrue();
        await Assert.That(alreadyUnset.AlreadySatisfied).IsTrue();
        await Assert.That(scoped.IsSuccess).IsFalse();
        await Assert.That(scoped.Failure).IsEqualTo(ConfigKeyFailure.InvalidValue);
    }
}
