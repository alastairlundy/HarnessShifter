using System.Text.Json;
using HarnessShifter.Cli.Tests.Fakes;
using HarnessShifter.Core.Adapters;
using HarnessShifter.Core.Adapters.Abstractions;
using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Launch;
using HarnessShifter.Core.Providers.Abstractions;

namespace HarnessShifter.Cli.Tests.Adapters;

public class OpenCodeAdapterTests
{
    private static ResolvedLaunch CreateRequest(
        ProtocolKind protocol = ProtocolKind.OpenAiChat,
        string? model = "gpt-4",
        string? apiKey = "sk-test",
        bool adHoc = false,
        IProtocolEmissionPlanner? planner = null,
        string baseUriText = "https://api.example.com/v1",
        string? reasoningLevel = null)
    {
        Uri baseUri = new(baseUriText);
        Provider provider = new()
        {
            Name = "test",
            BaseUri = baseUri,
            DefaultProtocol = protocol,
            ApiKey = apiKey
        };

        // The provider case carries the stored entry; the ad-hoc case is the
        // keyless raw-URL arm of the family. The launch-scoped key goes on the
        // payload either way - a wizard session key can credential an
        // ad-hoc launch.
        LaunchResolution launch = adHoc
            ? new LaunchResolution.AdHocCase(baseUri, protocol, model)
            : new LaunchResolution.ProviderCase(provider, model, protocol);

        return new ResolvedLaunch(
            launch,
            apiKey,
            Path.GetTempPath(),
            planner ?? new ProtocolEmissionPlanner(),
            reasoningLevel);
    }

