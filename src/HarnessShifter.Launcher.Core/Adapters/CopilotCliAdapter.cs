using CliInvoke;
using HarnessShifter.Launcher.Core.Launch;

namespace HarnessShifter.Launcher.Core.Adapters;

public sealed class CopilotCliAdapter : IHarnessAdapter, INonInteractiveLaunchAdapter
{
    public HarnessMetadata Metadata { get; } = new(
        // Display name is the vendor's full product name; the token is the
        // binary's own name. Users type `copilot`, the wizard and the refusal
        // prose say `GitHub Copilot CLI`, and neither has to compromise.
        Name: "GitHub Copilot CLI",
        CommandName: "copilot",
        ["github-copilot-cli", "copilot-cli"],
        Kind: HarnessKind.Cli,
        RequiresModel: true,
        InstallHint: "Install via: npm i -g @github/copilot",
        DetectionCommand: "copilot --version",
        [],
        new HashSet<ProtocolKind>
        {
            ProtocolKind.OpenAiChat,
            ProtocolKind.OpenAiResponses,
            ProtocolKind.Anthropic,
        },
        new HashSet<ConfigurationSurface>(),
        []);

    private readonly Func<string, CancellationToken, Task<AvailabilityResult>> _detectCommand;

    public CopilotCliAdapter()
        : this(DetectOnPath)
    {
    }

    internal CopilotCliAdapter(Func<string, CancellationToken, Task<AvailabilityResult>> detectCommand)
    {
        _detectCommand = detectCommand;
    }

    public Task<AvailabilityResult> IsAvailableAsync(CancellationToken cancellationToken = default) =>
        _detectCommand("copilot", cancellationToken);

    public Task<LaunchPlan> PlanLaunchAsync(ResolvedLaunch request, CancellationToken cancellationToken = default) =>
        Task.FromResult(BuildPlan(request, printPrompt: null));

