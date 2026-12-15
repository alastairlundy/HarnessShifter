using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Settings;

namespace HarnessShifter.Cli.Tests.Providers;

public class ProviderResolutionTests
{
    private static Provider Entry(
        string name,
        string uri = "https://api.example.com/v1",
        ProtocolKind protocol = ProtocolKind.OpenAiChat,
        string? defaultModel = null,
        string? apiKey = null,
        IList<ModelEntry>? models = null) => new()
    {
        Name = name,
        BaseUri = new Uri(uri),
        DefaultProtocol = protocol,
        DefaultModel = defaultModel,
        ApiKey = apiKey,
        Models = models ?? []
    };

    private static ModelEntry Model(string name, ProtocolKind? protocol = null, Uri? endpoint = null) =>
        new() { Name = name, Protocol = protocol, Endpoint = endpoint };

    private static LauncherSettings SettingsWith(string defaultPointer, params Provider[] providers) => new()
    {
        Providers = [.. providers],
        DefaultProvider = defaultPointer
    };

    private static LaunchResolution.ProviderCase CaseOf(ProviderResolutionResult result) =>
        (LaunchResolution.ProviderCase)((ProviderResolutionResult.Resolved)result).Launch;

    [Test]
    public async Task Resolve_selects_entry_named_by_provider_flag()
    {
        LauncherSettings settings = SettingsWith("primary", Entry("primary"), Entry("secondary"));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, "secondary", null, null, null);

