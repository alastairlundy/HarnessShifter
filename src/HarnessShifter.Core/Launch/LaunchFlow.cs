using HarnessShifter.Core.Adapters;
using HarnessShifter.Core.Adapters.Helpers;
using HarnessShifter.Core.Configuration;
using HarnessShifter.Core.Execution.Abstractions;
using HarnessShifter.Core.Launch.Abstractions;
using HarnessShifter.Core.Providers.Abstractions;
using HarnessShifter.Core.Providers.Models;
using HarnessShifter.Core.Settings;
using HarnessShifter.Core.Settings.Security;
using HarnessShifter.Core.Sessions;
using ModelsDotDevSharp;

namespace HarnessShifter.Core.Launch;

/// <summary>
/// The launch pipeline as one concrete module: declarative resolution, refusal
/// folding, key resolution, plan execution, and the restore guarantee. The
/// guarantee is structural, not comment-enforced: one try/finally wraps the
/// configuration-action execution and the run, so every exit path - success,
/// runner fault, config-write fault, cancellation - attempts the restore, and
/// only <c>--persist config</c> opts out. A restore fault folds to
/// <see cref="LaunchFailed"/> with <see cref="LaunchFailureKind.Unexpected"/>
/// (exit 7 upstream) and skips the model and reasoning persists, which run
/// strictly after the try/finally statement.
/// </summary>
/// <remarks>
/// Concrete by design - collaborators come in through the constructor, no
/// interface: adapters keep planning (they never restore, never persist), and
/// this flow executes their plans and interposes the guarantee. Refusals never
/// cross this seam as exceptions; this flow catches
/// <see cref="LaunchRefusalException"/> from an adapter's planning step and
/// folds it into the outcome family.
/// GUI refusals are composed here Core-side rather than in the exe.
/// </remarks>
public sealed class LaunchFlow
{
    private static readonly string NoProviderMessage =
        $"No provider is configured. Run '{ExecutableName.Value} " +
        "provider add <name> --endpoint <url> --protocol <protocol>' to save one, or pass " +
        "--endpoint <url> --protocol <protocol> for a one-off launch.";

    private const string DisambiguationDocsUrl =
        "https://github.com/alastairlundy/HarnessShifter/blob/main/docs/user/configuration.md#models-and-provider-disambiguation";

    private readonly SettingsStore _settingsStore;
    private readonly BackupService _backupService;
    private readonly ILaunchRunner _runner;
    private readonly IReadOnlyList<IHarnessAdapter> _adapters;
    private readonly ISecureKeyStore _keyStore;
    private readonly IGuiInstallDiscovery _installDiscovery;
    private readonly IRunningInstanceDetector _instanceDetector;
    private readonly IConfirmationPrompt _confirmationPrompt;
    private readonly IProtocolEmissionPlanner _emissionPlanner;
    private readonly ITerminalProbe _terminalProbe;
    private readonly CatalogCache _catalogCache;
    private readonly ModelQualifier _modelQualifier;
    private readonly ReasoningOptionsLookup _reasoningOptionsLookup;
    private readonly ReasoningLevelValidator _reasoningValidator;
    private readonly IModelChoicePrompt _modelChoicePrompt;
    private readonly IApiKeyScrubList _apiKeyScrubList;
    private readonly SessionServiceLauncher _sessionServiceLauncher;

    public LaunchFlow(
        SettingsStore settingsStore,
        BackupService backupService,
        ILaunchRunner runner,
        IReadOnlyList<IHarnessAdapter> adapters,
        ISecureKeyStore keyStore,
        IGuiInstallDiscovery installDiscovery,
        IRunningInstanceDetector instanceDetector,
        IConfirmationPrompt confirmationPrompt,
        IProtocolEmissionPlanner emissionPlanner,
        ITerminalProbe terminalProbe,
        CatalogCache catalogCache,
        ModelQualifier modelQualifier,
        ReasoningOptionsLookup reasoningOptionsLookup,
        ReasoningLevelValidator reasoningValidator,
        IModelChoicePrompt modelChoicePrompt,
        IApiKeyScrubList apiKeyScrubList,
        SessionServiceLauncher? sessionServiceLauncher = null)
    {
        _settingsStore = settingsStore;
        _backupService = backupService;
        _runner = runner;
        _adapters = adapters;
        _keyStore = keyStore;
        _installDiscovery = installDiscovery;
        _instanceDetector = instanceDetector;
        _confirmationPrompt = confirmationPrompt;
        _emissionPlanner = emissionPlanner;
        _terminalProbe = terminalProbe;
        _catalogCache = catalogCache;
        _modelQualifier = modelQualifier;
        _reasoningOptionsLookup = reasoningOptionsLookup;
        _reasoningValidator = reasoningValidator;
        _modelChoicePrompt = modelChoicePrompt;
        _apiKeyScrubList = apiKeyScrubList;
        _sessionServiceLauncher = sessionServiceLauncher ?? new SessionServiceLauncher();
    }

    /// <summary>
    /// Executes one launch submission and returns its terminal outcome. The method
    /// captures the working directory from <see cref="Environment.CurrentDirectory"/>
    /// at call time so <see cref="LaunchRequest"/> stays purely declarative.
    /// </summary>
    public async Task<LaunchOutcome> ExecuteAsync(LaunchRequest request, CancellationToken ct = default)
    {
        string workingDirectory = Environment.CurrentDirectory;
        LaunchSession session = new(request, workingDirectory);

        try
        {
            return await ExecuteCoreAsync(session, ct).ConfigureAwait(false);
        }
        catch (UnsupportedSettingsSchemaException ex)
        {
            return new LaunchFailed(LaunchFailureKind.UnsupportedSettingsSchema, ex.Message);
        }
        catch (SecureKeyStoreException ex)
        {
            // The absent-key miss is user-rectifiable and message-complete;
            // every other store failure is an operational credential-store
            // error. Both keep today's raw-message, exit-7 surfacing.
            return new LaunchFailed(
                ex.IsAbsentKey
                    ? LaunchFailureKind.CredentialStoreAbsentKey
                    : LaunchFailureKind.CredentialStoreError,
                ex.Message);
        }
        catch (Exception ex)
        {
            // The terminal fold: any other exception - including a restore
            // fault thrown from the finally - becomes one typed failure. The
            // caller decides surfacing (exit 7 with the "Launch failed:"
            // prefix for this kind).
            return new LaunchFailed(LaunchFailureKind.Unexpected, ex.Message);
        }
    }