    [Test]
    public async Task Metadata_declares_cli_kind()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        await Assert.That(adapter.Metadata.Kind).IsEqualTo(HarnessKind.Cli);
    }

    [Test]
    public async Task Metadata_requires_model()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        await Assert.That(adapter.Metadata.RequiresModel).IsTrue();
    }

    [Test]
    public async Task Metadata_has_install_hint()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        await Assert.That(adapter.Metadata.InstallHint).IsNotEmpty();
    }

    [Test]
    public async Task Metadata_has_detection_command()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        await Assert.That(adapter.Metadata.DetectionCommand).IsNotNull();
    }

    [Test]
    public async Task Metadata_has_config_file_candidates()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        await Assert.That(adapter.Metadata.ConfigFileCandidates).IsNotEmpty();
    }

    [Test]
    public async Task Metadata_declares_supported_protocols()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();

        await Assert.That(adapter.Metadata.SupportedProtocols).IsEquivalentTo(
        [
            ProtocolKind.OpenAiChat,
                ProtocolKind.OpenAiResponses,
                ProtocolKind.Anthropic
        ]);
    }

    [Test]
    public async Task IsAvailable_returns_found_when_on_path()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter((_, _) => Task.FromResult(AvailabilityResult.Found));
        await Assert.That(await adapter.IsAvailableAsync().ConfigureAwait(true)).IsEqualTo(AvailabilityResult.Found);
    }

    [Test]
    public async Task IsAvailable_returns_absent_when_not_on_path()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter((_, _) => Task.FromResult(AvailabilityResult.Absent));
        await Assert.That(await adapter.IsAvailableAsync().ConfigureAwait(true)).IsEqualTo(AvailabilityResult.Absent);
    }

    [Test]
    public async Task PlanLaunch_openai_sets_env_vars()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest();

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(plan.ConfigurationActions).IsEmpty();
        await Assert.That(plan.Process.TargetFilePath).IsEqualTo("opencode");
        await Assert.That(plan.Process.EnvironmentVariables).ContainsKey("OPENAI_BASE_URL");
        await Assert.That(plan.Process.EnvironmentVariables["OPENAI_BASE_URL"]).IsEqualTo("https://api.example.com/v1");
        await Assert.That(plan.Process.EnvironmentVariables).ContainsKey("OPENAI_API_KEY");
    }

    [Test]
    public async Task PlanLaunch_responses_drops_a_trailing_responses_segment()
    {
        // The AI SDK behind opencode posts Responses-API requests to
        // {baseURL}/responses itself, so an endpoint that already ends in
        // the segment would be doubled. The trimmed value reaches both
        // channels the base URL goes into: the env var and the inline config.
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(
            ProtocolKind.OpenAiResponses,
            baseUriText: "https://api.example.com/v1/responses");

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(plan.Process.EnvironmentVariables["OPENAI_BASE_URL"])
            .IsEqualTo("https://api.example.com/v1");
        string? config = plan.Process.EnvironmentVariables["OPENCODE_CONFIG_CONTENT"];
        await Assert.That(config).Contains("\"baseURL\":\"https://api.example.com/v1\"");
    }

    [Test]
    public async Task PlanLaunch_chat_keeps_a_responses_suffixed_endpoint()
    {
        // The segment drop is the openai-responses launch path's concern:
        // a chat launch keeps the endpoint exactly as configured.
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(baseUriText: "https://api.example.com/v1/responses");

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(plan.Process.EnvironmentVariables["OPENAI_BASE_URL"])
            .IsEqualTo("https://api.example.com/v1/responses");
    }

    [Test]
    public async Task PlanLaunch_chat_registers_the_openai_compatible_chat_runtime()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(model: "mimo-v2.6-flash");

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        string? config = plan.Process.EnvironmentVariables["OPENCODE_CONFIG_CONTENT"];
        // opencode's built-in `openai` provider speaks Responses, so a chat
        // launch must pin the compatible runtime or it posts to /responses.
        await Assert.That(config).Contains("\"model\":\"openai-compatible/mimo-v2.6-flash\"");
        await Assert.That(config).Contains("\"package\":\"@opencode/ai/providers/openai-compatible\"");
        await Assert.That(config).DoesNotContain("@opencode/ai/providers/openai/responses");
    }

    [Test]
    public async Task PlanLaunch_responses_registers_the_responses_runtime()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(
            ProtocolKind.OpenAiResponses,
            baseUriText: "https://api.example.com/v1/responses");

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        string? config = plan.Process.EnvironmentVariables["OPENCODE_CONFIG_CONTENT"];
        await Assert.That(config).Contains("\"model\":\"openai/gpt-4\"");
        await Assert.That(config).Contains("\"package\":\"@opencode/ai/providers/openai/responses\"");
        await Assert.That(config).DoesNotContain("openai-compatible");
        await Assert.That(config).Contains("\"baseURL\":\"https://api.example.com/v1\"");
    }

    [Test]
    public async Task PlanLaunch_emits_the_v2_providers_shape()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest();

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        string? config = plan.Process.EnvironmentVariables["OPENCODE_CONFIG_CONTENT"];
        await Assert.That(config).Contains("\"providers\":{");
        await Assert.That(config).Contains("\"settings\":{\"baseURL\":");
        await Assert.That(config).DoesNotContain("\"provider\":{");
        await Assert.That(config).DoesNotContain("\"options\":{");
    }

    [Test]
    public async Task PlanLaunch_anthropic_registers_the_messages_runtime()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(ProtocolKind.Anthropic);

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        string? config = plan.Process.EnvironmentVariables["OPENCODE_CONFIG_CONTENT"];
        await Assert.That(config).Contains("\"model\":\"anthropic/gpt-4\"");
        await Assert.That(config).Contains("\"package\":\"@opencode/ai/providers/anthropic\"");
        await Assert.That(config).Contains("\"apiKey\":\"{env:ANTHROPIC_API_KEY}\"");
    }

    [Test]
    [Arguments("https://opencode.ai/inference/go/")]
    [Arguments("https://opencode.ai/inference/go")]
    public async Task PlanLaunch_anthropic_expands_the_opencode_go_service_root(string endpoint)
    {
        // OpenCode's anthropic runtime appends /messages to baseURL, so the
        // Go service root has to become /anthropic/v1 or every request 404s.
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(ProtocolKind.Anthropic, baseUriText: endpoint);

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        const string expected = "https://opencode.ai/inference/go/anthropic/v1";
        await Assert.That(plan.Process.EnvironmentVariables["ANTHROPIC_BASE_URL"])
            .IsEqualTo(expected);
        string? config = plan.Process.EnvironmentVariables["OPENCODE_CONFIG_CONTENT"];
        await Assert.That(config).Contains("\"baseURL\":\"" + expected + "\"");
    }

    [Test]
    [Arguments(ProtocolKind.OpenAiChat)]
    [Arguments(ProtocolKind.OpenAiResponses)]
    public async Task PlanLaunch_expands_the_opencode_go_service_root_for_openai_protocols(
        ProtocolKind protocol)
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(protocol, baseUriText: "https://opencode.ai/inference/go/");

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(plan.Process.EnvironmentVariables["OPENAI_BASE_URL"])
            .IsEqualTo("https://opencode.ai/inference/go/openai/v1");
    }

    [Test]
    public async Task PlanLaunch_anthropic_drops_a_trailing_messages_segment()
    {
        // The runtime appends /messages itself; a supplied tail would double.
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(
            ProtocolKind.Anthropic, baseUriText: "https://api.example.com/v1/messages");

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(plan.Process.EnvironmentVariables["ANTHROPIC_BASE_URL"])
            .IsEqualTo("https://api.example.com/v1");
    }

    [Test]
    public async Task PlanLaunch_anthropic_leaves_a_versioned_gateway_base_untouched()
    {
        // A trailing /v1 is valid here, unlike Claude Code's base convention.
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(
            ProtocolKind.Anthropic, baseUriText: "https://api.anthropic.com/v1");

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(plan.Process.EnvironmentVariables["ANTHROPIC_BASE_URL"])
            .IsEqualTo("https://api.anthropic.com/v1");
    }

    [Test]
    public async Task PlanLaunch_inline_config_is_valid_json()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest();

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        string? config = plan.Process.EnvironmentVariables["OPENCODE_CONFIG_CONTENT"];
        using JsonDocument document = JsonDocument.Parse(config!);
        await Assert.That(document.RootElement.GetProperty("model").GetString())
            .IsEqualTo("openai-compatible/gpt-4");
        await Assert.That(document.RootElement.GetProperty("providers")
                .GetProperty("openai-compatible").GetProperty("package").GetString())
            .IsEqualTo("@opencode/ai/providers/openai-compatible");
    }

    [Test]
    public async Task PlanLaunch_anthropic_sets_env_vars()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(ProtocolKind.Anthropic);

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(plan.Process.EnvironmentVariables).ContainsKey("ANTHROPIC_BASE_URL");
        await Assert.That(plan.Process.EnvironmentVariables).ContainsKey("ANTHROPIC_API_KEY");
        await Assert.That(plan.Process.EnvironmentVariables).DoesNotContainKey("OPENAI_BASE_URL");
    }

    [Test]
    public async Task PlanLaunch_with_model_sets_inline_config_env_var()
    {
        // opencode v2 rejects a top-level --model flag, so the model goes on
        // OPENCODE_CONFIG_CONTENT and the plan stays flag-free.
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(model: "claude-sonnet-5");

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(plan.Process.Arguments).IsEqualTo("");
        string? config = plan.Process.EnvironmentVariables["OPENCODE_CONFIG_CONTENT"];
        await Assert.That(config).Contains("\"model\":\"openai-compatible/claude-sonnet-5\"");
        // The endpoint override and the model registration land in the
        // provider entry; the key is referenced through the env, never inlined.
        await Assert.That(config).Contains("\"baseURL\":\"https://api.example.com/v1\"");
        await Assert.That(config).Contains("\"claude-sonnet-5\":{\"name\":\"claude-sonnet-5\"}");
        await Assert.That(config).Contains("\"apiKey\":\"{env:OPENAI_API_KEY}\"");
        await Assert.That(config).DoesNotContain("sk-test");
    }

    [Test]
    public async Task PlanLaunch_anthropic_model_uses_anthropic_provider()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(ProtocolKind.Anthropic, model: "claude-sonnet-5");

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        string? config = plan.Process.EnvironmentVariables["OPENCODE_CONFIG_CONTENT"];
        await Assert.That(config).Contains("\"model\":\"anthropic/claude-sonnet-5\"");
        await Assert.That(config).Contains("\"apiKey\":\"{env:ANTHROPIC_API_KEY}\"");
        await Assert.That(config).DoesNotContain("openai/claude-sonnet-5");
    }

    [Test]
    public async Task PlanLaunch_without_model_omits_config_env_var()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(model: null);

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(plan.Process.EnvironmentVariables).DoesNotContainKey("OPENCODE_CONFIG_CONTENT");
    }

    [Test]
    public async Task PlanLaunch_no_api_key_omits_env_var()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(apiKey: null);

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(plan.Process.EnvironmentVariables).DoesNotContainKey("OPENAI_API_KEY");
    }

    [Test]
    public async Task PlanLaunch_consumes_the_planners_emission_for_the_resolved_case()
    {
        // A sentinel emission proves the adapter merges whatever the
        // planner returns: it computes no protocol and hardcodes no
        // variable names of its own.
        FakeProtocolEmissionPlanner planner = new()
        {
            CannedEmission = new ProtocolEmission
            {
                Protocol = ProtocolKind.OpenAiChat,
                BaseUrlVariable = "CANNED_BASE_URL",
                BaseUrlValue = "https://canned.example/v1",
                ExtraVariables = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["CANNED_API_KEY"] = string.Empty,
                },
            },
        };
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(planner: planner, apiKey: "sk-canned");

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(plan.Process.EnvironmentVariables["CANNED_BASE_URL"])
            .IsEqualTo("https://canned.example/v1");
        // The protocol's key slot is filled from the launch-scoped secret.
        await Assert.That(plan.Process.EnvironmentVariables["CANNED_API_KEY"])
            .IsEqualTo("sk-canned");
        // No hardcoded canonical spelling sneaks in beside the planner's.
        await Assert.That(plan.Process.EnvironmentVariables).DoesNotContainKey("OPENAI_BASE_URL");
        // The plan was made from the resolved case's own values.
        await Assert.That(planner.PlannedCalls.Count).IsEqualTo(1);
        await Assert.That(planner.PlannedCalls[0].Protocol).IsEqualTo(ProtocolKind.OpenAiChat);
        await Assert.That(planner.PlannedCalls[0].BaseUri)
            .IsEqualTo(new Uri("https://api.example.com/v1"));
    }

    [Test]
    public async Task PlanLaunch_from_the_ad_hoc_case_plans_the_ad_hoc_values()
    {
        // The family's other arm: a raw-URL launch reaches the same planner
        // call with its own protocol and base URL, and the session
        // key still credentials it.
        FakeProtocolEmissionPlanner planner = new();
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(
            protocol: ProtocolKind.Anthropic,
            model: null,
            apiKey: "sk-wizard",
            adHoc: true,
            planner: planner);

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(planner.PlannedCalls.Count).IsEqualTo(1);
        await Assert.That(planner.PlannedCalls[0].Protocol).IsEqualTo(ProtocolKind.Anthropic);
        await Assert.That(planner.PlannedCalls[0].BaseUri)
            .IsEqualTo(new Uri("https://api.example.com/v1"));
        // The real mapping, reached through the interface.
        await Assert.That(plan.Process.EnvironmentVariables).ContainsKey("ANTHROPIC_BASE_URL");
        await Assert.That(plan.Process.EnvironmentVariables["ANTHROPIC_API_KEY"])
            .IsEqualTo("sk-wizard");
        await Assert.That(plan.Process.EnvironmentVariables).DoesNotContainKey("OPENAI_BASE_URL");
    }

    [Test]
    [Arguments(ProtocolKind.OpenAiChat, "OPENAI_BASE_URL")]
    [Arguments(ProtocolKind.Anthropic, "ANTHROPIC_BASE_URL")]
    public async Task PlanLaunch_emits_exactly_one_base_url_variable_from_the_planned_protocol(
        ProtocolKind protocol, string expectedVariable)
    {
        // Exactly one base-url variable per launch - never both protocol
        // spellings beside each other, and never the other protocol's key
        // variable either.
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(protocol: protocol);

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        string[] baseUrlVariables =
        [
            .. plan.Process.EnvironmentVariables.Keys.Where(
                key => key.EndsWith("_BASE_URL", StringComparison.Ordinal)),
        ];
        await Assert.That(baseUrlVariables).IsEquivalentTo([expectedVariable]);
        await Assert.That(plan.Process.EnvironmentVariables).ContainsKey(expectedVariable);

        string unrelatedKeyVariable = protocol == ProtocolKind.OpenAiChat
            ? "ANTHROPIC_API_KEY"
            : "OPENAI_API_KEY";
        await Assert.That(plan.Process.EnvironmentVariables)
            .DoesNotContainKey(unrelatedKeyVariable);
    }

    [Test]
    public async Task PlanNonInteractive_runs_the_run_subcommand_with_the_prompt_on_argv()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest();

        LaunchPlan plan = await adapter.PlanNonInteractiveAsync(request, "fix the failing test").ConfigureAwait(true);

        // `opencode run [message...]` is the harness's one-shot subcommand.
        await Assert.That(plan.Process.ArgumentList)
            .IsEquivalentTo(["run", "--standalone", "fix the failing test"]);
        // One-shot changes argv only: the inline-config env var that carries
        // provider and model plans exactly as the interactive launch does.
        await Assert.That(plan.Process.EnvironmentVariables)
            .ContainsKey("OPENCODE_CONFIG_CONTENT");
    }

    [Test]
    public async Task PlanNonInteractive_appends_the_variant_to_the_run_command()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(reasoningLevel: "high");

        LaunchPlan plan = await adapter.PlanNonInteractiveAsync(request, "fix the failing test").ConfigureAwait(true);

        // --variant is a run-command flag: the model selector's fused
        // model#variant spelling stays unused.
        await Assert.That(plan.Process.ArgumentList).IsEquivalentTo(
            ["run", "--standalone", "fix the failing test", "--variant", "high"]);
        string? config = plan.Process.EnvironmentVariables["OPENCODE_CONFIG_CONTENT"];
        await Assert.That(config).Contains("\"model\":\"openai-compatible/gpt-4\"");
        await Assert.That(config).DoesNotContain("gpt-4#high");
    }

    [Test]
    public async Task PlanLaunch_ignores_a_reasoning_level_in_the_interactive_plan()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest(reasoningLevel: "high");

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        // The root/TUI command has no slot for the variant; a carried
        // level must not appear on its argv or in its model config.
        await Assert.That(plan.Process.ArgumentList).IsEquivalentTo(["--standalone"]);
        await Assert.That(plan.Process.Arguments).IsEqualTo(string.Empty);
        string? config = plan.Process.EnvironmentVariables["OPENCODE_CONFIG_CONTENT"];
        await Assert.That(config).DoesNotContain("#high");
    }

    [Test]
    public async Task Plans_without_a_reasoning_level_leave_arguments_unchanged()
    {
        OpenCodeAdapter adapter = new OpenCodeAdapter();
        ResolvedLaunch request = CreateRequest();

        LaunchPlan interactive = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);
        LaunchPlan print = await adapter.PlanNonInteractiveAsync(request, "fix the failing test").ConfigureAwait(true);

        await Assert.That(interactive.Process.ArgumentList).IsEquivalentTo(["--standalone"]);
        await Assert.That(print.Process.ArgumentList)
            .IsEquivalentTo(["run", "--standalone", "fix the failing test"]);
    }
}