        await Assert.That(CaseOf(result).Provider.Name).IsEqualTo("secondary");
    }

    [Test]
    public async Task Resolve_matches_provider_name_case_insensitively()
    {
        LauncherSettings settings = SettingsWith("primary", Entry("primary"), Entry("secondary"));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, "SECONDARY", null, null, null);

        await Assert.That(CaseOf(result).Provider.Name).IsEqualTo("secondary");
    }

    [Test]
    public async Task Resolve_flag_pair_replaces_endpoint_and_protocol_for_the_session()
    {
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry("primary"),
            Entry(
                "secondary",
                uri: "https://secondary.example/v1",
                protocol: ProtocolKind.OpenAiResponses,
                defaultModel: "gpt-4o",
                apiKey: "harness-shifter-key:secondary"));

        ProviderResolutionResult result = ProviderResolution.Resolve(
            settings,
            "secondary",
            "https://override.example/v1",
            "openai-chat",
            null);

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.BaseUri).IsEqualTo(new Uri("https://override.example/v1"));
        await Assert.That(providerCase.Protocol).IsEqualTo(ProtocolKind.OpenAiChat);
        // Every other field comes from the saved entry - including the key,
        // which is never overridable per launch.
        await Assert.That(providerCase.Provider.Name).IsEqualTo("secondary");
        await Assert.That(providerCase.Provider.DefaultModel).IsEqualTo("gpt-4o");
        await Assert.That(providerCase.Provider.ApiKey).IsEqualTo("harness-shifter-key:secondary");
    }

    [Test]
    public async Task Resolve_model_flag_overrides_only_the_model()
    {
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry("primary"),
            Entry(
                "secondary",
                uri: "https://secondary.example/v1",
                protocol: ProtocolKind.OpenAiResponses,
                defaultModel: "gpt-4o"));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, "secondary", null, null, "gpt-5");

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.Model).IsEqualTo("gpt-5");
        await Assert.That(providerCase.BaseUri).IsEqualTo(new Uri("https://secondary.example/v1"));
        await Assert.That(providerCase.Protocol).IsEqualTo(ProtocolKind.OpenAiResponses);
    }

    [Test]
    public async Task Resolve_without_flags_reads_the_default_pointer_only()
    {
        LauncherSettings settings = SettingsWith("secondary", Entry("primary"), Entry("secondary"));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, null, null, null, null);

        await Assert.That(CaseOf(result).Provider.Name).IsEqualTo("secondary");
    }

    [Test]
    public async Task Resolve_absent_default_with_entries_fails_without_first_entry_fallback()
    {
        LauncherSettings settings = SettingsWith(string.Empty, Entry("primary"), Entry("secondary"));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, null, null, null, null);

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.AbsentDefaultProvider);
        await Assert.That(failed.Message).Contains("config set defaultProvider");
    }

    [Test]
    public async Task Resolve_dangling_default_pointer_fails_with_pointer_directive()
    {
        LauncherSettings settings = SettingsWith("ghost", Entry("primary"), Entry("secondary"));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, null, null, null, null);

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.DanglingDefaultProvider);
        await Assert.That(failed.Message).Contains("unknown provider name 'ghost'");
        await Assert.That(failed.Message).Contains("config set defaultProvider");
    }

    [Test]
    public async Task Resolve_dangling_default_pointer_may_hint_a_close_match()
    {
        // The dangling pointer names a near miss of a saved entry; the hint is
        // best-effort, non-contractual UX and never changes the failure kind.
        LauncherSettings settings = SettingsWith("praimary", Entry("primary"));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, null, null, null, null);

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.DanglingDefaultProvider);
        await Assert.That(failed.Message).Contains("'primary'");
    }

    [Test]
    public async Task Resolve_without_entries_and_without_pointer_returns_no_provider()
    {
        LauncherSettings settings = SettingsWith(string.Empty);

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, null, null, null, null);

        await Assert.That(result).IsTypeOf<ProviderResolutionResult.EmptySettings>();
    }

    [Test]
    public async Task Resolve_unknown_provider_name_fails()
    {
        LauncherSettings settings = SettingsWith("primary", Entry("primary"));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, "nope", null, null, null);

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.UnknownProviderName);
        await Assert.That(failed.Message).Contains("unknown provider name 'nope'");
    }

    [Test]
    public async Task Resolve_unknown_provider_name_may_hint_a_close_match_without_changing_the_outcome()
    {
        LauncherSettings settings = SettingsWith("production", Entry("production"));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, "prod", null, null, null);

        // The hint is best-effort, non-contractual UX; the outcome is the failure.
        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.UnknownProviderName);
        await Assert.That(failed.Message).Contains("unknown provider name 'prod'");
        await Assert.That(failed.Message).Contains("production");
    }

    [Test]
    public async Task Resolve_endpoint_without_protocol_fails()
    {
        LauncherSettings settings = SettingsWith("primary", Entry("primary"));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, null, "https://api.example.com/v1", null, null);

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.EndpointWithoutProtocol);
        await Assert.That(failed.Message).Contains("--endpoint requires --protocol");
    }

    [Test]
    public async Task Resolve_protocol_without_endpoint_fails()
    {
        LauncherSettings settings = SettingsWith("primary", Entry("primary"));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, null, null, "openai-chat", null);

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.ProtocolWithoutEndpoint);
        await Assert.That(failed.Message).Contains("--protocol requires --endpoint");
    }

    [Test]
    public async Task Resolve_invalid_endpoint_fails()
    {
        LauncherSettings settings = SettingsWith("primary", Entry("primary"));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, null, "not-a-url", "openai-chat", null);

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.InvalidEndpoint);
        await Assert.That(failed.Message).Contains("not-a-url");
    }

    [Test]
    public async Task Resolve_invalid_protocol_fails()
    {
        LauncherSettings settings = SettingsWith("primary", Entry("primary"));

        ProviderResolutionResult result = ProviderResolution.Resolve(
            settings,
            null,
            "https://api.example.com/v1",
            "smtp",
            null);

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.InvalidProtocol);
        await Assert.That(failed.Message).Contains("openai-chat, openai-responses, anthropic");
    }

    [Test]
    public async Task Resolve_raw_url_without_saved_entries_returns_the_ad_hoc_case()
    {
        LauncherSettings settings = SettingsWith(string.Empty);

        ProviderResolutionResult result = ProviderResolution.Resolve(
            settings,
            null,
            "https://raw.example/v1",
            "anthropic",
            "claude-sonnet-5");

        ProviderResolutionResult.Resolved resolved = (ProviderResolutionResult.Resolved)result;
        LaunchResolution.AdHocCase adHoc = (LaunchResolution.AdHocCase)resolved.Launch;
        await Assert.That(adHoc.BaseUri).IsEqualTo(new Uri("https://raw.example/v1"));
        await Assert.That(adHoc.Protocol).IsEqualTo(ProtocolKind.Anthropic);
        await Assert.That(adHoc.Model).IsEqualTo("claude-sonnet-5");
    }

    [Test]
    public async Task Ad_hoc_case_carries_no_provider_or_key_reference()
    {
        // The type system forbids a keyless launch from reaching
        // consumers that assume a stored provider exists.
        await Assert.That(typeof(LaunchResolution.AdHocCase).GetProperty("Provider")).IsNull();
        await Assert.That(typeof(LaunchResolution.AdHocCase).GetProperty("ApiKey")).IsNull();
        await Assert.That(typeof(LaunchResolution.ProviderCase).GetProperty("Provider")).IsNotNull();
    }

    [Test]
    public async Task Resolve_raw_url_layers_onto_the_resolved_entry_and_keeps_its_key()
    {
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry("primary", uri: "https://primary.example/v1", apiKey: "harness-shifter-key:primary"));

        ProviderResolutionResult result = ProviderResolution.Resolve(
            settings,
            null,
            "https://raw.example/v1",
            "openai-responses",
            null);

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.Provider.Name).IsEqualTo("primary");
        await Assert.That(providerCase.BaseUri).IsEqualTo(new Uri("https://raw.example/v1"));
        await Assert.That(providerCase.Protocol).IsEqualTo(ProtocolKind.OpenAiResponses);
        await Assert.That(providerCase.Provider.ApiKey).IsEqualTo("harness-shifter-key:primary");
    }

    [Test]
    public async Task Resolve_raw_url_still_reads_the_default_pointer_strictly()
    {
        // A fully explicit raw URL does not bypass a broken profile: the
        // unresolvable default pointer is still the code-8 failure class.
        LauncherSettings settings = SettingsWith("ghost", Entry("primary"));

        ProviderResolutionResult result = ProviderResolution.Resolve(
            settings,
            null,
            "https://raw.example/v1",
            "openai-chat",
            null);

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.DanglingDefaultProvider);
        await Assert.That(failed.Message).Contains("config set defaultProvider");
    }

    [Test]
    public async Task Resolve_model_entry_protocol_override_wins_over_provider_default()
    {
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry(
                "primary",
                protocol: ProtocolKind.OpenAiChat,
                defaultModel: "gpt-5",
                models: [Model("gpt-5", ProtocolKind.Anthropic)]));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, null, null, null, null);

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.Protocol).IsEqualTo(ProtocolKind.Anthropic);
        // The session-layered copy carries the effective protocol too: the
        // planner contract extracts (Protocol, BaseUri) from either case, and
        // pre-planner consumers read Provider.DefaultProtocol.
        await Assert.That(providerCase.Provider.DefaultProtocol).IsEqualTo(ProtocolKind.Anthropic);
        await Assert.That(providerCase.BaseUri).IsEqualTo(providerCase.Provider.BaseUri);
    }

    [Test]
    public async Task Resolve_model_entry_without_override_inherits_the_provider_default()
    {
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry(
                "primary",
                protocol: ProtocolKind.OpenAiResponses,
                defaultModel: "gpt-5",
                models: [Model("gpt-5")]));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, null, null, null, null);

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.Protocol).IsEqualTo(ProtocolKind.OpenAiResponses);
    }

    [Test]
    public async Task Resolve_model_flag_selects_the_listed_entry_and_its_override()
    {
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry(
                "primary",
                defaultModel: "gpt-4o",
                models: [Model("gpt-4o"), Model("gpt-5", ProtocolKind.Anthropic)]));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, null, null, null, "gpt-5");

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.Model).IsEqualTo("gpt-5");
        await Assert.That(providerCase.Protocol).IsEqualTo(ProtocolKind.Anthropic);
    }

    [Test]
    public async Task Resolve_qualified_reference_resolves_to_the_listed_entry_and_its_overrides()
    {
        // The re-run the ambiguity refusal recommends: the reference itself is
        // absent from the saved list, but its bare name is listed, so the
        // launch resolves to that entry and layers its endpoint and protocol
        // overrides over the provider defaults.
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry(
                "primary",
                uri: "https://api.example.com/v1",
                defaultModel: "gpt-4o",
                models:
                [
                    Model("gpt-4o"),
                    Model("gpt-5", ProtocolKind.Anthropic, new Uri("https://per-model.example/v1")),
                ]));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, "primary", null, null, "openai/gpt-5");

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.Model).IsEqualTo("openai/gpt-5");
        await Assert.That(providerCase.Protocol).IsEqualTo(ProtocolKind.Anthropic);
        await Assert.That(providerCase.BaseUri).IsEqualTo(new Uri("https://per-model.example/v1"));
    }

    [Test]
    public async Task Resolve_qualified_reference_matching_verbatim_still_wins_over_the_bare_name()
    {
        // A saved entry may itself carry a qualified name: the verbatim match
        // is the primary lookup, so such an entry keeps its own overrides.
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry(
                "primary",
                models:
                [
                    Model("gpt-5", ProtocolKind.OpenAiResponses),
                    Model("openai/gpt-5", ProtocolKind.Anthropic),
                ]));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, "primary", null, null, "openai/gpt-5");

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.Protocol).IsEqualTo(ProtocolKind.Anthropic);
    }

    [Test]
    public async Task Resolve_qualified_reference_resolves_to_a_slashed_model_entry_and_its_overrides()
    {
        // The ambiguity refusal recommends openrouter/vendor/model-x when
        // vendor/model-x is a catalog model ID. The saved entry is the
        // complete ID, so the rerun must resolve through the whole model
        // part after the provider prefix, not the segment after the last
        // slash (which would look for model-x and refuse).
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry(
                "primary",
                uri: "https://api.example.com/v1",
                defaultModel: "vendor/model-x",
                models:
                [
                    Model("vendor/model-x", ProtocolKind.Anthropic, new Uri("https://per-model.example/v1")),
                ]));

        ProviderResolutionResult result = ProviderResolution.Resolve(
            settings, "primary", null, null, "openrouter/vendor/model-x");

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.Model).IsEqualTo("openrouter/vendor/model-x");
        await Assert.That(providerCase.Protocol).IsEqualTo(ProtocolKind.Anthropic);
        await Assert.That(providerCase.BaseUri).IsEqualTo(new Uri("https://per-model.example/v1"));
    }

    [Test]
    public async Task Resolve_qualified_reference_selects_the_complete_model_id_not_the_last_segment()
    {
        // Both a model-x and a vendor/model-x entry exist: the reference
        // names the complete ID after the prefix, so vendor/model-x's
        // overrides win. Matching only the last segment would silently
        // select model-x's entry instead.
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry(
                "primary",
                defaultModel: "vendor/model-x",
                models:
                [
                    Model("model-x", ProtocolKind.OpenAiResponses),
                    Model("vendor/model-x", ProtocolKind.Anthropic),
                ]));

        ProviderResolutionResult result = ProviderResolution.Resolve(
            settings, "primary", null, null, "openrouter/vendor/model-x");

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.Model).IsEqualTo("openrouter/vendor/model-x");
        await Assert.That(providerCase.Protocol).IsEqualTo(ProtocolKind.Anthropic);
    }

    [Test]
    public async Task Resolve_qualified_reference_does_not_fall_back_to_the_last_segment()
    {
        // Only model-x is saved: the reference names vendor/model-x, which
        // the list does not hold, so it stays refused - the last-segment
        // fallback a last-slash split would take is the bug being pinned.
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry("primary", defaultModel: "model-x", models: [Model("model-x")]));

        ProviderResolutionResult result = ProviderResolution.Resolve(
            settings, "primary", null, null, "openrouter/vendor/model-x");

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.UnlistedModel);
        await Assert.That(failed.Message).Contains("'openrouter/vendor/model-x'");
    }

    [Test]
    public async Task Resolve_qualified_reference_with_an_unlisted_bare_name_is_still_refused()
    {
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry("primary", defaultModel: "gpt-5", models: [Model("gpt-5")]));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, "primary", null, null, "openai/gpt-4");

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.UnlistedModel);
        await Assert.That(failed.Message).Contains("'openai/gpt-4'");
    }

    [Test]
    public async Task Resolve_unlisted_model_is_refused_with_a_close_match_hint()
    {
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry("primary", defaultModel: "gpt-5", models: [Model("gpt-5")]));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, "primary", null, null, "gpt-4");

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.UnlistedModel);
        await Assert.That(failed.Message).Contains("'gpt-4'");
        // The best-effort hint surfaces the listed near miss (non-contractual
        // UX, asserted only where a close match deterministically exists).
        await Assert.That(failed.Message).Contains("'gpt-5'");
    }

    [Test]
    public async Task Resolve_default_model_missing_from_the_list_is_refused_like_any_unlisted_model()
    {
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry("primary", defaultModel: "gpt-4", models: [Model("gpt-5")]));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, "primary", null, null, null);

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.UnlistedModel);
        await Assert.That(failed.Message).Contains("'gpt-4'");
    }

    [Test]
    public async Task Resolve_empty_models_array_launches_any_model_on_the_default_protocol()
    {
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry("primary", protocol: ProtocolKind.OpenAiResponses, models: []));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, "primary", null, null, "any-model");

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.Model).IsEqualTo("any-model");
        await Assert.That(providerCase.Protocol).IsEqualTo(ProtocolKind.OpenAiResponses);
    }

    [Test]
    public async Task Resolve_non_empty_models_without_any_model_still_launches()
    {
        // Nothing is named, so nothing can be unlisted: the guard fires for a
        // named model absent from the list, never for an absent model.
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry("primary", models: [Model("gpt-5")]));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, "primary", null, null, null);

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.Model).IsNull();
        await Assert.That(providerCase.Protocol).IsEqualTo(ProtocolKind.OpenAiChat);
    }

    [Test]
    public async Task Resolve_flag_pair_skips_the_unlisted_model_guard()
    {
        // The flag pair replaces endpoint and protocol wholesale for
        // the session - stored bindings are ignored and the unlisted-model
        // guard does not apply to the overridden launch.
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry(
                "primary",
                defaultModel: "gpt-5",
                models: [Model("gpt-5", ProtocolKind.OpenAiResponses)]));

        ProviderResolutionResult result = ProviderResolution.Resolve(
            settings,
            "primary",
            "https://override.example/v1",
            "anthropic",
            "gpt-4");

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.Model).IsEqualTo("gpt-4");
        await Assert.That(providerCase.Protocol).IsEqualTo(ProtocolKind.Anthropic);
        await Assert.That(providerCase.BaseUri).IsEqualTo(new Uri("https://override.example/v1"));
    }

    [Test]
    public async Task ResolveEntry_skips_the_launch_only_unlisted_guard_for_management_paths()
    {
        // Management and read paths (config pointer writes, key lifecycle, the
        // wizard's prefill) resolve entries without the launch-time guard: a
        // broken DefaultModel must not block pointer writes, key lifecycle, or
        // removing the provider that carries it.
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry("primary", defaultModel: "gpt-4", models: [Model("gpt-5")]));

        ProviderResolutionResult management = ProviderResolution.ResolveEntry(settings, "primary");
        await Assert.That(CaseOf(management).Provider.Name).IsEqualTo("primary");

        ProviderResolutionResult launch = ProviderResolution.Resolve(settings, "primary", null, null, null);
        await Assert.That(launch).IsTypeOf<ProviderResolutionResult.Failed>();
    }

    [Test]
    public async Task Resolve_model_entry_endpoint_override_applies_to_the_session_without_a_flag_pair()
    {
        // The stored DefaultModel path: nothing is named on the command line,
        // and the same listed-entry lookup that layers the protocol override
        // layers the endpoint override over the provider's BaseUri.
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry(
                "primary",
                uri: "https://api.example.com/v1",
                defaultModel: "gpt-5",
                models: [Model("gpt-5", endpoint: new Uri("https://per-model.example/v1"))]));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, null, null, null, null);

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.BaseUri).IsEqualTo(new Uri("https://per-model.example/v1"));
        // The session-layered Provider copy carries the effective endpoint too.
        await Assert.That(providerCase.Provider.BaseUri).IsEqualTo(new Uri("https://per-model.example/v1"));
        await Assert.That(providerCase.BaseUri).IsEqualTo(providerCase.Provider.BaseUri);
    }

    [Test]
    public async Task Resolve_model_flag_applies_the_listed_entry_endpoint_else_the_provider_endpoint()
    {
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry(
                "primary",
                uri: "https://api.example.com/v1",
                defaultModel: "gpt-4o",
                models:
                [
                    Model("gpt-4o"),
                    Model("gpt-5", endpoint: new Uri("https://per-model.example/v1")),
                ]));

        ProviderResolutionResult overridden = ProviderResolution.Resolve(
            settings, "primary", null, null, "gpt-5");
        await Assert.That(CaseOf(overridden).BaseUri)
            .IsEqualTo(new Uri("https://per-model.example/v1"));

        ProviderResolutionResult inherited = ProviderResolution.Resolve(
            settings, "primary", null, null, "gpt-4o");
        await Assert.That(CaseOf(inherited).BaseUri)
            .IsEqualTo(new Uri("https://api.example.com/v1"));
    }

    [Test]
    public async Task Resolve_flag_pair_wins_wholesale_over_a_stored_endpoint_override()
    {
        // The flag pair is the session endpoint, so a stored per-model
        // endpoint is silently ignored when one is named - documented in the
        // README's launch section.
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry(
                "primary",
                uri: "https://api.example.com/v1",
                defaultModel: "gpt-5",
                models: [Model("gpt-5", endpoint: new Uri("https://per-model.example/v1"))]));

        ProviderResolutionResult result = ProviderResolution.Resolve(
            settings,
            "primary",
            "https://override.example/v1",
            "openai-chat",
            null);

        LaunchResolution.ProviderCase providerCase = CaseOf(result);
        await Assert.That(providerCase.BaseUri).IsEqualTo(new Uri("https://override.example/v1"));
        await Assert.That(providerCase.Provider.BaseUri).IsEqualTo(new Uri("https://override.example/v1"));
    }

    [Test]
    [Arguments("OPENAI-CHAT", ProtocolKind.OpenAiChat)]
    [Arguments("OpenAi-Responses", ProtocolKind.OpenAiResponses)]
    [Arguments("ANTHROPIC", ProtocolKind.Anthropic)]
    public async Task TryParseProtocol_accepts_any_casing(string input, ProtocolKind expected)
    {
        await Assert.That(ProviderResolution.TryParseProtocol(input)).IsEqualTo(expected);
        await Assert.That(ProviderResolution.IsValidProtocol(input)).IsTrue();
    }

    [Test]
    public async Task ProtocolName_stays_canonical_for_mixed_case_input()
    {
        ProtocolKind parsed = ProviderResolution.TryParseProtocol("OpenAI-RESPONSES")!.Value;

        await Assert.That(ProviderResolution.ProtocolName(parsed)).IsEqualTo("openai-responses");
    }

    [Test]
    public async Task Resolve_refuses_an_unsafe_stored_endpoint_even_when_the_model_guard_is_waived()
    {
        // Claude Code's model IDs are never in a curated list, so `LaunchFlow`
        // re-resolves with the unlisted-model guard off. Waiving that guard
        // must not waive the stored-endpoint gate. This path still reaches the
        // spawned process's environment.
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry(
                "primary",
                uri: "https://user:pass@169.254.169.254/v1",
                protocol: ProtocolKind.Anthropic,
                models: [Model("listed")]));

        ProviderResolutionResult result = ProviderResolution.Resolve(
            settings, "primary", null, null, "unlisted", applyUnlistedModelGuard: false);

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.InvalidEndpoint);
    }

    [Test]
    public async Task Resolve_refuses_an_over_length_stored_endpoint()
    {
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry("primary", uri: "https://api.example.com/" + new string('a', EndpointValidator.MaxLength)));

        ProviderResolutionResult result = ProviderResolution.Resolve(settings, "primary", null, null, null);

        ProviderResolutionResult.Failed failed = (ProviderResolutionResult.Failed)result;
        await Assert.That(failed.Failure).IsEqualTo(ProviderResolutionFailure.InvalidEndpoint);
    }

    [Test]
    public async Task Resolve_accepts_a_local_http_stored_endpoint_when_the_model_guard_is_waived()
    {
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry(
                "primary",
                uri: "http://192.168.1.10:11434/v1",
                protocol: ProtocolKind.Anthropic,
                models: [Model("listed")]));

        ProviderResolutionResult result = ProviderResolution.Resolve(
            settings, "primary", null, null, "unlisted", applyUnlistedModelGuard: false);

        await Assert.That(CaseOf(result).BaseUri).IsEqualTo(new Uri("http://192.168.1.10:11434/v1"));
    }

    [Test]
    public async Task ResolveEntry_skips_the_stored_endpoint_gate_for_management_paths()
    {
        // A saved entry with a URL that launch refuses must still be removable,
        // re-keyable, and repairable through config set defaultProvider.
        LauncherSettings settings = SettingsWith(
            "primary",
            Entry("primary", uri: "https://user:pass@api.example.com/v1"));

        ProviderResolutionResult management = ProviderResolution.ResolveEntry(settings, "primary");
        await Assert.That(CaseOf(management).Provider.Name).IsEqualTo("primary");

        ProviderResolutionResult launch = ProviderResolution.Resolve(settings, "primary", null, null, null);
        await Assert.That(((ProviderResolutionResult.Failed)launch).Failure)
            .IsEqualTo(ProviderResolutionFailure.InvalidEndpoint);
    }
}
