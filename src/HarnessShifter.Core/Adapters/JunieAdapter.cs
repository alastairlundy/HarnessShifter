using System.Buffers;
using System.Text.Json;
using CliInvoke;
using HarnessShifter.Core.Configuration;
using HarnessShifter.Core.Launch;

namespace HarnessShifter.Core.Adapters;

public sealed class JunieAdapter : IHarnessAdapter, INonInteractiveLaunchAdapter
{
    internal const string EnvKeyName = "HARNESS_SHIFTER_API_KEY";
    internal const string ApiKeyPlaceholder = "${HARNESS_SHIFTER_API_KEY}";
    internal const string ProfileFileName = "harness-shifter.json";
    internal const string CustomModelId = "custom:harness-shifter";

    public HarnessMetadata Metadata { get; }

    private readonly Func<string, CancellationToken, Task<AvailabilityResult>> _detectCommand;
    private readonly Func<string, string?> _getEnvironmentVariable;

    public JunieAdapter()
        : this(DetectOnPath, getEnvironmentVariable: null)
    {
    }

    internal JunieAdapter(
        Func<string, CancellationToken, Task<AvailabilityResult>> detectCommand,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        _detectCommand = detectCommand;
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;

        Metadata = new HarnessMetadata(
            Name: "JetBrains Junie CLI",
            CommandName: "junie",
            ["junie-cli"],
            Kind: HarnessKind.Cli,
            RequiresModel: true,
            InstallHint: "Install via: curl -fsSL https://junie.jetbrains.com/install.sh | bash (macOS/Linux) "
                + "or powershell -NoProfile -Command \"iex (irm 'https://junie.jetbrains.com/install.ps1')\" (Windows)",
            DetectionCommand: "junie --version",
            [ResolveProfilePath(_getEnvironmentVariable)],
            new HashSet<ProtocolKind>
            {
                ProtocolKind.OpenAiChat,
                ProtocolKind.OpenAiResponses,
                ProtocolKind.Anthropic,
            },
            new HashSet<ConfigurationSurface>(),
            [],
            ResolvesModelsInOwnCatalog: false);
    }

    public Task<AvailabilityResult> IsAvailableAsync(CancellationToken cancellationToken = default) =>
        _detectCommand("junie", cancellationToken);

    public Task<LaunchPlan> PlanLaunchAsync(ResolvedLaunch request, CancellationToken cancellationToken = default) =>
        Task.FromResult(BuildPlan(request, printPrompt: null));

    /// <summary>
    /// Plans the one-shot launch: the same profile and environment as the
    /// interactive launch, with the prompt passed as a single
    /// <c>--task=&lt;prompt&gt;</c> argument.
    /// </summary>
    public Task<LaunchPlan> PlanNonInteractiveAsync(
        ResolvedLaunch request,
        string prompt,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(BuildPlan(request, prompt));

    /// <summary>
    /// The base URL that Junie's protocol path is appended to. The method
    /// removes trailing path slashes and one trailing wire-path segment
    /// first. Shared with the launch flow's Anthropic endpoint-shape guard.
    /// Both decide from the same base URL.
    /// </summary>
    public static string NormalizeBaseUrl(Uri baseUri) =>
        EndpointText.TrimTrailingWirePathSuffix(baseUri);

    /// <summary>
    /// Builds the full request URL Junie should call for a base endpoint.
    /// <see cref="NormalizeBaseUrl"/> removes trailing path slashes and one
    /// trailing wire-path segment first. The method then appends the protocol
    /// path before any query or fragment.
    /// </summary>
    public static string NormalizeEndpoint(Uri baseUri, ProtocolKind protocol)
    {
        string trimmed = NormalizeBaseUrl(baseUri);

        int suffixStart = trimmed.IndexOfAny(['?', '#']);
        string pathPart = suffixStart < 0 ? trimmed : trimmed[..suffixStart];
        string tail = suffixStart < 0 ? string.Empty : trimmed[suffixStart..];

        string protocolPath = protocol switch
        {
            ProtocolKind.OpenAiChat => "/chat/completions",
            ProtocolKind.OpenAiResponses => "/responses",
            ProtocolKind.Anthropic => new Uri(trimmed, UriKind.Absolute).AbsolutePath
                .TrimEnd('/')
                .EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
                    ? "/messages"
                    : "/v1/messages",
            _ => throw new ArgumentOutOfRangeException(
                nameof(protocol), protocol, "unsupported protocol kind"),
        };

        return pathPart + protocolPath + tail;
    }

    private LaunchPlan BuildPlan(ResolvedLaunch request, string? printPrompt)
    {
        (ProtocolEmission emission, string? model) = ResolveEmission(request);

        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException(
                "Junie requires a model; refusing to write a profile without a model id.");
        }

        string endpoint = NormalizeEndpoint(new Uri(emission.BaseUrlValue), emission.Protocol);
        IReadOnlyList<string>? effortValues = MergeRequestedLevel(
            request.ModelEffortValues, request.ReasoningLevel);
        string profileJson = BuildProfileJson(
            model, endpoint, emission.Protocol, request.ApiKey, effortValues);
        string profilePath = ResolveProfilePath(
            _getEnvironmentVariable, request.WorkingDirectory);
        string profileDirectory = Path.GetDirectoryName(profilePath)
            ?? throw new InvalidOperationException(
                $"Junie profile path '{profilePath}' has no directory.");

        List<ConfigurationAction> actions =
        [
            new ConfigFileWriteAction(profilePath, profileJson),
        ];

        Dictionary<string, string?> envVars = new(StringComparer.Ordinal);
        if (request.ApiKey is { Length: > 0 })
        {
            envVars[EnvKeyName] = request.ApiKey;
        }

        ProcessConfiguration config = new("junie")
        {
            Arguments = string.Empty,
            ArgumentList = BuildArguments(
                profileDirectory, printPrompt, request.ReasoningLevel),
            WorkingDirectoryPath = request.WorkingDirectory,
            OutputRedirection = true,
            EnvironmentVariables = envVars,
        };

        return new LaunchPlan(config, actions);
    }