    /// <summary>
    /// Runs the pipeline phases in order, stopping at the first refusal.
    /// </summary>
    private async Task<LaunchOutcome> ExecuteCoreAsync(LaunchSession session, CancellationToken ct)
    {
        LaunchOutcome? refusal = await ResolveAndValidateAsync(session, ct).ConfigureAwait(false);
        return refusal ?? await PrepareRunAndPersistAsync(session, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Resolution, harness gate, and the pre-catalog launch checks.
    /// </summary>
    private async Task<LaunchOutcome?> ResolveAndValidateAsync(
        LaunchSession session, CancellationToken ct)
    {
        LaunchOutcome? refusal = await ResolveSettingsAsync(session, ct).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        refusal = await ResolveAdapterAsync(session, ct).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        return ValidateLaunch(session);
    }

    /// <summary>
    /// Catalog, key, plan, and execution - all after the launch checks.
    /// </summary>
    private async Task<LaunchOutcome> PrepareRunAndPersistAsync(
        LaunchSession session, CancellationToken ct)
    {
        LaunchOutcome? refusal = await PrepareModelAsync(session, ct).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        refusal = await ResolveKeyAsync(session, ct).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        refusal = await PlanAsync(session, ct).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        return await RunAndPersistAsync(session, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Per-launch state shared by the pipeline phases. Each phase fills the
    /// fields the next one reads and returns a refusal to stop, or
    /// <see langword="null"/> to continue.
    /// </summary>
    private sealed class LaunchSession
    {
        public LaunchSession(LaunchRequest request, string workingDirectory)
        {
            Request = request;
            WorkingDirectory = workingDirectory;
        }

        public LaunchRequest Request { get; }
        public string WorkingDirectory { get; }
        public string? RequestedLevel { get; set; }
        public IHarnessAdapter Adapter { get; set; } = null!;
        public INonInteractiveLaunchAdapter? NonInteractiveAdapter { get; set; }
        public LaunchResolution? Launch { get; set; }
        public string? ResolvedModel { get; set; }
        public string? ValidatedLevel { get; set; }
        public IReadOnlyList<string>? ModelEffortValues { get; set; }
        public string? ApiKey { get; set; }
        public Provider? SessionProvider { get; set; }
        public long? BufferedOutputCap { get; set; }
        public LaunchPlan Plan { get; set; } = null!;
    }

    /// <summary>
    /// Loads settings, captures the per-run reasoning level and resolves the
    /// provider case. Claude Code's unlisted-model waiver is the one exception
    /// to the guard: its model IDs are never in a provider's curated list.
    /// Junie's blank-model refusal runs ahead of the guard so a whitespace
    /// model is reported as missing even when the provider lists models.
    /// </summary>
    private async Task<LaunchOutcome?> ResolveSettingsAsync(LaunchSession session, CancellationToken ct)
    {
        LauncherSettings settings = await _settingsStore.LoadAsync(ct).ConfigureAwait(false);
        session.BufferedOutputCap = ResolveBufferedOutputCap(settings.MaxCapturedOutputBytes);

        // An explicit per-run value wins even when empty (the validator, not
        // this precedence rule, refuses that), then the saved default, then
        // no level - which leaves the harness's own default alone.
        session.RequestedLevel = session.Request.ReasoningLevel
            ?? (ConfigKeyResolver.Get(settings, "defaultReasoningLevel").Value is { Length: > 0 } saved
                ? saved
                : null);

        Result<IHarnessAdapter> harnessResolution = HarnessLookup.TryResolve(_adapters, session.Request.Harness);
        ProviderResolutionResult resolution = ResolveProviderSettings(
            settings, session, harnessResolution, out LaunchRefused? junieRefusal);
        if (junieRefusal is not null)
        {
            return junieRefusal;
        }

        if (resolution is ProviderResolutionResult.Failed failed)
        {
            return new LaunchRefused(RefusalKindFor(failed.Failure), failed.Message);
        }

        // EmptySettings is success without a provider; the launch-null guard
        // below turns that into the usage refusal.
        session.Launch = resolution switch
        {
            ProviderResolutionResult.Resolved resolved => resolved.Launch,
            ProviderResolutionResult.EmptySettings => null,
            _ => throw new InvalidOperationException(
                $"unexpected resolution variant '{resolution.GetType().Name}'"),
        };
        return null;
    }

    private static ProviderResolutionResult ResolveProviderSettings(
        LauncherSettings settings,
        LaunchSession session,
        Result<IHarnessAdapter> harnessResolution,
        out LaunchRefused? refusal)
    {
        refusal = null;
        ProviderResolutionResult Resolve(bool applyUnlistedModelGuard) =>
            ProviderResolution.Resolve(
                settings,
                session.Request.ProviderName,
                session.Request.Endpoint,
                session.Request.Protocol,
                session.Request.Model,
                applyUnlistedModelGuard);

        if (harnessResolution.Success && IsJunie(harnessResolution.Value))
        {
            // Resolve without the unlisted-model guard first so a blank model
            // reports as missing instead of as an unlisted entry, then apply
            // the guard to every model that is not blank.
            ProviderResolutionResult unguarded = Resolve(applyUnlistedModelGuard: false);
            if (unguarded is ProviderResolutionResult.Resolved resolved)
            {
                if (string.IsNullOrWhiteSpace(ModelOf(resolved.Launch)))
                {
                    refusal = JunieModelMissingRefusal();
                    return unguarded;
                }

                return Resolve(applyUnlistedModelGuard: true);
            }

            return unguarded is ProviderResolutionResult.EmptySettings
                ? unguarded
                : Resolve(applyUnlistedModelGuard: true);
        }

        ProviderResolutionResult resolution = Resolve(applyUnlistedModelGuard: true);
        if (resolution is ProviderResolutionResult.Failed firstFailure
            && firstFailure.Failure == ProviderResolutionFailure.UnlistedModel
            && harnessResolution.Success
            && harnessResolution.Value is ClaudeCodeAdapter)
        {
            return Resolve(applyUnlistedModelGuard: false);
        }

        return resolution;
    }

    private static LaunchRefused JunieModelMissingRefusal() => new(
        LaunchRefusalKind.RequiredModelMissing,
        "Refusing to launch junie: no model was specified. Pass --model <model>, " +
        "or set a provider default model before launching Junie.");

    /// <summary>
    /// Resolves the per-stream capture limit from the stored setting. A value
    /// outside the supported range warns on stderr and uses the default;
    /// neither case refuses the launch. Wrong-typed stored values never arrive
    /// here, since the settings load rejects them first. The flow applies the
    /// resolved value only to non-GUI plans; a GUI launch is unbounded.
    /// </summary>
    private static long? ResolveBufferedOutputCap(long? storedCap)
    {
        if (storedCap is null)
        {
            return ConfigKeyResolver.DefaultMaxCapturedOutputBytes;
        }

        if (storedCap.Value == 0)
        {
            return null;
        }

        const long ceiling = ConfigKeyResolver.MaxCapturedOutputBytesCeiling;
        if (storedCap.Value < 0 || storedCap.Value > ceiling)
        {
            // Hand-edited settings can carry values set-time validation never
            // accepted. The value is not echoed; the launch still runs with a
            // bounded default.
            Console.Error.WriteLine(
                "Warning: Ignoring an invalid configured output cap; using the default.");
            return ConfigKeyResolver.DefaultMaxCapturedOutputBytes;
        }

        return storedCap.Value;
    }

    /// <summary>
    /// Recovers leftover backups, resolves the harness, probes availability,
    /// and applies the misuse and launch-mode gates before any planning.
    /// </summary>
    private async Task<LaunchOutcome?> ResolveAdapterAsync(LaunchSession session, CancellationToken ct)
    {
        await _backupService.SelfHealAsync(ct).ConfigureAwait(false);

        Result<IHarnessAdapter> adapterResult = HarnessLookup.TryResolve(_adapters, session.Request.Harness);
        if (!adapterResult.Success)
        {
            return new LaunchRefused(
                LaunchRefusalKind.UnknownHarness,
                HarnessLookup.UnknownAgentMessage(_adapters, session.Request.Harness));
        }

        IHarnessAdapter adapter = adapterResult.Value;
        session.Adapter = adapter;
        session.NonInteractiveAdapter = adapter as INonInteractiveLaunchAdapter;

        // Kind=Cli probes through its detection command; Kind=Gui asks the OS.
        // An exhausted search is a refusal, and which non-found state it is
        // decides whether install guidance or the probe's cause is shown.
        AvailabilityResult availability;
        if (adapter.Metadata.Kind == HarnessKind.Gui)
        {
            bool discovered = _installDiscovery.Discover(adapter.Metadata.InstanceProcessNames).Found;
            availability = discovered ? AvailabilityResult.Found : AvailabilityResult.Absent;
        }
        else
        {
            availability = await adapter.IsAvailableAsync(ct).ConfigureAwait(false);
        }

        if (availability.Status == AvailabilityStatus.Absent)
        {
            return new LaunchRefused(
                LaunchRefusalKind.HarnessUnavailable,
                AvailabilityMessages.NotInstalled(adapter.Metadata));
        }

        if (availability.Status == AvailabilityStatus.Unknown)
        {
            return new LaunchRefused(
                LaunchRefusalKind.HarnessUnavailable,
                AvailabilityMessages.CheckFailed(adapter.Metadata, availability.Cause));
        }

        // --confirm-running only asserts an answer a GUI harness can collect.
        if (session.Request.ConfirmRunning && adapter.Metadata.Kind == HarnessKind.Cli)
        {
            return new LaunchRefused(
                LaunchRefusalKind.ConfirmUnsupportedForHarness,
                $"Refusing to launch {session.Request.Harness}: --confirm-running confirms an "
                + "already-running GUI application instance, and this harness runs as a "
                + "CLI. Re-run without --confirm-running.");
        }

        return ModeRefusal(adapter, session.NonInteractiveAdapter, session.Request);
    }

    /// <summary>
    /// Protocol support, Anthropic endpoint shape and the resolved model are
    /// checked before any catalog read or configuration write.
    /// </summary>
    private LaunchOutcome? ValidateLaunch(LaunchSession session)
    {
        LaunchResolution? launch = session.Launch;
        if (launch is null)
        {
            return new LaunchRefused(LaunchRefusalKind.NoProvider, NoProviderMessage);
        }

        LaunchRefused? protocolRefusal = ProtocolRefusal(session.Adapter, launch, session.Request.Harness);
        if (protocolRefusal is not null)
        {
            return protocolRefusal;
        }

        LaunchRefused? endpointRefusal = AnthropicEndpointRefusal(session.Adapter, launch, session.Request.Harness);
        if (endpointRefusal is not null)
        {
            return endpointRefusal;
        }

        session.ResolvedModel = ResolveModel(launch, session.Adapter);
        return null;
    }

    /// <summary>Refuses a protocol the chosen harness cannot emit.</summary>
    private static LaunchRefused? ProtocolRefusal(
        IHarnessAdapter adapter, LaunchResolution launch, string harness)
    {
        if (adapter.Metadata.SupportedProtocols.Contains(launch.Protocol))
        {
            return null;
        }

        // The stored entry's name for the provider case, and the "override"
        // spelling for a raw-URL launch.
        string providerName = launch switch
        {
            LaunchResolution.ProviderCase stored => stored.Provider.Name,
            LaunchResolution.AdHocCase => "override",
            _ => throw new InvalidOperationException(
                $"unexpected launch resolution case '{launch.GetType().Name}'"),
        };

        string supported = string.Join(
            ", ",
            adapter.Metadata.SupportedProtocols.Select(ProviderResolution.ProtocolName));
        return new LaunchRefused(
            LaunchRefusalKind.ProtocolNotSupported,
            $"Refusing to launch {harness}: the selected provider's protocol " +
            $"({ProviderResolution.ProtocolName(launch.Protocol)}) is not supported by " +
            $"{adapter.Metadata.Name}, which supports: {supported}. " +
            "Override the launch with --endpoint <provider-url> --protocol <supported-protocol>, " +
            $"or re-point the default provider with '{ExecutableName.Value} provider add " +
            $"{providerName} --endpoint <url> --protocol <supported-protocol>'.");
    }

    /// <summary>
    /// Each harness normalises the base URL differently before appending its
    /// request path; apply that first so a URL the adapter can fix is never
    /// refused. What remains would produce a 404 reported as a bad model.
    /// Static inspection only - nothing is probed.
    /// </summary>
    private static LaunchRefused? AnthropicEndpointRefusal(
        IHarnessAdapter adapter, LaunchResolution launch, string harness)
    {
        if (launch.Protocol != ProtocolKind.Anthropic)
        {
            return null;
        }

        if (IsJunie(adapter))
        {
            return JunieAnthropicEndpointRefusal(adapter, launch, harness);
        }

        bool isClaudeCode = string.Equals(
            adapter.Metadata.CommandName, "claude-code", StringComparison.Ordinal);
        bool isCopilot = string.Equals(
            adapter.Metadata.CommandName, "copilot", StringComparison.Ordinal);
        bool isOpenCode = string.Equals(
            adapter.Metadata.CommandName, "opencode", StringComparison.Ordinal);
        string baseUrl = isClaudeCode
            ? EndpointText.TrimAnthropicAppendedPath(EndpointText.TrimTrailingPathSlash(launch.BaseUri))
            : isCopilot
                ? CopilotCliAdapter.NormalizeBaseUrl(launch.BaseUri, launch.Protocol)
                : isOpenCode
                    ? OpenCodeAdapter.NormalizeBaseUrl(launch.BaseUri, launch.Protocol)
                    : EndpointText.TrimTrailingPathSlash(launch.BaseUri);
        Uri normalizedUri = new(baseUrl, UriKind.Absolute);
        bool appendsMessagesOnly = isCopilot || isOpenCode;
        bool appendedPath = appendsMessagesOnly
            ? EndpointText.HasAppendedMessagesPath(normalizedUri)
            : EndpointText.HasAppendedAnthropicPath(normalizedUri);
        if (!appendedPath)
        {
            return null;
        }

        string appended = appendsMessagesOnly ? "/messages" : "/v1/messages";
        return new LaunchRefused(
            LaunchRefusalKind.AnthropicEndpointShape,
            $"Refusing to launch {harness}: the anthropic endpoint '{baseUrl}' " +
            $"still ends in '{appended}' after removing the path the harness appends. " +
            $"{adapter.Metadata.Name} appends that path itself, so requests would go to " +
            $"'{baseUrl}{appended}' and a 404 can be reported as an unrecognized model. " +
            "Give the base URL without that path, in the provider entry or with " +
            "--endpoint <base-url> --protocol anthropic.");
    }

    /// <summary>
    /// Junie accepts both a base without <c>/v1</c> and a <c>/v1</c> base,
    /// and composes <c>/v1/messages</c> itself. After the adapter removes one
    /// trailing wire path segment, a remaining <c>/messages</c> suffix is
    /// still unrecoverable.
    /// </summary>
    private static LaunchRefused? JunieAnthropicEndpointRefusal(
        IHarnessAdapter adapter, LaunchResolution launch, string harness)
    {
        string baseUrl = JunieAdapter.NormalizeBaseUrl(launch.BaseUri);
        Uri normalizedUri = new(baseUrl, UriKind.Absolute);
        if (!EndpointText.HasAppendedMessagesPath(normalizedUri))
        {
            return null;
        }

        string composedUrl = JunieAdapter.NormalizeEndpoint(
            launch.BaseUri, ProtocolKind.Anthropic);
        return new LaunchRefused(
            LaunchRefusalKind.AnthropicEndpointShape,
            $"Refusing to launch {harness}: the anthropic endpoint '{baseUrl}' " +
            "still ends in '/messages' after removing one trailing wire path segment. " +
            $"{adapter.Metadata.Name} appends the protocol path itself, so requests would go to " +
            $"'{composedUrl}' and a 404 can be reported as an unrecognized model. " +
            "Give the base URL without that path, in the provider entry or with " +
            "--endpoint <base-url> --protocol anthropic.");
    }

    /// <summary>
    /// Model qualification, reasoning validation, and the Junie effort lookup
    /// share one catalog read. A level a harness cannot apply is dropped
    /// before that read; an explicitly empty one is always refused.
    /// </summary>
    private async Task<LaunchOutcome?> PrepareModelAsync(LaunchSession session, CancellationToken ct)
    {
        // The qualifier passes slash-bearing references through, but only the
        // catalog can tell them from a slashed model ID needing a match count.
        bool qualificationNeeded = session.ResolvedModel is not null
                                   && session.Adapter.Metadata.ResolvesModelsInOwnCatalog;
        bool effortLookupNeeded = IsJunie(session.Adapter) && session.ResolvedModel is not null;

        // An explicitly empty level is refused for every harness, including
        // ones with no mechanism: the validator's empty check sits behind the
        // gate below, which would otherwise warn and launch.
        if (session.RequestedLevel is { Length: 0 })
        {
            return new LaunchRefused(
                LaunchRefusalKind.InvalidReasoningLevel,
                ReasoningLevelValidator.EmptyLevelMessage(session.Adapter.Metadata.CommandName));
        }

        bool validationNeeded = session.RequestedLevel is not null
                                && HasReasoningLevelMechanism(session.Adapter, session.Request.Print);
        if (session.RequestedLevel is not null && !validationNeeded)
        {
            Console.Error.WriteLine(
                $"Warning: Reasoning level '{session.RequestedLevel}' is not applied: " +
                $"{session.Adapter.Metadata.Name} has no launch-time mechanism for it in " +
                "this mode. Launching without it.");
        }

        AICatalog? catalog = await ReadModelCatalogAsync(
            qualificationNeeded, validationNeeded, effortLookupNeeded, ct).ConfigureAwait(false);

        if (qualificationNeeded && session.ResolvedModel is not null)
        {
            LaunchOutcome? refusal = await ApplyQualificationAsync(session, catalog, ct).ConfigureAwait(false);
            if (refusal is not null)
            {
                return refusal;
            }
        }

        if (validationNeeded)
        {
            LaunchOutcome? validationRefusal = ValidateReasoningLevel(session, catalog);
            if (validationRefusal is not null)
            {
                return validationRefusal;
            }
        }

        ApplyEffortValues(session, catalog, effortLookupNeeded);
        return null;
    }

    private async Task<AICatalog?> ReadModelCatalogAsync(
        bool qualificationNeeded,
        bool validationNeeded,
        bool effortLookupNeeded,
        CancellationToken ct)
    {
        if (!qualificationNeeded && !validationNeeded && !effortLookupNeeded)
        {
            return null;
        }

        CatalogCacheResult catalogResult = await _catalogCache
            .GetCatalogAsync(ct).ConfigureAwait(false);

        // The qualifier reports a failed fetch itself; when validation or the
        // effort lookup is the reader, this gate prints the degraded warning.
        if (!qualificationNeeded
            && catalogResult.Catalog is null
            && catalogResult.DegradedWarning is not null)
        {
            Console.Error.WriteLine($"Warning: {catalogResult.DegradedWarning}");
        }

        return catalogResult.Catalog;
    }

    private void ApplyEffortValues(
        LaunchSession session, AICatalog? catalog, bool effortLookupNeeded)
    {
        if (!effortLookupNeeded)
        {
            return;
        }

        string modelId = ModelOf(session.Launch!) ?? string.Empty;
        ModelEffortValues effortValues = _reasoningOptionsLookup.Get(modelId, catalog);
        if (effortValues.HasData && effortValues.Values.Count > 0)
        {
            session.ModelEffortValues = effortValues.Values;
        }
    }

    /// <summary>
    /// Replaces the effective model with the qualified reference the adapter
    /// plans from, or warns/stops for the other qualification outcomes. The
    /// pre-qualification name stays in the session for --persist model.
    /// </summary>
    private async Task<LaunchOutcome?> ApplyQualificationAsync(
        LaunchSession session, AICatalog? catalog, CancellationToken ct)
    {
        string bareName = session.ResolvedModel!;
        ModelQualification qualification = _modelQualifier.Qualify(bareName, catalog);

        switch (qualification)
        {
            case ModelQualification.Qualified qualified:
                session.Launch = WithModel(session.Launch!, qualified.Reference);
                break;

            case ModelQualification.Unqualified unqualified:
                Console.Error.WriteLine($"Warning: {unqualified.Warning}");
                break;

            case ModelQualification.Ambiguous ambiguous:
                if (session.Request.NonInteractive || !_terminalProbe.IsInteractiveTerminal)
                {
                    return new LaunchRefused(
                        LaunchRefusalKind.AmbiguousModel,
                        AmbiguousModelMessage(session.Request.Harness, bareName, ambiguous.Candidates));
                }

                string chosen = await _modelChoicePrompt.PickAsync(
                    $"Model '{bareName}' matches several harness-side providers. Select one:",
                    ambiguous.Candidates, ct).ConfigureAwait(false);
                session.Launch = WithModel(session.Launch!, chosen);
                break;

            default:
                throw new InvalidOperationException(
                    $"unexpected qualification variant '{qualification.GetType().Name}'");
        }

        return null;
    }

    /// <summary>
    /// Validates the level against the qualified model the adapter will plan
    /// from, using the one catalog snapshot already read this launch.
    /// </summary>
    private LaunchOutcome? ValidateReasoningLevel(LaunchSession session, AICatalog? catalog)
    {
        string modelId = ModelOf(session.Launch!) ?? string.Empty;
        ModelEffortValues effortValues = _reasoningOptionsLookup.Get(modelId, catalog);
        (bool attributionDetermined, bool attributedToOpenAI, bool attributedToAnthropic) =
            ModelAttribution.Resolve(modelId, catalog);
        ReasoningValidationInput validationInput = new(
            session.Adapter.Metadata.CommandName,
            modelId,
            attributedToOpenAI,
            attributedToAnthropic,
            effortValues.Values,
            session.RequestedLevel!,
            attributionDetermined);

        ReasoningValidationOutcome validation = _reasoningValidator.Validate(validationInput);
        switch (validation)
        {
            case ReasoningValidationOutcome.Refused refused:
                return new LaunchRefused(LaunchRefusalKind.InvalidReasoningLevel, refused.Message);

            case ReasoningValidationOutcome.Warned warned:
                Console.Error.WriteLine($"Warning: {warned.Message}");
                break;

            case ReasoningValidationOutcome.Accepted:
                break;

            default:
                throw new InvalidOperationException(
                    $"unexpected validation outcome '{validation.GetType().Name}'");
        }

        session.ValidatedLevel = session.RequestedLevel;
        return null;
    }

    /// <summary>
    /// Resolves the launch-scoped secret, then lets the wizard's collected key
    /// fill a gap on this copy only - never on the stored provider entry.
    /// </summary>
    private async Task<LaunchOutcome?> ResolveKeyAsync(LaunchSession session, CancellationToken ct)
    {
        string? apiKey;
        switch (session.Launch)
        {
            case LaunchResolution.ProviderCase providerCase:
                Provider resolvedProvider = await ProviderKeyResolver
                    .ResolveAsync(providerCase.Provider, _keyStore, ct)
                    .ConfigureAwait(false);
                apiKey = resolvedProvider.ApiKey;
                session.SessionProvider = resolvedProvider;
                break;

            case LaunchResolution.AdHocCase:
                apiKey = null;
                break;

            default:
                throw new InvalidOperationException(
                    $"unexpected launch resolution case '{session.Launch!.GetType().Name}'");
        }

        if (!string.IsNullOrEmpty(session.Request.SessionKey))
        {
            apiKey = session.Request.SessionKey;
        }

        session.ApiKey = apiKey;
        return null;
    }

    /// <summary>
    /// Applies the GUI-only gates, builds the adapter payload and plan, then
    /// restricts the plan to declared surfaces and scrubs ambient key values.
    /// A stored provider that names a session header starts the session
    /// service here, before any configuration write or harness spawn.
    /// An adapter refusal before any write folds into a typed refusal.
    /// </summary>
    private async Task<LaunchOutcome?> PlanAsync(LaunchSession session, CancellationToken ct)
    {
        if (session.Adapter.Metadata.Kind == HarnessKind.Gui)
        {
            LaunchRefused? unconfirmed = await ConfirmRunningInstanceAsync(
                session.Adapter, session.Request, ct).ConfigureAwait(false);
            if (unconfirmed is not null)
            {
                return unconfirmed;
            }

            LaunchRefused? surfaceRefusal = DeclaredSurfaceRefusal(
                session.Adapter, session.Request, session.ApiKey);
            if (surfaceRefusal is not null)
            {
                return surfaceRefusal;
            }
        }

        ResolvedLaunch payload = new(
            session.Launch!, session.ApiKey, session.WorkingDirectory, _emissionPlanner,
            session.ValidatedLevel, session.ModelEffortValues);

        LaunchPlan plan;
        try
        {
            // Print planning goes through the capability the mode gate already
            // proved present: the adapter places the prompt in its one-shot mode.
            plan = session.Request.Print
                ? await session.NonInteractiveAdapter!.PlanNonInteractiveAsync(
                    payload, session.Request.PrintPrompt!, ct).ConfigureAwait(false)
                : await session.Adapter.PlanLaunchAsync(payload, ct).ConfigureAwait(false);
        }
        catch (LaunchRefusalException ex)
        {
            return new LaunchRefused(LaunchRefusalKind.ProviderBlockConflict, ex.Message);
        }

        if (session.Adapter.Metadata.Kind == HarnessKind.Gui)
        {
            plan = FilterToDeclaredSurfaces(plan, session.Adapter.Metadata.SupportedSurfaces);
        }

        if (session.Request.CleanEnv)
        {
            plan = ScrubEnvironment(plan, _apiKeyScrubList);
        }

        session.Plan = plan with
        {
            // The cap governs CLI harness capture only; a GUI launch is
            // exempt and unbounded.
            BufferedOutputCap = session.Adapter.Metadata.Kind == HarnessKind.Gui
                ? null
                : session.BufferedOutputCap,
        };
        await StartSessionServiceIfRequestedAsync(session, ct).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// Starts the session service when the resolved stored provider names a
    /// session header. An invalid stored name is ignored with a warning, and
    /// a service that cannot start warns without failing the launch. No
    /// harness sends requests to the decision endpoint in this release, so
    /// the output says so instead of implying the header is in use.
    /// </summary>
    private async Task StartSessionServiceIfRequestedAsync(LaunchSession session, CancellationToken ct)
    {
        if (session.SessionProvider?.SessionHeader is not { Length: > 0 } sessionHeader)
        {
            return;
        }

        if (!SessionHeaderValidator.IsValid(sessionHeader))
        {
            // Stored settings are hand-editable, so the config-set
            // validation cannot be assumed here. An invalid name is
            // ignored (never echoed back: it could carry newlines).
            await Console.Error.WriteLineAsync(
                "Ignoring invalid configured session header name; continuing without it.")
                .ConfigureAwait(false);
            return;
        }

        bool running = await _sessionServiceLauncher.EnsureRunningAsync(ct).ConfigureAwait(false);
        if (running)
        {
            await Console.Error.WriteLineAsync(
                $"Session service base URL: {_sessionServiceLauncher.BaseUri}").ConfigureAwait(false);
            await Console.Error.WriteLineAsync(
                $"Session header name: {sessionHeader}").ConfigureAwait(false);
            await Console.Error.WriteLineAsync(
                "Harness-side session consultation is future work; this launch does not send the header.")
                .ConfigureAwait(false);
        }
        else
        {
            await Console.Error.WriteLineAsync(
                $"Session service could not be started at {_sessionServiceLauncher.BaseUri}; " +
                "continuing without it.")
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Executes the plan under the structural restore guarantee: every exit
    /// path from config writes and the run attempts the restore, and only
    /// --persist config opts out. Persists run strictly after the finally.
    /// </summary>
    private async Task<LaunchOutcome> RunAndPersistAsync(LaunchSession session, CancellationToken ct)
    {
        bool persistConfig = session.Request.Persist.Contains("config", StringComparer.OrdinalIgnoreCase);

        // A GUI launch that persists its config applies the writes and returns
        // at handoff; every other launch blocks on the harness and restores
        // after the child exits exactly as a CLI launch does.
        bool detached = session.Adapter.Metadata.Kind == HarnessKind.Gui && persistConfig;
        CompletedPayload completed;
        try
        {
            foreach (ConfigurationAction action in session.Plan.ConfigurationActions)
            {
                await ExecuteConfigurationActionAsync(action, ct).ConfigureAwait(false);
            }

            if (detached)
            {
                completed = new CompletedPayload.HandedOff(_runner.Handoff(session.Plan));
            }
            else
            {
                // GUI and print runs have no timeout (a GUI session outlives
                // the library's two-minute bound; a one-shot agent run may
                // too). An interactive CLI run hands over the terminal.
                Task<int> blockingRun = session.Adapter.Metadata.Kind == HarnessKind.Gui
                                        || session.Request.Print
                    ? _runner.RunWithoutTimeoutAsync(session.Plan, ct)
                    : _runner.RunInteractiveAsync(session.Plan, ct);

                completed = new CompletedPayload.ExitStatus(
                    await blockingRun.ConfigureAwait(false));
            }
        }
        finally
        {
            await _backupService.RestoreOnExitAsync(persistConfig, ct).ConfigureAwait(false);
        }

        // Persist after run and restore: a restore fault in the finally lands
        // in the terminal fold, so no model is saved onto a launch whose
        // configuration could not be restored.
        if (session.Request.Persist.Contains("model", StringComparer.OrdinalIgnoreCase)
            && session.ResolvedModel is not null
            && session.Launch is LaunchResolution.ProviderCase selected)
        {
            await PersistDefaultModel(selected.Provider.Name, session.ResolvedModel, ct)
                .ConfigureAwait(true);
        }

        if (session.Request.Persist.Contains("reasoning", StringComparer.OrdinalIgnoreCase)
            && session.Request.ReasoningLevel is { Length: > 0 })
        {
            await PersistDefaultReasoningLevel(session.Request.ReasoningLevel, ct)
                .ConfigureAwait(true);
        }

        return new LaunchCompleted(completed);
    }
    private static LaunchRefusalKind RefusalKindFor(ProviderResolutionFailure failure) => failure switch
    {
        ProviderResolutionFailure.UnknownProviderName => LaunchRefusalKind.UnknownProviderName,
        ProviderResolutionFailure.DanglingDefaultProvider => LaunchRefusalKind.DanglingDefaultProvider,
        ProviderResolutionFailure.AbsentDefaultProvider => LaunchRefusalKind.AbsentDefaultProvider,
        ProviderResolutionFailure.ProtocolWithoutEndpoint => LaunchRefusalKind.ProtocolWithoutEndpoint,
        ProviderResolutionFailure.EndpointWithoutProtocol => LaunchRefusalKind.EndpointWithoutProtocol,
        ProviderResolutionFailure.InvalidEndpoint => LaunchRefusalKind.InvalidEndpoint,
        ProviderResolutionFailure.InvalidProtocol => LaunchRefusalKind.InvalidProtocol,
        ProviderResolutionFailure.UnlistedModel => LaunchRefusalKind.UnlistedModel,
        _ => throw new InvalidOperationException($"unexpected resolution failure '{failure}'"),
    };

    /// <summary>
    /// The mode gate for one launch: <c>-p/--print</c> needs a harness with
    /// a non-interactive mode and a non-whitespace prompt to run with, and
    /// without it an interactive CLI launch needs this process to be
    /// attached to a terminal on both stdin and stdout. A GUI launch is
    /// exempt from the terminal half - it hands off or blocks headlessly -
    /// but never from the print half: a GUI application has no one-shot
    /// mode either.
    /// </summary>
    /// <returns>The refusal to stop with, or <c>null</c> to proceed.</returns>
    private LaunchRefused? ModeRefusal(
        IHarnessAdapter adapter,
        INonInteractiveLaunchAdapter? nonInteractiveAdapter,
        LaunchRequest request)
    {
        if (request.Print)
        {
            if (nonInteractiveAdapter is null)
            {
                string capability = adapter.Metadata.Kind == HarnessKind.Gui
                    ? $"{adapter.Metadata.Name} is a GUI application and has no "
                      + "non-interactive mode"
                    : $"{adapter.Metadata.Name} has no non-interactive mode the "
                      + "launcher knows how to drive";
                return new LaunchRefused(
                    LaunchRefusalKind.PrintUnsupportedForHarness,
                    $"Refusing to launch {request.Harness}: -p/--print asks for a "
                    + $"one-shot non-interactive run, but {capability}. Re-run without "
                    + "-p/--print to launch it normally.");
            }

            if (string.IsNullOrWhiteSpace(request.PrintPrompt))
            {
                return new LaunchRefused(
                    LaunchRefusalKind.PrintPromptMissing,
                    $"Refusing to launch {request.Harness}: -p/--print needs a prompt. "
                    + "Pass one as an argument (-p \"<prompt>\") or pipe one on stdin "
                    + $"(echo \"...\" | {ExecutableName.Value} launch {request.Harness} -p).");
            }

            return null;
        }

        if (adapter.Metadata.Kind == HarnessKind.Cli && !_terminalProbe.IsInteractiveTerminal)
        {
            return new LaunchRefused(
                LaunchRefusalKind.TerminalRequired,
                $"Refusing to launch {request.Harness}: this harness runs as an "
                + "interactive terminal session, but this launch has no terminal - "
                + "stdin or stdout is redirected or piped. Run HarnessShifter from a "
                + "real terminal, or pass -p/--print \"<prompt>\" for a one-shot "
                + "non-interactive run.");
        }

        return null;
    }

    /// <summary>
    /// The live-instance confirmation chain for a Kind=Gui launch: a
    /// detected instance asks through the injected prompt, the request's
    /// scripted override skips that prompt in every context, and a decline -
    /// or a prompt nothing could answer - stops as
    /// <see cref="LaunchRefusalKind.RunningInstanceUnconfirmed"/> with its
    /// message composed here.
    /// </summary>
    /// <returns>The refusal to stop with, or <c>null</c> to proceed.</returns>
    private async Task<LaunchRefused?> ConfirmRunningInstanceAsync(
        IHarnessAdapter adapter,
        LaunchRequest request,
        CancellationToken cancellationToken)
    {
        bool found = _instanceDetector.DetectRunningInstances(
            adapter.Metadata.InstanceProcessNames).Found;
        if (!found || request.ConfirmRunning)
        {
            // No live instance, or the caller already asserted the answer
            // the prompt would have collected.
            return null;
        }

        string prompt =
            $"{adapter.Metadata.Name} is already running. Launching now applies configuration "
            + "to an application that is open, which the running instance may overwrite or "
            + "ignore. Proceed anyway? [y/N]";

        bool confirmed = await _confirmationPrompt.ConfirmAsync(prompt, cancellationToken)
            .ConfigureAwait(false);
        if (confirmed)
        {
            return null;
        }

        return new LaunchRefused(
            LaunchRefusalKind.RunningInstanceUnconfirmed,
            $"Refusing to launch {adapter.Metadata.Name}: an instance is already running and "
            + "the launch was not confirmed. Close the application first, or re-run with "
            + "--confirm-running to launch while it is open.");
    }

    /// <summary>
    /// The declared-surface capability gate for a Kind=Gui launch: what this
    /// launch asks to deliver must go on a surface the harness declares.
    /// The launcher delivers key material only as environment variables on the
    /// child process and never writes it to disk, so a key against a harness
    /// without that surface refuses, as does a backend or model override against a
    /// harness declaring no surface at all. A launch that asks for neither
    /// never produces this refusal.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="apiKey">
    /// The launch-scoped resolved secret, if this launch carries one.
    /// </param>
    /// <param name="adapter"></param>
    /// <returns>The refusal to stop with, or <see langword="null"/> to proceed.</returns>
    private static LaunchRefused? DeclaredSurfaceRefusal(
        IHarnessAdapter adapter,
        LaunchRequest request,
        string? apiKey)
    {
        IReadOnlySet<ConfigurationSurface> surfaces = adapter.Metadata.SupportedSurfaces;
        string name = adapter.Metadata.Name;

        if (!string.IsNullOrEmpty(apiKey)
            && !surfaces.Contains(ConfigurationSurface.Environment))
        {
            return new LaunchRefused(
                LaunchRefusalKind.GuiProviderUnsupported,
                $"Refusing to launch {name}: this launch carries a saved API key, but the "
                + "harness declares no environment surface to receive it. Keys go on child "
                + "process environment variables only, and the launcher never writes key "
                + "material to a configuration file. Launch this harness with a key-free "
                + "provider, or use a harness that accepts environment configuration.");
        }

        bool backendOverride = request.ProviderName is not null
                               || request.Endpoint is not null
                               || request.Protocol is not null;
        if ((backendOverride || request.Model is not null) && surfaces.Count == 0)
        {
            return new LaunchRefused(
                LaunchRefusalKind.GuiProviderUnsupported,
                $"Refusing to launch {name}: a provider or model override was requested, but "
                + "the harness declares no configuration surface that could carry it, so "
                + "the override could never reach the application. Launch this harness "
                + "without provider or model overrides.");
        }

        return null;
    }

    /// <summary>
    /// Restricts a GUI plan's configuration actions to the surfaces the
    /// harness declares: file writes need <see cref="ConfigurationSurface.Files"/>,
    /// flag actions need <see cref="ConfigurationSurface.Flags"/>. The method
    /// drops an action on an undeclared surface rather than executing it, so a
    /// plan can never configure through a mechanism the harness does not support.
    /// </summary>
    private static LaunchPlan FilterToDeclaredSurfaces(
        LaunchPlan plan,
        IReadOnlySet<ConfigurationSurface> surfaces)
    {
        IReadOnlyList<ConfigurationAction> actions = plan.ConfigurationActions
            .Where(action => action switch
            {
                ConfigFileWriteAction => surfaces.Contains(ConfigurationSurface.Files),
                CliArgumentAction => surfaces.Contains(ConfigurationSurface.Flags),
                _ => throw new InvalidOperationException(
                    $"unexpected configuration action variant '{action.GetType().Name}'"),
            })
            .ToArray();

        return plan with { ConfigurationActions = actions };
    }

    /// <summary>
    /// Replaces the plan's process with one whose environment carries a
    /// removal entry for every curated API-key variable the plan does not
    /// itself supply. CliInvoke reads a null value as "remove from the
    /// child's environment". The method adds the entries rather than leaving
    /// them out, because an absent key would inherit the ambient value.
    /// Values the plan carries - the resolved provider's key among them -
    /// survive, so the chosen provider keeps the credential this launch
    /// resolved for it; the scrub removes ambient credentials only. Only
    /// this plan copy changes.
    /// </summary>
    private static LaunchPlan ScrubEnvironment(LaunchPlan plan, IApiKeyScrubList scrubList)
    {
        Dictionary<string, string?> environment = new(
            plan.Process.EnvironmentVariables, StringComparer.Ordinal);

        // The plan's dictionary is Ordinal, but the platform's variable
        // names are not on Unix: on Windows two spellings of one name would
        // collapse in ProcessStartInfo.Environment with an unspecified
        // winner, so the supply check runs under the same platform rule the
        // scrub list matches with. A name the plan supplies never gets a
        // removal entry, so a differently-cased value cannot end up beside
        // one.
        StringComparer nameComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

        foreach (string name in scrubList.VariableNames)
        {
            if (!environment.Keys.Any(key => nameComparer.Equals(key, name)))
            {
                environment[name] = null;
            }
        }

        ProcessConfiguration process = new(plan.Process.TargetFilePath)
        {
            RequiresAdministrator = plan.Process.RequiresAdministrator,
            WorkingDirectoryPath = plan.Process.WorkingDirectoryPath,
            Arguments = plan.Process.Arguments,
            ArgumentList = plan.Process.ArgumentList,
            WindowCreation = plan.Process.WindowCreation,
            EnvironmentVariables = environment,
            Credential = plan.Process.Credential,
            UseShellExecution = plan.Process.UseShellExecution,
            StandardInput = plan.Process.StandardInput,
            RedirectStandardInput = plan.Process.RedirectStandardInput,
            OutputRedirection = plan.Process.OutputRedirection,
            ResourcePolicy = plan.Process.ResourcePolicy,
            StandardInputEncoding = plan.Process.StandardInputEncoding,
            StandardOutputEncoding = plan.Process.StandardOutputEncoding,
            StandardErrorEncoding = plan.Process.StandardErrorEncoding,
        };

        return plan with { Process = process };
    }

    /// <summary>
    /// Picks the model for this launch: the case's effective model - the
    /// resolution layer already applied <c>--model</c> over the stored
    /// default before the family was built, so both cases carry the value
    /// this launch runs with.
    /// </summary>
    /// <remarks>
    /// The method ignores <c>--persist</c> by design. Whether the model is
    /// saved is decided after the child process exits, not here, so this takes
    /// only what model resolution actually needs. This is also where the flow
    /// warns about a missing required model for harnesses that can still
    /// launch without one. Junie is excluded because settings resolution
    /// refuses its model-less launches.
    /// </remarks>
    private static string? ResolveModel(LaunchResolution launch, IHarnessAdapter adapter)
    {
        string? resolvedModel = ModelOf(launch);

        if (adapter.Metadata.RequiresModel && resolvedModel is null && !IsJunie(adapter))
        {
            Console.Error.WriteLine($"Warning: {adapter.Metadata.Name} requires a model but none was specified. Launching anyway.");
        }

        return resolvedModel;
    }

    private static bool IsJunie(IHarnessAdapter adapter) =>
        string.Equals(adapter.Metadata.CommandName, "junie", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The effective model of either resolved case: the one the adapter will
    /// plan from, whether the launch is stored or ad-hoc. Validation reads
    /// this after qualification so it sees the same reference the harness
    /// receives.
    /// </summary>
    private static string? ModelOf(LaunchResolution launch) => launch switch
    {
        LaunchResolution.ProviderCase stored => stored.Model,
        LaunchResolution.AdHocCase adHoc => adHoc.Model,
        _ => throw new InvalidOperationException(
            $"unexpected launch resolution case '{launch.GetType().Name}'"),
    };

    /// <summary>
    /// The launch-time mechanisms are per harness and per mode: a GUI app has
    /// none, and Kilo and OpenCode only accept a variant on their one-shot run
    /// command. Every other CLI harness carries a standalone flag in both
    /// modes. Shared with the wizard, which asks the same question for its
    /// interactive (never print) launch so the two paths cannot drift.
    /// </summary>
    public static bool HasReasoningLevelMechanism(IHarnessAdapter adapter, bool print)
    {
        if (adapter.Metadata.Kind == HarnessKind.Gui)
        {
            return false;
        }

        string command = adapter.Metadata.CommandName;
        bool runOnly = string.Equals(command, "kilo", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(command, "opencode", StringComparison.OrdinalIgnoreCase);
        return !runOnly || print;
    }

    /// <summary>
    /// Rebuilds the resolved launch with <paramref name="model"/> replacing its
    /// effective model. The qualification step needs the adapter to plan from
    /// the qualified reference without changing the provider, endpoint or
    /// protocol the earlier resolution already decided.
    /// </summary>
    private static LaunchResolution WithModel(LaunchResolution launch, string model) =>
        launch switch
        {
            LaunchResolution.ProviderCase stored =>
                new LaunchResolution.ProviderCase(stored.Provider, model, stored.Protocol),
            LaunchResolution.AdHocCase adHoc =>
                new LaunchResolution.AdHocCase(adHoc.BaseUri, adHoc.Protocol, model),
            _ => throw new InvalidOperationException(
                $"unexpected launch resolution case '{launch.GetType().Name}'"),
        };

    /// <summary>
    /// The non-interactive ambiguity refusal: the provider-qualified matches
    /// the user can re-run with, plus the docs pointer that explains the
    /// pick and the flag that forced this path.
    /// </summary>
    private static string AmbiguousModelMessage(
        string harness, string bareName, IReadOnlyList<string> candidates)
    {
        string matches = string.Join(", ", candidates);
        return $"Refusing to launch {harness}: model '{bareName}' matches several " +
               $"harness-side providers in the models.dev catalog: {matches}. " +
               "Re-run with one of these provider-qualified references, or run " +
               "in a terminal without --non-interactive to pick interactively. " +
               $"See {DisambiguationDocsUrl} for details.";
    }

    private async Task ExecuteConfigurationActionAsync(ConfigurationAction action, CancellationToken cancellationToken)
    {
        switch (action)
        {
            case ConfigFileWriteAction fileWrite:
                string? directory = Path.GetDirectoryName(fileWrite.TargetPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                // Backup before write: the finally's restore (or SelfHealAsync
                // after a crash) replays the marker.
                await _backupService.BackupAsync(fileWrite.TargetPath, cancellationToken).ConfigureAwait(false);
                await File.WriteAllTextAsync(fileWrite.TargetPath, fileWrite.Content, cancellationToken).ConfigureAwait(false);
                break;

            case CliArgumentAction:
                break;
        }
    }

    private async Task PersistDefaultModel(string providerName, string model, CancellationToken ct)
    {
        // UpdateAsync reloads settings and saves under one lock. A harness
        // session can outlast concurrent config or provider commands.
        // Reloading after the run keeps changes made during it. The lock
        // also prevents this write from overwriting a change made after
        // the reload, such as a new capture cap. Persist
        // onto the stored entry by name only, so per-launch field overrides
        // (--endpoint/--protocol/--model layering) never go back into
        // settings and a --provider launch never re-points DefaultProvider.
        // Only the provider case calls this. An ad-hoc launch has no stored
        // entry to persist onto and never reaches this method.
        await _settingsStore.UpdateAsync(current =>
        {
            int index = ConfigKeyResolver.IndexOfProvider(current.Providers, providerName);
            if (index < 0)
            {
                return null;
            }

            current.Providers[index] = current.Providers[index] with { DefaultModel = model };
            return current;
        }, ct).ConfigureAwait(true);
    }

    /// <summary>
    /// Writes the launcher-wide reasoning default through the same typed-key
    /// setter the config verb uses, so both write paths share one validation
    /// and one on-disk shape. UpdateAsync reloads settings under the lock
    /// before saving, which keeps concurrent writes made during the harness
    /// run and writes committed after that reload. Only this one field
    /// changes. No backup marker is recorded, matching the other settings
    /// write paths rather than the harness config actions the restore covers.
    /// </summary>
    private async Task PersistDefaultReasoningLevel(string level, CancellationToken ct)
    {
        await _settingsStore.UpdateAsync(current =>
        {
            ConfigKeyResult written = ConfigKeyResolver.Set(current, "defaultReasoningLevel", level);
            return written.IsSuccess ? written.Settings : null;
        }, ct).ConfigureAwait(true);
    }
}