    /// <summary>
    /// The one-shot mode: <c>copilot -p "&lt;text&gt;"</c> - the harness's
    /// documented non-interactive flag (its help names -p/--prompt for
    /// non-interactive scripting). Configuration plans exactly as the
    /// interactive launch does.
    /// </summary>
    public Task<LaunchPlan> PlanNonInteractiveAsync(
        ResolvedLaunch request,
        string prompt,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(BuildPlan(request, prompt));

    private static LaunchPlan BuildPlan(ResolvedLaunch request, string? printPrompt)
    {
        (ProtocolEmission emission, string? model) = ResolveEmission(request);
        Dictionary<string, string?> envVars = BuildEnvironment(emission, request.ApiKey);

        List<string> args = [];
        if (model is { Length: > 0 })
        {
            args.Add("--model");
            args.Add(model);
        }

        if (printPrompt is not null)
        {
            // -p/--prompt is this harness's non-interactive flag; the text
            // goes into ArgumentList so it stays one argv element.
            args.Add("-p");
            args.Add(printPrompt);
        }

        if (request.ReasoningLevel is { Length: > 0 } level)
        {
            // --reasoning-effort is the primary spelling; --effort is only
            // an alias and is never emitted. Both modes take the flag.
            args.Add("--reasoning-effort");
            args.Add(level);
        }

        ProcessConfiguration config = new("copilot")
        {
            ArgumentList = args,
            WorkingDirectoryPath = request.WorkingDirectory,
            OutputRedirection = true,
            EnvironmentVariables = envVars,
        };

        return new LaunchPlan(config, []);
    }

    /// <summary>
    /// The base URL Copilot actually receives: trailing wire-path segments
    /// removed and an opencode.ai service root expanded. Shared with the
    /// launch flow's endpoint-shape guard so both decide from the same URL.
    /// </summary>
    public static string NormalizeBaseUrl(Uri baseUri, ProtocolKind protocol) =>
        OpenCodeInference.NormalizeBaseUrl(
            EndpointText.TrimTrailingWirePathSuffix(baseUri), protocol);

    /// <summary>
    /// Maps the shared emission onto this harness's own provider variables.
    /// The planner's canonical OPENAI_*/ANTHROPIC_* spellings are deliberately
    /// discarded: only Copilot's names reach the child process.
    /// </summary>
    private static Dictionary<string, string?> BuildEnvironment(ProtocolEmission emission, string? apiKey)
    {
        // COPILOT_PROVIDER_BASE_URL is a base, not a full request URL:
        // Copilot joins its wire path onto it (/chat/completions for
        // "completions", /responses for "responses", /messages for the
        // Anthropic Messages API). A user endpoint that already ends in one
        // of those would be doubled, so drop the trailing segment here. A
        // saved opencode.ai service root is expanded to its API prefix for
        // the same reason: Copilot would otherwise request a path that does
        // not exist.
        string baseUrl = NormalizeBaseUrl(new Uri(emission.BaseUrlValue), emission.Protocol);

        Dictionary<string, string?> envVars = new(StringComparer.Ordinal)
        {
            ["COPILOT_PROVIDER_BASE_URL"] = baseUrl,
            ["COPILOT_PROVIDER_TYPE"] = emission.Protocol switch
            {
                ProtocolKind.Anthropic => "anthropic",
                _ => "openai",
            },
        };

        // The protocol flag selects the wire API Copilot uses; without this
        // it always defaults to completions and an openai-responses launch
        // silently talks to the wrong endpoint. Anthropic has no wire-API
        // knob (it always uses the Messages API), so emit nothing for it.
        if (emission.Protocol is ProtocolKind.OpenAiChat or ProtocolKind.OpenAiResponses)
        {
            envVars["COPILOT_PROVIDER_WIRE_API"] = emission.Protocol == ProtocolKind.OpenAiResponses
                ? "responses"
                : "completions";
        }

        if (apiKey is { Length: > 0 })
        {
            envVars["COPILOT_PROVIDER_API_KEY"] = apiKey;
        }

        // OpenCode's Go gateway requires a stable session header on every
        // conversation request; clients without a native one get HTTP 400.
        // Copilot CLI has no native session header, but its env-var provider
        // accepts COPILOT_PROVIDER_HEADERS, so supply one per launch. Other
        // harnesses (Codex, Claude Code, Pi, ... ) are recognised by the
        // gateway natively and need no such header.
        if (IsOpenCodeGoEndpoint(baseUrl))
        {
            envVars["COPILOT_PROVIDER_HEADERS"] = $"x-opencode-session: ses_{Guid.NewGuid():N}";
        }

        return envVars;
    }

    private static bool IsOpenCodeGoEndpoint(string baseUrl)
    {
        Uri uri = new(baseUrl);
        string path = uri.AbsolutePath;

        return uri.Host.Equals("opencode.ai", StringComparison.OrdinalIgnoreCase)
            && (path.Equals("/inference/go", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/inference/go/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Direct case branching: each case hands over its own effective
    /// protocol, base URL, and model - no stored-looking provider is
    /// synthesized in between, and no protocol is computed here.
    /// </summary>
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

    internal static async Task<AvailabilityResult> DetectOnPath(string command, CancellationToken cancellationToken)
    {
        try
        {
            string fileName = OperatingSystem.IsWindows() ? "where" : "which";
            ProcessConfiguration config = new(fileName, command)
            {
                OutputRedirection = true,
            };

            ProcessResult result = await CliRun.RunAsync(config, cancellationToken: cancellationToken).ConfigureAwait(false);
            return result.ExitCode == 0 ? AvailabilityResult.Found : AvailabilityResult.Absent;
        }
        catch (Exception ex)
        {
            // A probe that could not run has established nothing: report
            // no answer, carrying why, rather than a negative that was
            // never measured.
            return AvailabilityResult.Unknown($"{ex.GetType().Name}: {ex.Message}");
        }
    }
}
