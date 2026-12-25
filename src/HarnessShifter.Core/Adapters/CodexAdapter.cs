using CliInvoke;
using HarnessShifter.Core.Adapters.Helpers;
using HarnessShifter.Core.Configuration;
using HarnessShifter.Core.Launch;
using HarnessShifter.Core.Toml;

namespace HarnessShifter.Core.Adapters;

public sealed class CodexAdapter : IHarnessAdapter, INonInteractiveLaunchAdapter
{
    internal const string ProviderId = "harness-shifter";
    internal const string ProviderBlockName = $"model_providers.{ProviderId}";
    internal const string EnvKeyName = "HARNESS_SHIFTER_API_KEY";

    private const int VersionProbeTimeoutSeconds = 10;

    private static readonly Version EffortFlagMinVersion = new(0, 180, 0);

    public HarnessMetadata Metadata { get; }

    private readonly Func<string, CancellationToken, Task<AvailabilityResult>> _detectCommand;
    private readonly Func<CancellationToken, Task<string?>> _detectVersion;
    private readonly Func<string, string?> _getEnvironmentVariable;

    public CodexAdapter()
        : this(DetectOnPath, getEnvironmentVariable: null)
    {
    }

    internal CodexAdapter(
        Func<string, CancellationToken, Task<AvailabilityResult>> detectCommand,
        Func<string, string?>? getEnvironmentVariable = null,
        Func<CancellationToken, Task<string?>>? detectVersion = null)
    {
        _detectCommand = detectCommand;
        _detectVersion = detectVersion ?? DetectVersion;
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;

        Metadata = new HarnessMetadata(
            Name: "Codex CLI",
            CommandName: "codex",
            ["codex-cli"],
            Kind: HarnessKind.Cli,
            RequiresModel: true,
            InstallHint: "Install via: npm i -g @openai/codex or brew install codex",
            DetectionCommand: "codex --version",
            [ResolveConfigPath(_getEnvironmentVariable)],
            new HashSet<ProtocolKind>
            {
                ProtocolKind.OpenAiResponses,
            },
            new HashSet<ConfigurationSurface>(),
            []);
    }

    public Task<AvailabilityResult> IsAvailableAsync(CancellationToken cancellationToken = default) =>
        _detectCommand("codex", cancellationToken);