    private static (ProtocolEmission Emission, string? Model) ResolveEmission(ResolvedLaunch request) =>
        request.Launch switch
        {
            LaunchResolution.ProviderCase providerCase => (
                request.EmissionPlanner.Plan(providerCase.Protocol, providerCase.BaseUri),
                providerCase.Model),
            LaunchResolution.AdHocCase adHoc => (
                request.EmissionPlanner.Plan(adHoc.Protocol, adHoc.BaseUri),
                adHoc.Model),
            _ => throw new InvalidOperationException(
                $"unexpected launch resolution case '{request.Launch.GetType().Name}'"),
        };

    private static IReadOnlyList<string>? MergeRequestedLevel(
        IReadOnlyList<string>? effortValues,
        string? reasoningLevel)
    {
        if (reasoningLevel is not { Length: > 0 })
        {
            return effortValues;
        }

        if (effortValues is { Count: > 0 }
            && effortValues.Contains(reasoningLevel, StringComparer.OrdinalIgnoreCase))
        {
            return effortValues;
        }

        List<string> merged = [];
        if (effortValues is not null)
        {
            merged.AddRange(effortValues);
        }

        merged.Add(reasoningLevel);
        return merged;
    }

    private static string BuildProfileJson(
        string model,
        string baseUrl,
        ProtocolKind protocol,
        string? apiKey,
        IReadOnlyList<string>? effortValues)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("id", model);
            writer.WriteString("displayName", "HarnessShifter");
            writer.WriteString("baseUrl", baseUrl);
            writer.WriteString("apiType", MapApiType(protocol));
            if (apiKey is { Length: > 0 })
            {
                writer.WriteString("apiKey", ApiKeyPlaceholder);
            }

            if (effortValues is { Count: > 0 })
            {
                writer.WriteStartArray("efforts");
                foreach (string value in effortValues)
                {
                    writer.WriteStringValue(value);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
            writer.Flush();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string MapApiType(ProtocolKind protocol) => protocol switch
    {
        ProtocolKind.OpenAiChat => "OpenAICompletion",
        ProtocolKind.OpenAiResponses => "OpenAIResponses",
        ProtocolKind.Anthropic => "Anthropic",
        _ => throw new ArgumentOutOfRangeException(
            nameof(protocol), protocol, "unsupported protocol kind"),
    };

    private static List<string> BuildArguments(
        string profileDirectory,
        string? printPrompt,
        string? reasoningLevel)
    {
        List<string> args =
        [
            "--model",
            CustomModelId,
            "--model-location",
            profileDirectory,
            "--skip-update-check",
        ];
        if (reasoningLevel is { Length: > 0 })
        {
            args.Add("--effort");
            args.Add(reasoningLevel);
        }

        if (printPrompt is not null)
        {
            // The prompt is part of one argv element, so leading dashes or
            // spaces in the prompt cannot become separate flags.
            args.Add($"--task={printPrompt}");
        }

        return args;
    }

    internal static string ResolveProfilePath(
        Func<string, string?> getEnvironmentVariable,
        string? workingDirectory = null)
    {
        string? junieHome = getEnvironmentVariable("JUNIE_HOME");
        string profilePath = !string.IsNullOrWhiteSpace(junieHome)
            ? Path.Combine(junieHome, "models", ProfileFileName)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".junie",
                "models",
                ProfileFileName);

        string baseDirectory = string.IsNullOrWhiteSpace(workingDirectory)
            ? Environment.CurrentDirectory
            : Path.GetFullPath(workingDirectory);
        return Path.GetFullPath(profilePath, baseDirectory);
    }

    internal static async Task<AvailabilityResult> DetectOnPath(string command, CancellationToken cancellationToken)
    {
        try
        {
            string fileName = OperatingSystem.IsWindows() ? "where" : "which";
            ProcessConfiguration config = new(fileName, command)
            {
                OutputRedirection = true,
            };

            ProcessResult result = await CliRun.RunAsync(config, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return result.ExitCode == 0 ? AvailabilityResult.Found : AvailabilityResult.Absent;
        }
        catch (Exception ex)
        {
            // A probe that could not run established nothing, so report no
            // answer with the cause instead of a negative result.
            return AvailabilityResult.Unknown($"{ex.GetType().Name}: {ex.Message}");
        }
    }
}
