using System.Text.Json;
using HarnessShifter.Cli.Tests.Fakes;
using HarnessShifter.Core.Adapters;
using HarnessShifter.Core.Adapters.Abstractions;
using HarnessShifter.Core.Configuration;
using HarnessShifter.Core.Launch;
using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Providers.Abstractions;

namespace HarnessShifter.Cli.Tests.Adapters;

public class JunieAdapterTests
{
    private static readonly string DefaultProfilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".junie",
        "models",
        "harness-shifter.json");

    private static readonly string[] ForbiddenProfileFields =
    [
        "defaultEffort",
        "primaryModel",
        "fasterModel",
        "providerName",
        "extraHeaders",
    ];

    private static readonly string[] ForbiddenFlags =
    [
        "-p",
        "--project",
        "--trust-project",
        "--output-format",
        "--json-output-file",
        "--input-format",
        "--share-anonymous-statistics",
        "--disable-plan-mode",
        "--brave",
        "--allowed-tools",
        "--max-steps",
    ];

    private static JunieAdapter CreateAdapter(string? junieHome = null, bool available = true)
    {
        return new JunieAdapter(
            (_, _) => Task.FromResult(
                available ? AvailabilityResult.Found : AvailabilityResult.Absent),
            name => string.Equals(name, "JUNIE_HOME", StringComparison.Ordinal) ? junieHome : null);
    }

    private static ResolvedLaunch CreateRequest(
        ProtocolKind protocol = ProtocolKind.OpenAiChat,
        string? model = "gpt-5",
        string? apiKey = "sk-test",
        string baseUri = "https://api.example.com/v1",
        bool adHoc = false,
        IProtocolEmissionPlanner? planner = null,
        string? reasoningLevel = null,
        IReadOnlyList<string>? effortValues = null,
        string? workingDirectory = null)
    {
        Uri baseAddress = new(baseUri);
        Provider provider = new()
        {
            Name = "test",
            BaseUri = baseAddress,
            DefaultProtocol = protocol,
            ApiKey = apiKey
        };

        LaunchResolution launch = adHoc
            ? new LaunchResolution.AdHocCase(baseAddress, protocol, model)
            : new LaunchResolution.ProviderCase(provider, model, protocol);

        return new ResolvedLaunch(
            launch,
            apiKey,
            workingDirectory ?? Path.GetTempPath(),
            planner ?? new ProtocolEmissionPlanner(),
            reasoningLevel,
            effortValues);
    }

    private static string ProfilePathFor(string junieHome) =>
        Path.GetFullPath(Path.Combine(junieHome, "models", "harness-shifter.json"));

    private static string ProfileDirectoryFor(string junieHome) =>
        Path.GetDirectoryName(ProfilePathFor(junieHome))!;

    private static string ProfileContent(LaunchPlan plan)
    {
        ConfigFileWriteAction write = plan.ConfigurationActions
            .OfType<ConfigFileWriteAction>()
            .Single();
        return write.Content;
    }

    private static string[] PropertyNames(JsonElement root) =>
        [.. root.EnumerateObject().Select(property => property.Name)];

    [Test]
    public async Task Metadata_declares_name_command_alias_kind_and_model_requirement()
    {
        JunieAdapter adapter = CreateAdapter();

        await Assert.That(adapter.Metadata.Name).IsEqualTo("JetBrains Junie CLI");
        await Assert.That(adapter.Metadata.CommandName).IsEqualTo("junie");
        await Assert.That(adapter.Metadata.Aliases).IsEquivalentTo(["junie-cli"]);
        await Assert.That(adapter.Metadata.Kind).IsEqualTo(HarnessKind.Cli);
        await Assert.That(adapter.Metadata.RequiresModel).IsTrue();
    }

    [Test]
    public async Task Metadata_declares_install_hint_detection_command_and_protocols()
    {
        JunieAdapter adapter = CreateAdapter();

        await Assert.That(adapter.Metadata.InstallHint).IsEqualTo(
            "Install via: curl -fsSL https://junie.jetbrains.com/install.sh | bash (macOS/Linux) "
            + "or powershell -NoProfile -Command \"iex (irm 'https://junie.jetbrains.com/install.ps1')\" (Windows)");
        await Assert.That(adapter.Metadata.DetectionCommand).IsEqualTo("junie --version");
        await Assert.That(adapter.Metadata.SupportedProtocols).IsEquivalentTo(
        [
            ProtocolKind.OpenAiChat,
            ProtocolKind.OpenAiResponses,
            ProtocolKind.Anthropic,
        ]);
    }

    [Test]
    public async Task Metadata_declares_no_gui_members_and_no_own_catalog()
    {
        JunieAdapter adapter = CreateAdapter();

        await Assert.That(adapter.Metadata.SupportedSurfaces).IsEmpty();
        await Assert.That(adapter.Metadata.InstanceProcessNames).IsEmpty();
        await Assert.That(adapter.Metadata.ResolvesModelsInOwnCatalog).IsFalse();
    }

    [Test]
    public async Task Metadata_config_candidate_defaults_to_user_junie_profile()
    {
        JunieAdapter adapter = CreateAdapter(junieHome: null);

        await Assert.That(adapter.Metadata.ConfigFileCandidates)
            .IsEquivalentTo([DefaultProfilePath]);
    }

    [Test]
    public async Task Metadata_config_candidate_honors_JUNIE_HOME()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);

        await Assert.That(adapter.Metadata.ConfigFileCandidates)
            .IsEquivalentTo([ProfilePathFor(junieHome)]);
    }

    [Test]
    public async Task IsAvailable_returns_found_and_probes_junie_on_path()
    {
        string? probedCommand = null;
        JunieAdapter adapter = new(
            (command, _) =>
            {
                probedCommand = command;
                return Task.FromResult(AvailabilityResult.Found);
            },
            _ => null);

        AvailabilityResult result = await adapter.IsAvailableAsync().ConfigureAwait(true);

        await Assert.That(result).IsEqualTo(AvailabilityResult.Found);
        await Assert.That(probedCommand).IsEqualTo("junie");
    }

    [Test]
    public async Task IsAvailable_returns_absent_when_probe_finds_nothing()
    {
        JunieAdapter adapter = CreateAdapter(available: false);

        AvailabilityResult result = await adapter.IsAvailableAsync().ConfigureAwait(true);

        await Assert.That(result).IsEqualTo(AvailabilityResult.Absent);
    }

    [Test]
    public async Task IsAvailable_passes_through_unknown_with_its_cause()
    {
        JunieAdapter adapter = new(
            (_, _) => Task.FromResult(AvailabilityResult.Unknown("probe failed")),
            _ => null);

        AvailabilityResult result = await adapter.IsAvailableAsync().ConfigureAwait(true);

        await Assert.That(result.Status).IsEqualTo(AvailabilityStatus.Unknown);
        await Assert.That(result.Cause).IsEqualTo("probe failed");
    }

    [Test]
    public async Task DetectOnPath_reports_found_when_the_probe_finds_the_command()
    {
        string command = OperatingSystem.IsWindows() ? "cmd" : "sh";

        AvailabilityResult result = await JunieAdapter.DetectOnPath(command, CancellationToken.None)
            .ConfigureAwait(true);

        await Assert.That(result).IsEqualTo(AvailabilityResult.Found);
    }

    [Test]
    public async Task DetectOnPath_reports_absent_when_probe_finds_nothing()
    {
        AvailabilityResult result = await JunieAdapter.DetectOnPath(
            "harness-shifter-definitely-not-a-command", CancellationToken.None).ConfigureAwait(true);

        await Assert.That(result).IsEqualTo(AvailabilityResult.Absent);
    }

    [Test]
    public async Task DetectOnPath_reports_unknown_when_the_probe_cannot_run()
    {
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        AvailabilityResult result = await JunieAdapter.DetectOnPath("cmd", cancellation.Token)
            .ConfigureAwait(true);

        await Assert.That(result.Status).IsEqualTo(AvailabilityStatus.Unknown);
        await Assert.That(result.Cause).IsNotNull();
    }

    [Test]
    public async Task ResolveProfilePath_uses_JUNIE_HOME_when_non_blank()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), "custom-junie");

        string path = JunieAdapter.ResolveProfilePath(
            name => string.Equals(name, "JUNIE_HOME", StringComparison.Ordinal) ? junieHome : null);

        await Assert.That(path).IsEqualTo(Path.Combine(junieHome, "models", "harness-shifter.json"));
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("   ")]
    public async Task ResolveProfilePath_treats_blank_JUNIE_HOME_as_unset(string? junieHome)
    {
        string path = JunieAdapter.ResolveProfilePath(
            name => string.Equals(name, "JUNIE_HOME", StringComparison.Ordinal) ? junieHome : null);

        await Assert.That(path).IsEqualTo(DefaultProfilePath);
    }

    [Test]
    [Arguments("https://api.example.com/v1/", "https://api.example.com/v1")]
    [Arguments("https://api.example.com/v1/chat/completions", "https://api.example.com/v1")]
    [Arguments("https://api.example.com/v1/messages", "https://api.example.com/v1")]
    [Arguments("https://api.example.com/messages", "https://api.example.com")]
    [Arguments("https://api.example.com/v1?api-version=1", "https://api.example.com/v1?api-version=1")]
    public async Task NormalizeBaseUrl_removes_trailing_slash_and_one_wire_segment(
        string baseUri, string expected)
    {
        string result = JunieAdapter.NormalizeBaseUrl(new Uri(baseUri));

        await Assert.That(result).IsEqualTo(expected);
    }

    [Test]
    [Arguments("https://api.example.com/v1", ProtocolKind.OpenAiChat, "https://api.example.com/v1/chat/completions")]
    [Arguments("https://api.example.com/v1/", ProtocolKind.OpenAiChat, "https://api.example.com/v1/chat/completions")]
    [Arguments("https://api.example.com/v1/chat/completions", ProtocolKind.OpenAiChat, "https://api.example.com/v1/chat/completions")]
    [Arguments("https://api.example.com/v1", ProtocolKind.OpenAiResponses, "https://api.example.com/v1/responses")]
    [Arguments("https://api.example.com/v1/responses", ProtocolKind.OpenAiResponses, "https://api.example.com/v1/responses")]
    [Arguments("https://api.example.com/v1", ProtocolKind.Anthropic, "https://api.example.com/v1/messages")]
    [Arguments("https://api.example.com/v1/", ProtocolKind.Anthropic, "https://api.example.com/v1/messages")]
    [Arguments("https://api.example.com", ProtocolKind.Anthropic, "https://api.example.com/v1/messages")]
    [Arguments("https://v1", ProtocolKind.Anthropic, "https://v1/v1/messages")]
    [Arguments("https://api.example.com/v1/messages", ProtocolKind.Anthropic, "https://api.example.com/v1/messages")]
    [Arguments("https://api.example.com/messages", ProtocolKind.Anthropic, "https://api.example.com/v1/messages")]
    [Arguments("https://api.example.com/V1", ProtocolKind.Anthropic, "https://api.example.com/V1/messages")]
    public async Task NormalizeEndpoint_appends_the_protocol_path(
        string baseUri, ProtocolKind protocol, string expected)
    {
        string result = JunieAdapter.NormalizeEndpoint(new Uri(baseUri), protocol);

        await Assert.That(result).IsEqualTo(expected);
    }

    [Test]
    [Arguments("https://api.example.com/v1?api-version=1", ProtocolKind.OpenAiChat, "https://api.example.com/v1/chat/completions?api-version=1")]
    [Arguments("https://api.example.com/v1/chat/completions?api-version=1", ProtocolKind.OpenAiChat, "https://api.example.com/v1/chat/completions?api-version=1")]
    [Arguments("https://api.example.com/v1?x=1#section", ProtocolKind.OpenAiResponses, "https://api.example.com/v1/responses?x=1#section")]
    [Arguments("https://api.example.com/v1#section", ProtocolKind.Anthropic, "https://api.example.com/v1/messages#section")]
    [Arguments("https://api.example.com?x=1", ProtocolKind.Anthropic, "https://api.example.com/v1/messages?x=1")]
    public async Task NormalizeEndpoint_preserves_query_and_fragment_text(
        string baseUri, ProtocolKind protocol, string expected)
    {
        string result = JunieAdapter.NormalizeEndpoint(new Uri(baseUri), protocol);

        await Assert.That(result).IsEqualTo(expected);
    }

    [Test]
    public async Task NormalizeEndpoint_rejects_unknown_protocol()
    {
        ArgumentOutOfRangeException? caught = null;
        try
        {
            JunieAdapter.NormalizeEndpoint(new Uri("https://api.example.com/v1"), (ProtocolKind)999);
        }
        catch (ArgumentOutOfRangeException exception)
        {
            caught = exception;
        }

        await Assert.That(caught).IsNotNull();
    }

    [Test]
    public async Task PlanLaunch_writes_keyed_profile_with_efforts_from_supplied_values()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);
        ResolvedLaunch request = CreateRequest(
            protocol: ProtocolKind.OpenAiChat,
            model: "org/model-1",
            apiKey: "sk-live",
            baseUri: "https://api.example.com/v1",
            effortValues: ["low", "medium", "high"]);

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);
        string content = ProfileContent(plan);

        using JsonDocument document = JsonDocument.Parse(content);
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("id").GetString()).IsEqualTo("org/model-1");
        await Assert.That(root.GetProperty("displayName").GetString()).IsEqualTo("HarnessShifter");
        await Assert.That(root.GetProperty("baseUrl").GetString())
            .IsEqualTo("https://api.example.com/v1/chat/completions");
        await Assert.That(root.GetProperty("apiType").GetString()).IsEqualTo("OpenAICompletion");
        await Assert.That(root.GetProperty("apiKey").GetString())
            .IsEqualTo("${HARNESS_SHIFTER_API_KEY}");
        await Assert.That(root.GetProperty("efforts").EnumerateArray().Select(item => item.GetString() ?? string.Empty))
            .IsEquivalentTo(["low", "medium", "high"]);
        await Assert.That(PropertyNames(root)).IsEquivalentTo(
            ["id", "displayName", "baseUrl", "apiType", "apiKey", "efforts"]);

        foreach (string forbidden in ForbiddenProfileFields)
        {
            await Assert.That(root.TryGetProperty(forbidden, out _)).IsFalse();
        }

        // The literal key is never written into the profile.
        await Assert.That(content.Contains("sk-live", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task PlanLaunch_maps_each_protocol_to_its_api_type_and_full_endpoint()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);

        (string expectedApiType, string expectedBaseUrl)[] cases =
        [
            ("OpenAICompletion", "https://api.example.com/v1/chat/completions"),
            ("OpenAIResponses", "https://api.example.com/v1/responses"),
            ("Anthropic", "https://api.example.com/v1/messages"),
        ];
        ProtocolKind[] protocols =
        [
            ProtocolKind.OpenAiChat,
            ProtocolKind.OpenAiResponses,
            ProtocolKind.Anthropic,
        ];

        for (int index = 0; index < protocols.Length; index++)
        {
            ResolvedLaunch request = CreateRequest(protocol: protocols[index]);
            LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

            using JsonDocument document = JsonDocument.Parse(ProfileContent(plan));
            JsonElement root = document.RootElement;
            await Assert.That(root.GetProperty("apiType").GetString()).IsEqualTo(cases[index].expectedApiType);
            await Assert.That(root.GetProperty("baseUrl").GetString())
                .IsEqualTo(cases[index].expectedBaseUrl);
        }
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    public async Task PlanLaunch_keyless_profile_omits_api_key_and_efforts(string? apiKey)
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);
        ResolvedLaunch request = CreateRequest(apiKey: apiKey, effortValues: null);

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);
        string content = ProfileContent(plan);

        using JsonDocument document = JsonDocument.Parse(content);
        JsonElement root = document.RootElement;
        await Assert.That(root.TryGetProperty("apiKey", out _)).IsFalse();
        await Assert.That(root.TryGetProperty("efforts", out _)).IsFalse();
        await Assert.That(PropertyNames(root)).IsEquivalentTo(
            ["id", "displayName", "baseUrl", "apiType"]);
        await Assert.That(content.Contains("${HARNESS_SHIFTER_API_KEY}", StringComparison.Ordinal))
            .IsFalse();
    }

    [Test]
    public async Task PlanLaunch_omits_empty_effort_values_but_keeps_keyed_placeholder()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);
        ResolvedLaunch request = CreateRequest(apiKey: "sk-live", effortValues: []);

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        using JsonDocument document = JsonDocument.Parse(ProfileContent(plan));
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("apiKey").GetString())
            .IsEqualTo("${HARNESS_SHIFTER_API_KEY}");
        await Assert.That(root.TryGetProperty("efforts", out _)).IsFalse();
    }

    [Test]
    public async Task PlanLaunch_carries_only_the_key_in_child_environment_when_keyed()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);
        ResolvedLaunch request = CreateRequest(apiKey: "sk-live");

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(plan.Process.EnvironmentVariables.Count).IsEqualTo(1);
        await Assert.That(plan.Process.EnvironmentVariables[JunieAdapter.EnvKeyName])
            .IsEqualTo("sk-live");
        foreach (string variableName in plan.Process.EnvironmentVariables.Keys)
        {
            await Assert.That(variableName.StartsWith("OPENAI_", StringComparison.Ordinal)).IsFalse();
            await Assert.That(variableName.StartsWith("ANTHROPIC_", StringComparison.Ordinal)).IsFalse();
            await Assert.That(variableName.StartsWith("JUNIE_", StringComparison.Ordinal)).IsFalse();
        }
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    public async Task PlanLaunch_leaves_child_environment_empty_when_keyless(string? apiKey)
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);
        ResolvedLaunch request = CreateRequest(apiKey: apiKey);

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(plan.Process.EnvironmentVariables).IsEmpty();
        await Assert.That(plan.Process.EnvironmentVariables.ContainsKey(JunieAdapter.EnvKeyName)).IsFalse();
    }

    [Test]
    public async Task PlanLaunch_builds_interactive_process_and_single_profile_action()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);
        ResolvedLaunch request = CreateRequest();

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(plan.Process.TargetFilePath).IsEqualTo("junie");
        await Assert.That(plan.Process.Arguments).IsEqualTo(string.Empty);
        await Assert.That(plan.Process.ArgumentList).IsEquivalentTo(
        [
            "--model",
            "custom:harness-shifter",
            "--model-location",
            ProfileDirectoryFor(junieHome),
            "--skip-update-check",
        ]);
        await Assert.That(plan.Process.WorkingDirectoryPath).IsEqualTo(request.WorkingDirectory);
        await Assert.That(plan.Process.OutputRedirection).IsTrue();
        await Assert.That(plan.PreLaunchProcess).IsNull();

        await Assert.That(plan.ConfigurationActions.Count).IsEqualTo(1);
        ConfigFileWriteAction write = plan.ConfigurationActions
            .OfType<ConfigFileWriteAction>()
            .Single();
        await Assert.That(write.TargetPath).IsEqualTo(ProfilePathFor(junieHome));
    }

    [Test]
    public async Task PlanLaunch_adds_effort_flag_in_interactive_mode()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);

        LaunchPlan plan = await adapter.PlanLaunchAsync(
            CreateRequest(reasoningLevel: "high")).ConfigureAwait(true);

        await Assert.That(plan.Process.ArgumentList).IsEquivalentTo(
        [
            "--model",
            "custom:harness-shifter",
            "--model-location",
            ProfileDirectoryFor(junieHome),
            "--skip-update-check",
            "--effort",
            "high",
        ]);
        using JsonDocument document = JsonDocument.Parse(ProfileContent(plan));
        await Assert.That(document.RootElement.GetProperty("efforts")
                .EnumerateArray().Select(item => item.GetString() ?? string.Empty))
            .IsEquivalentTo(["high"]);
    }

    [Test]
    public async Task PlanNonInteractive_adds_single_task_argument()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);

        LaunchPlan plan = await adapter.PlanNonInteractiveAsync(
            CreateRequest(), "fix the failing test").ConfigureAwait(true);

        await Assert.That(plan.Process.ArgumentList).IsEquivalentTo(
        [
            "--model",
            "custom:harness-shifter",
            "--model-location",
            ProfileDirectoryFor(junieHome),
            "--skip-update-check",
            "--task=fix the failing test",
        ]);
        await Assert.That(plan.Process.WorkingDirectoryPath).IsEqualTo(Path.GetTempPath());
        await Assert.That(plan.Process.OutputRedirection).IsTrue();
        await Assert.That(plan.PreLaunchProcess).IsNull();
        await Assert.That(plan.ConfigurationActions.Count).IsEqualTo(1);
    }

    [Test]
    public async Task PlanNonInteractive_adds_effort_flag_and_task_in_print_mode()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);

        LaunchPlan plan = await adapter.PlanNonInteractiveAsync(
            CreateRequest(reasoningLevel: "medium"), "summarize this").ConfigureAwait(true);

        await Assert.That(plan.Process.ArgumentList).IsEquivalentTo(
        [
            "--model",
            "custom:harness-shifter",
            "--model-location",
            ProfileDirectoryFor(junieHome),
            "--skip-update-check",
            "--effort",
            "medium",
            "--task=summarize this",
        ]);
        using JsonDocument document = JsonDocument.Parse(ProfileContent(plan));
        await Assert.That(document.RootElement.GetProperty("efforts")
                .EnumerateArray().Select(item => item.GetString() ?? string.Empty))
            .IsEquivalentTo(["medium"]);
    }

    [Test]
    public async Task PlanNonInteractive_keeps_flag_like_prompt_in_one_task_argument()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);
        const string prompt = "--help -p --trust-project";

        LaunchPlan plan = await adapter.PlanNonInteractiveAsync(
            CreateRequest(), prompt).ConfigureAwait(true);

        await Assert.That(plan.Process.ArgumentList).IsEquivalentTo(
        [
            "--model",
            "custom:harness-shifter",
            "--model-location",
            ProfileDirectoryFor(junieHome),
            "--skip-update-check",
            "--task=" + prompt,
        ]);
        await Assert.That(plan.Process.ArgumentList).Count().IsEqualTo(6);
        await Assert.That(plan.Process.ArgumentList.Contains("--task=" + prompt, StringComparer.Ordinal))
            .IsTrue();
    }

    [Test]
    public async Task PlanLaunch_resolves_relative_JUNIE_HOME_against_the_launch_working_directory()
    {
        string workingDirectory = Path.Combine(
            Path.GetTempPath(), $"junie-work-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workingDirectory);
        try
        {
            JunieAdapter adapter = CreateAdapter("relative-junie-home");
            LaunchPlan plan = await adapter.PlanLaunchAsync(
                CreateRequest(workingDirectory: workingDirectory)).ConfigureAwait(true);

            string expectedProfile = Path.GetFullPath(
                Path.Combine("relative-junie-home", "models", "harness-shifter.json"),
                workingDirectory);
            ConfigFileWriteAction write = plan.ConfigurationActions
                .OfType<ConfigFileWriteAction>()
                .Single();
            await Assert.That(write.TargetPath).IsEqualTo(expectedProfile);
            await Assert.That(plan.Process.ArgumentList).Contains("--model-location", StringComparer.Ordinal);
            int locationIndex = plan.Process.ArgumentList
                .ToList().IndexOf("--model-location");
            await Assert.That(plan.Process.ArgumentList[locationIndex + 1])
                .IsEqualTo(Path.GetDirectoryName(expectedProfile));
        }
        finally
        {
            Directory.Delete(workingDirectory, true);
        }
    }

    [Test]
    public async Task PlanLaunch_keeps_catalog_efforts_and_ensures_requested_level_is_declared()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);
        ResolvedLaunch request = CreateRequest(
            reasoningLevel: "high",
            effortValues: ["low", "medium"]);

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        using JsonDocument document = JsonDocument.Parse(ProfileContent(plan));
        await Assert.That(document.RootElement.GetProperty("efforts")
                .EnumerateArray().Select(item => item.GetString() ?? string.Empty))
            .IsEquivalentTo(["low", "medium", "high"]);
    }

    [Test]
    public async Task Plans_never_emit_forbidden_junie_flags()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);

        LaunchPlan interactive = await adapter.PlanLaunchAsync(
            CreateRequest(reasoningLevel: "high")).ConfigureAwait(true);
        LaunchPlan print = await adapter.PlanNonInteractiveAsync(
            CreateRequest(reasoningLevel: "high"), "hello").ConfigureAwait(true);

        IReadOnlyList<string>[] plannedArguments =
        [
            interactive.Process.ArgumentList,
            print.Process.ArgumentList,
        ];
        foreach (IReadOnlyList<string> args in plannedArguments)
        {
            foreach (string forbidden in ForbiddenFlags)
            {
                await Assert.That(args.Contains(forbidden, StringComparer.Ordinal)).IsFalse();
            }
        }
    }

    [Test]
    public async Task PlanLaunch_from_ad_hoc_case_uses_its_planner_inputs()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        FakeProtocolEmissionPlanner planner = new();
        JunieAdapter adapter = CreateAdapter(junieHome);
        ResolvedLaunch request = CreateRequest(
            protocol: ProtocolKind.Anthropic,
            apiKey: "sk-wizard",
            baseUri: "https://ad-hoc.example/v1/",
            adHoc: true,
            planner: planner);

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        await Assert.That(planner.PlannedCalls.Count).IsEqualTo(1);
        await Assert.That(planner.PlannedCalls[0].Protocol).IsEqualTo(ProtocolKind.Anthropic);
        await Assert.That(planner.PlannedCalls[0].BaseUri)
            .IsEqualTo(new Uri("https://ad-hoc.example/v1/"));

        using JsonDocument document = JsonDocument.Parse(ProfileContent(plan));
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("baseUrl").GetString())
            .IsEqualTo("https://ad-hoc.example/v1/messages");
        await Assert.That(root.GetProperty("apiType").GetString()).IsEqualTo("Anthropic");
        await Assert.That(plan.Process.EnvironmentVariables[JunieAdapter.EnvKeyName])
            .IsEqualTo("sk-wizard");
    }

    [Test]
    public async Task PlanLaunch_consumes_the_planners_emission_base_url()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        FakeProtocolEmissionPlanner planner = new()
        {
            CannedEmission = new ProtocolEmission
            {
                Protocol = ProtocolKind.OpenAiResponses,
                BaseUrlVariable = "CANNED_BASE_URL",
                BaseUrlValue = "https://canned.example/v1",
            },
        };
        JunieAdapter adapter = CreateAdapter(junieHome);
        ResolvedLaunch request = CreateRequest(
            protocol: ProtocolKind.OpenAiResponses,
            planner: planner);

        LaunchPlan plan = await adapter.PlanLaunchAsync(request).ConfigureAwait(true);

        using JsonDocument document = JsonDocument.Parse(ProfileContent(plan));
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("baseUrl").GetString())
            .IsEqualTo("https://canned.example/v1/responses");
        await Assert.That(root.GetProperty("apiType").GetString()).IsEqualTo("OpenAIResponses");
        await Assert.That(root.TryGetProperty("baseUrl", out _)).IsTrue();
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("   ")]
    public async Task PlanLaunch_rejects_a_missing_model(string? model)
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);

        InvalidOperationException? caught = null;
        try
        {
            await adapter.PlanLaunchAsync(CreateRequest(model: model)).ConfigureAwait(true);
        }
        catch (InvalidOperationException exception)
        {
            caught = exception;
        }

        await Assert.That(caught).IsNotNull();
    }

    [Test]
    public async Task PlanNonInteractive_rejects_a_missing_model()
    {
        string junieHome = Path.Combine(Path.GetTempPath(), $"junie-home-{Guid.NewGuid():N}");
        JunieAdapter adapter = CreateAdapter(junieHome);

        InvalidOperationException? caught = null;
        try
        {
            await adapter.PlanNonInteractiveAsync(CreateRequest(model: null), "hello").ConfigureAwait(true);
        }
        catch (InvalidOperationException exception)
        {
            caught = exception;
        }

        await Assert.That(caught).IsNotNull();
    }

    [Test]
    public async Task PlanLaunch_targets_only_the_reserved_profile_and_leaves_local_profiles_alone()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        string junieHome = Path.Combine(tempDir, "junie-home");
        string modelsDir = Path.Combine(junieHome, "models");
        Directory.CreateDirectory(modelsDir);
        try
        {
            string localProfile = Path.Combine(modelsDir, "local-dev.json");
            const string localContent = "{\"id\":\"local-model\",\"baseUrl\":\"http://localhost:19239\"}";
            await File.WriteAllTextAsync(localProfile, localContent).ConfigureAwait(true);

            JunieAdapter adapter = CreateAdapter(junieHome);
            LaunchPlan plan = await adapter.PlanLaunchAsync(CreateRequest()).ConfigureAwait(true);

            ConfigFileWriteAction write = plan.ConfigurationActions
                .OfType<ConfigFileWriteAction>()
                .Single();
            await Assert.That(write.TargetPath).IsEqualTo(ProfilePathFor(junieHome));
            await Assert.That(Path.GetFileName(write.TargetPath)).IsEqualTo("harness-shifter.json");
            await Assert.That(plan.ConfigurationActions.Count).IsEqualTo(1);
            await Assert.That(plan.PreLaunchProcess).IsNull();
            await Assert.That(await File.ReadAllTextAsync(localProfile).ConfigureAwait(true))
                .IsEqualTo(localContent);
            await Assert.That(write.Content.Contains("19239", StringComparison.Ordinal)).IsFalse();
            await Assert.That(write.Content.Contains("local-dev", StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }
}