    public async Task<LaunchPlan> PlanLaunchAsync(ResolvedLaunch request, CancellationToken cancellationToken = default) =>
        await BuildPlanAsync(request, printPrompt: null, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// The one-shot mode: <c>codex exec "&lt;prompt&gt;"</c> - the
    /// harness's own "Run Codex non-interactively" subcommand. The config
    /// write and environment plan exactly as the interactive launch does;
    /// only argv differs.
    /// </summary>
    public async Task<LaunchPlan> PlanNonInteractiveAsync(
        ResolvedLaunch request,
        string prompt,
        CancellationToken cancellationToken = default) =>
        await BuildPlanAsync(request, prompt, cancellationToken).ConfigureAwait(false);

    private async Task<LaunchPlan> BuildPlanAsync(
        ResolvedLaunch request,
        string? printPrompt,
        CancellationToken cancellationToken)
    {
        (ProtocolEmission emission, string? model) = ResolveEmission(request);

        // Codex joins the provider-relative "/responses" path onto base_url
        // itself (this adapter writes wire_api = "responses" below), so an
        // endpoint that already ends in the segment would be doubled. The
        // drop is adapter-owned - codex is the harness whose own config
        // guarantees the appending - and the trimmed value feeds the config
        // block and the process environment alike.
        emission = EmissionMerge.DropResponsesSegment(emission);

        string configPath = ResolveConfigPath(_getEnvironmentVariable);
        string existing = File.Exists(configPath)
            ? await File.ReadAllTextAsync(configPath, cancellationToken)
.ConfigureAwait(false) : string.Empty;

        // One shared mapping: the emission's base URL - already
        // slash-trimmed by the planner - feeds the harness-owned config
        // block and the process environment alike.
        TomlDocumentEditor editor = ApplyProviderConfig(
            existing, configPath, emission.BaseUrlValue, model);

        Dictionary<string, string?> envVars = BuildEnvironmentVariables(request, emission);

        List<ConfigurationAction> actions =
        [
            new ConfigFileWriteAction(configPath, editor.ToToml()),
        ];

        bool useEffortFlag = await SupportsEffortFlagAsync(printPrompt, request.ReasoningLevel, cancellationToken)
            .ConfigureAwait(false);

        ProcessConfiguration config = new("codex")
        {
            Arguments = string.Empty,
            WorkingDirectoryPath = request.WorkingDirectory,
            OutputRedirection = true,
            EnvironmentVariables = envVars,
            // `codex exec [PROMPT]` is the one-shot subcommand; the prompt
            // goes into ArgumentList so it stays one argv element. When
            // ArgumentList is non-empty the process library ignores the
            // Arguments string - which `exec` wants. An empty list (the
            // interactive launch with no level) is the property's default.
            ArgumentList = BuildArguments(printPrompt, request.ReasoningLevel, useEffortFlag),
        };

        // The interactive launch also plans a daemon stop; the
        // reasoning lives with the helper it calls.
        return new LaunchPlan(config, actions, BuildDaemonStopProcess(request, printPrompt));
    }

    /// <summary>
    /// The spawned process's environment: the emission's base-url variable
    /// goes in too, so every launch carries exactly one such variable. The
    /// key slot's canonical name is not this harness's - codex reads the
    /// variable its config block names (<c>env_key</c>) - so the secret
    /// lands there and only there, never a dummy value or a second copy
    /// under another name.
    /// </summary>
    private static Dictionary<string, string?> BuildEnvironmentVariables(ResolvedLaunch request, ProtocolEmission emission)
    {
        Dictionary<string, string?> envVars = new(StringComparer.Ordinal)
        {
            [emission.BaseUrlVariable] = emission.BaseUrlValue,
        };
        if (request.ApiKey is { Length: > 0 })
        {
            envVars[EnvKeyName] = request.ApiKey;
        }

        return envVars;
    }

    /// <summary>
    /// The argv for either mode: the exec subcommand and prompt for a print
    /// launch, plus the mode's reasoning switch. A print launch uses the
    /// dedicated <c>--effort</c> flag when <paramref name="useEffortFlag"/>
    /// says the installed Codex supports it (0.180.0+); otherwise - and in
    /// interactive launches, whose command has no such flag - the level
    /// rides the configuration override as one argv element beside its switch.
    /// </summary>
    private static List<string> BuildArguments(string? printPrompt, string? reasoningLevel, bool useEffortFlag)
    {
        List<string> args = printPrompt is null ? [] : ["exec", "--skip-git-repo-check", printPrompt];
        if (reasoningLevel is { Length: > 0 })
        {
            if (printPrompt is not null && useEffortFlag)
            {
                args.Add("--effort");
                args.Add(reasoningLevel);
            }
            else
            {
                args.Add("-c");
                args.Add($"model_reasoning_effort={reasoningLevel}");
            }
        }

        return args;
    }

    /// <summary>
    /// Whether the installed Codex supports <c>codex exec --effort</c>,
    /// learned from <c>codex --version</c>. The flag arrived in 0.180.0;
    /// anything older - and any probe failure or unparseable output -
    /// falls back to the <c>-c</c> override every version accepts. A
    /// prerelease of 0.180.0 itself does not count: the flag is only
    /// guaranteed from the release on. Only a print launch carrying a
    /// level needs the answer; every other case is false, probe-free.
    /// </summary>
    private async Task<bool> SupportsEffortFlagAsync(string? printPrompt, string? reasoningLevel, CancellationToken cancellationToken)
    {
        if (printPrompt is null || reasoningLevel is not { Length: > 0 })
        {
            return false;
        }

        string? versionOutput;
        try
        {
            versionOutput = await _detectVersion(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }

        return SupportsEffortFlag(versionOutput);
    }

    private static bool SupportsEffortFlag(string? versionOutput)
    {
        if (string.IsNullOrWhiteSpace(versionOutput))
        {
            return false;
        }

        foreach (string token in versionOutput.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = token.Trim();
            if (candidate.StartsWith('v') || candidate.StartsWith('V'))
            {
                candidate = candidate[1..];
            }

            bool isPrerelease = candidate.Contains('-');
            int suffixIndex = candidate.IndexOfAny(['-', '+']);
            if (suffixIndex >= 0)
            {
                candidate = candidate[..suffixIndex];
            }

            if (!Version.TryParse(candidate, out Version? parsed) || parsed is null)
            {
                continue;
            }

            Version version = new(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0));
            return version > EffortFlagMinVersion
                || (version == EffortFlagMinVersion && !isPrerelease);
        }

        return false;
    }

    /// <summary>
    /// The interactive-only pre-launch step: <c>codex app-server daemon
    /// stop</c>, so the TUI attaches to a daemon this launch spawned (and
    /// gave its key to) instead of a shared one that predates it. Null for
    /// a print launch, which runs embedded and never consults a daemon.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Why the TUI needs this and <c>codex exec</c> does not: the TUI is a
    /// client of codex's managed app-server daemon, and when one is already
    /// running - started by any earlier codex session - it attaches to that
    /// rather than starting its own. A daemon's environment was frozen when
    /// it spawned, so the key this launch injects into its child never
    /// reaches the shared one and every request fails with "Missing
    /// environment variable: HARNESS_SHIFTER_API_KEY" while the identical
    /// exec launch succeeds. Stopping it first makes the TUI spawn a fresh
    /// daemon that inherits this launch's environment.
    /// </para>
    /// <para>
    /// Best effort by contract: codex reports <c>notRunning</c> and exits 0
    /// when there is nothing to stop, and the runner bounds the call so a
    /// wedged daemon cannot hold the launch hostage.
    /// </para>
    /// </remarks>
    private static ProcessConfiguration? BuildDaemonStopProcess(
        ResolvedLaunch request,
        string? printPrompt)
    {
        if (printPrompt is not null)
        {
            return null;
        }

        return new ProcessConfiguration("codex")
        {
            ArgumentList = ["app-server", "daemon", "stop"],
            WorkingDirectoryPath = request.WorkingDirectory,
            OutputRedirection = true,
        };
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

    /// <summary>
    /// Parses the existing config, refuses a user-authored harness-shifter
    /// block before any write, and applies the provider block plus the
    /// top-level model keys. The refusal is the adapter's own config shape;
    /// only the base-url value comes from the shared mapping.
    /// </summary>
    private static TomlDocumentEditor ApplyProviderConfig(
        string existing,
        string configPath,
        string baseUrl,
        string? model)
    {
        TomlDocumentEditor editor = TomlDocumentEditor.Parse(existing);
        if (editor.NameInUse(ProviderBlockName))
        {
            // Refuse before any write - never adopt or overwrite a user-authored block.
            throw new LaunchRefusalException(
                $"Refusing to launch codex: '{configPath}' already defines a '{ProviderBlockName}' provider. " +
                "The launcher writes its own provider under the id 'harness-shifter' and never adopts or " +
                "overwrites one you authored - remove or rename that provider block " +
                "(or point CODEX_HOME at a different config) and launch again.");
        }

        editor.UpsertBlock(ProviderBlockName, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["name"] = "HarnessShifter",
            ["base_url"] = baseUrl,
            ["env_key"] = EnvKeyName,
            ["wire_api"] = "responses",
            ["requires_openai_auth"] = false,
        });
        editor.SetTopLevelValue("model_provider", ProviderId);
        if (model is { Length: > 0 })
        {
            editor.SetTopLevelValue("model", model);
        }

        return editor;
    }

    /// <summary>
    /// Resolves the real Codex config file: a user-set <c>CODEX_HOME</c> wins, otherwise
    /// the file falls back to <c>~/.codex/config.toml</c>.
    /// </summary>
    private static string ResolveConfigPath(Func<string, string?> getEnvironmentVariable)
    {
        string? codexHome = getEnvironmentVariable("CODEX_HOME");
        if (!string.IsNullOrWhiteSpace(codexHome))
        {
            return Path.Combine(codexHome, "config.toml");
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".codex",
            "config.toml");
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

    /// <summary>
    /// Runs <c>codex --version</c> and returns its stdout ("codex-cli
    /// 0.180.0"), or null when the probe cannot run: spawn failure,
    /// non-zero exit, or the 10-second bound elapsing. Null means the
    /// version is unknown, which callers treat as pre-0.180.0.
    /// </summary>
    internal static async Task<string?> DetectVersion(CancellationToken cancellationToken)
    {
        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(VersionProbeTimeoutSeconds));

            ProcessConfiguration config = new("codex", "--version")
            {
                OutputRedirection = true,
            };

            BufferedProcessResult result = await CliRun.RunBufferedAsync(config, cancellationToken: timeout.Token)
                .ConfigureAwait(false);
            return result.ExitCode == 0 ? result.StandardOutput : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
