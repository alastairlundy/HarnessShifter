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
        "https://github.com/alastairlundy/harness-shifter#models-and-provider-disambiguation";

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

        try
        {
            LauncherSettings settings = await _settingsStore.LoadAsync(ct).ConfigureAwait(false);

            // One level per launch: an explicit per-run value wins even when
            // it is empty (the validator, not this precedence rule, refuses
            // that), then the saved default, then no level - which leaves
            // the harness's own default alone. Nothing here mutates settings.
            string? requestedLevel = request.ReasoningLevel
                ?? (ConfigKeyResolver.Get(settings, "defaultReasoningLevel").Value is { Length: > 0 } saved
                    ? saved
                    : null);

            // Claude Code accepts arbitrary gateway model IDs that are never
            // part of a provider's curated list, so the unlisted-model guard
            // is waived for it: an unfamiliar model must still launch.
            ProviderResolutionResult resolution = ProviderResolution.Resolve(
                settings,
                request.ProviderName,
                request.Endpoint,
                request.Protocol,
                request.Model);

            if (resolution is ProviderResolutionResult.Failed firstFailure
                && firstFailure.Failure == ProviderResolutionFailure.UnlistedModel)
            {
                Result<IHarnessAdapter> guardAdapter = HarnessLookup.TryResolve(_adapters, request.Harness);
                if (guardAdapter.Success && guardAdapter.Value is ClaudeCodeAdapter)
                {
                    resolution = ProviderResolution.Resolve(
                        settings,
                        request.ProviderName,
                        request.Endpoint,
                        request.Protocol,
                        request.Model,
                        applyUnlistedModelGuard: false);
                }
            }

            if (resolution is ProviderResolutionResult.Failed failed)
            {
                return new LaunchRefused(RefusalKindFor(failed.Failure), failed.Message);
            }

            // Resolved carries its launch case non-null; EmptySettings is the
            // success-without-a-provider variant and falls through to the
            // usage-error guard below. The family itself travels on to the
            // adapter payload - the transitional bridge that synthesized a
            // stored-looking provider for the ad-hoc case is gone, so a
            // raw-URL launch reaches the adapter as the keyless case it is.
            LaunchResolution? launch = resolution switch
            {
                ProviderResolutionResult.Resolved resolved => resolved.Launch,
                ProviderResolutionResult.EmptySettings => null,
                _ => throw new InvalidOperationException(
                    $"unexpected resolution variant '{resolution.GetType().Name}'"),
            };

            await _backupService.SelfHealAsync(ct).ConfigureAwait(false);

            Result<IHarnessAdapter> adapterResult = HarnessLookup.TryResolve(_adapters, request.Harness);
            if (!adapterResult.Success)
            {
                return new LaunchRefused(
                    LaunchRefusalKind.UnknownHarness,
                    HarnessLookup.UnknownAgentMessage(_adapters, request.Harness));
            }

            IHarnessAdapter adapter = adapterResult.Value;

            // Availability takes the Kind's own mechanism: Kind=Cli keeps
            // the detection-command probe, Kind=Gui asks the operating
            // system through discovery. An exhausted search is a
            // HarnessUnavailable refusal, never a crash - and which of the
            // two non-found states it is decides the message: a probe that
            // ran and found nothing carries the install guidance, while a
            // probe that could not run carries what went wrong, because it
            // never established that the harness is missing.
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

            // Misuse check, before anything is resolved for it:
            // --confirm-running asserts the answer to a live-instance
            // confirmation only a GUI harness has.
            if (request.ConfirmRunning && adapter.Metadata.Kind == HarnessKind.Cli)
            {
                return new LaunchRefused(
                    LaunchRefusalKind.ConfirmUnsupportedForHarness,
                    $"Refusing to launch {request.Harness}: --confirm-running confirms an "
                    + "already-running GUI application instance, and this harness runs as a "
                    + "CLI. Re-run without --confirm-running.");
            }

            // How this launch runs is decided before anything else is resolved
            // for it. Two modes: -p/--print is a one-shot non-interactive
            // run and needs a harness that has one plus a prompt to run
            // with; without it a CLI harness runs as an interactive
            // terminal session, which is only possible while this process is
            // attached to a terminal. A piped/CI context would hand the
            // child handles nobody can read - a TUI would render into them
            // invisibly, and a harness that detects the difference (Claude
            // Code reads a non-TTY stdout as print mode) would refuse with a
            // confusing error of its own.
            INonInteractiveLaunchAdapter? nonInteractiveAdapter =
                adapter as INonInteractiveLaunchAdapter;

            LaunchRefused? modeRefusal = ModeRefusal(adapter, nonInteractiveAdapter, request);
            if (modeRefusal is not null)
            {
                return modeRefusal;
            }

            // A successful resolution can still carry no launch at all: empty
            // settings with no --endpoint/--protocol override. Adapters plan
            // from a resolved case, so refuse here with a readable message
            // instead of NRE-ing inside PlanLaunchAsync. This is a usage
            // error, not an internal fault: nothing is corrupt and nothing
            // threw.
            if (launch is null)
            {
                return new LaunchRefused(LaunchRefusalKind.NoProvider, NoProviderMessage);
            }

            // Fail before any configuration action when the resolved
            // protocol is not supported by the chosen harness.
            if (!adapter.Metadata.SupportedProtocols.Contains(launch.Protocol))
            {
                // The refusal prose quotes a provider name: the stored
                // entry's name for the provider case, and the "override"
                // spelling today's synthesised bridge printed for a
                // raw-URL launch for the ad-hoc case.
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
                    $"Refusing to launch {request.Harness}: the selected provider's protocol " +
                    $"({ProviderResolution.ProtocolName(launch.Protocol)}) is not supported by " +
                    $"{adapter.Metadata.Name}, which supports: {supported}. " +
                    "Override the launch with --endpoint <provider-url> --protocol <supported-protocol>, " +
                    $"or re-point the default provider with '{ExecutableName.Value} provider add " +
                    $"{providerName} --endpoint <url> --protocol <supported-protocol>'.");
            }

            // Anthropic-style harnesses append a request path to the base URL.
            // Claude Code de-duplicates a trailing /v1/messages or /v1; Copilot
            // and OpenCode append only /messages (so a trailing /v1 is a valid
            // base for them) and both expand an opencode.ai service root.
            // Apply each harness's normalisation before this check, so a base
            // the adapter can fix is never refused. What remains is
            // unrecoverable: launching it would produce a 404 reported as an
            // unrecognized model, sending the user to --model instead of the
            // endpoint. Refuse before any spawn. This is static URL
            // inspection: nothing is probed.
            if (launch.Protocol == ProtocolKind.Anthropic)
            {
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
                if (appendedPath)
                {
                    string appended = appendsMessagesOnly ? "/messages" : "/v1/messages";
                    return new LaunchRefused(
                        LaunchRefusalKind.AnthropicEndpointShape,
                        $"Refusing to launch {request.Harness}: the anthropic endpoint '{baseUrl}' " +
                        $"still ends in '{appended}' after removing the path the harness appends. " +
                        $"{adapter.Metadata.Name} appends that path itself, so requests would go to " +
                        $"'{baseUrl}{appended}' and a 404 can be reported as an unrecognized model. " +
                        "Give the base URL without that path, in the provider entry or with " +
                        "--endpoint <base-url> --protocol anthropic.");
                }
            }

            string? resolvedModel = ResolveModel(launch, adapter);

            // Qualification belongs between model resolution and the plan
            // build, and only for harnesses that resolve model references in
            // their own multi-provider catalog (today: pi). Adapters that
            // synthesize their own `providerId/model` reference (OpenCode,
            // Kilo) stay out, or their reference would be qualified twice.
            // `resolvedModel` deliberately stays the pre-qualification name:
            // --persist model saves what the user typed, and the bare name is
            // what both the saved model list and the catalog layer match on
            // next launch.
            // The lookup runs for slash-bearing references too: the qualifier
            // passes a provider-scoped one through, but only the catalog can
            // tell that apart from a slashed model ID that needs the match
            // count - so no reference skips the lookup.
            bool qualificationNeeded = resolvedModel is not null
                                       && adapter.Metadata.ResolvesModelsInOwnCatalog;

            // An explicitly empty level is refused for every harness,
            // including ones with no launch-time mechanism: the validator's
            // empty check sits behind the gate below, so without this it
            // would warn and launch instead of refusing.
            if (requestedLevel is { Length: 0 })
            {
                return new LaunchRefused(
                    LaunchRefusalKind.InvalidReasoningLevel,
                    ReasoningLevelValidator.EmptyLevelMessage(adapter.Metadata.CommandName));
            }

            // A level a harness cannot apply is dropped before any catalog
            // read. Validating it could only warn or refuse on a value the
            // launcher discards anyway, so the fetch would buy nothing.
            bool validationNeeded = requestedLevel is not null
                                    && HasReasoningLevelMechanism(adapter, request.Print);

            if (requestedLevel is not null && !validationNeeded)
            {
                Console.Error.WriteLine(
                    $"Warning: Reasoning level '{requestedLevel}' is not applied: " +
                    $"{adapter.Metadata.Name} has no launch-time mechanism for it in " +
                    "this mode. Launching without it.");
            }

            // Qualification and reasoning-level validation share this one
            // read: a catalog needed for either is fetched once and the same
            // snapshot serves both consumers below.
            AICatalog? catalog = null;
            if (qualificationNeeded || validationNeeded)
            {
                CatalogCacheResult catalogResult = await _catalogCache
                    .GetCatalogAsync(ct).ConfigureAwait(false);
                catalog = catalogResult.Catalog;

                // ModelQualifier prints DegradedWarning itself when it runs on
                // a null catalog. When validation is the only reader, nothing
                // else reports a failed fetch, so print it here.
                if (!qualificationNeeded
                    && catalogResult.Catalog is null
                    && catalogResult.DegradedWarning is not null)
                {
                    Console.Error.WriteLine($"Warning: {catalogResult.DegradedWarning}");
                }
            }

            if (qualificationNeeded && resolvedModel is not null)
            {
                ModelQualification qualification = _modelQualifier
                    .Qualify(resolvedModel, catalog);

                switch (qualification)
                {
                    case ModelQualification.Qualified qualified:
                        launch = WithModel(launch, qualified.Reference);
                        break;

                    case ModelQualification.Unqualified unqualified:
                        Console.Error.WriteLine($"Warning: {unqualified.Warning}");
                        break;

                    case ModelQualification.Ambiguous ambiguous:
                        if (request.NonInteractive || !_terminalProbe.IsInteractiveTerminal)
                        {
                            return new LaunchRefused(
                                LaunchRefusalKind.AmbiguousModel,
                                AmbiguousModelMessage(request.Harness, resolvedModel,
                                    ambiguous.Candidates));
                        }

                        string chosen = await _modelChoicePrompt.PickAsync(
                            $"Model '{resolvedModel}' matches several harness-side providers. Select one:",
                            ambiguous.Candidates, ct).ConfigureAwait(false);
                        launch = WithModel(launch, chosen);
                        break;

                    default:
                        throw new InvalidOperationException(
                            $"unexpected qualification variant '{qualification.GetType().Name}'");
                }
            }

            // Validation belongs after resolution and before any plan or
            // spawn, in both launch modes. It reads the qualified model from
            // the launch the adapter will plan from, and only resolved data:
            // the catalog attribution and effort values came from the read
            // above, with the latter parsed by the shared lookup. The mechanism
            // gate already ran, so reaching here means the harness can apply
            // the level.
            string? validatedLevel = null;
            if (validationNeeded)
            {
                string modelId = ModelOf(launch) ?? string.Empty;
                ModelEffortValues effortValues = _reasoningOptionsLookup.Get(modelId, catalog);
                (bool attributionDetermined, bool attributedToOpenAI, bool attributedToAnthropic) =
                    ModelAttribution.Resolve(modelId, catalog);
                ReasoningValidationInput validationInput = new(
                    adapter.Metadata.CommandName,
                    modelId,
                    attributedToOpenAI,
                    attributedToAnthropic,
                    effortValues.Values,
                    requestedLevel!,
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

                validatedLevel = requestedLevel;
            }

            // The launch-scoped secret: the provider case's stored reference
            // resolved into the secret on this local copy only - `settings`
            // keeps carrying the reference, so a later Save
            // (PersistDefaultModel) can never write a secret back out - and
            // the ad-hoc case keyless by design, since a raw-URL launch has
            // no stored reference of any kind.
            string? apiKey;
            Provider? sessionProvider = null;
            switch (launch)
            {
                case LaunchResolution.ProviderCase providerCase:
                    Provider resolvedProvider = await ProviderKeyResolver
                        .ResolveAsync(providerCase.Provider, _keyStore, ct)
                        .ConfigureAwait(false);
                    apiKey = resolvedProvider.ApiKey;
                    sessionProvider = resolvedProvider;
                    break;
                case LaunchResolution.AdHocCase:
                    apiKey = null;
                    break;
                default:
                    throw new InvalidOperationException(
                        $"unexpected launch resolution case '{launch.GetType().Name}'");
            }

            // The wizard's collected key (and only that carry-over) overrides
            // on this launch copy, never on the stored entry. The wizard
            // supplies a key only when the resolved entry had none or the user
            // typed one, so this layering can only fill a gap; it never masks
            // a stored key with a stale copy. It is also what makes a
            // first-run ad-hoc launch credentialled at all.
            if (!string.IsNullOrEmpty(request.SessionKey))
            {
                apiKey = request.SessionKey;
            }

            if (adapter.Metadata.Kind == HarnessKind.Gui)
            {
                // The live-instance confirmation: a detected instance asks,
                // the scripted override skips the prompt in every context,
                // and a decline or an unanswerable prompt stops the launch
                // before anything is written.
                LaunchRefused? unconfirmed = await ConfirmRunningInstanceAsync(
                    adapter, request, ct).ConfigureAwait(false);
                if (unconfirmed is not null)
                {
                    return unconfirmed;
                }

                // Capability check, still before planning: what this launch
                // asks to deliver must go on a surface the harness declares.
                LaunchRefused? surfaceRefusal = DeclaredSurfaceRefusal(adapter, request, apiKey);
                if (surfaceRefusal is not null)
                {
                    return surfaceRefusal;
                }
            }

            ResolvedLaunch payload = new(
                launch, apiKey, workingDirectory, _emissionPlanner, validatedLevel);

            LaunchPlan plan;
            try
            {
                // Print planning goes through the capability the gate above
                // already proved present: the adapter puts the prompt where
                // the harness's own one-shot mode expects it.
                plan = request.Print
                    ? await nonInteractiveAdapter!.PlanNonInteractiveAsync(
                        payload, request.PrintPrompt!, ct).ConfigureAwait(false)
                    : await adapter.PlanLaunchAsync(payload, ct).ConfigureAwait(false);
            }
            catch (LaunchRefusalException ex)
            {
                // The adapter refused before any write: a user-owned config
                // collision. Folded here so the exe never sees the exception.
                return new LaunchRefused(LaunchRefusalKind.ProviderBlockConflict, ex.Message);
            }

            // The validated level went to the adapter on the ResolvedLaunch
            // payload above. The plan carries no level of its own, and that
            // value never goes on the launcher's environment or on a
            // configuration action.
            if (adapter.Metadata.Kind == HarnessKind.Gui)
            {
                // Configuration goes only on the surfaces the harness declares:
                // a file write needs Files and a flag action needs Flags.
                // (Key material is already gated above - it only ever goes
                // on environment variables, and only when Environment is
                // declared - and the launcher never writes keys to disk.)
                plan = FilterToDeclaredSurfaces(plan, adapter.Metadata.SupportedSurfaces);
            }

            // The Environment Variable Scrub belongs at plan finalization:
            // the plan is complete and about to be handed to the runner, so
            // this is the last place the child's environment can still be
            // changed. A null value is CliInvoke's variable-removal signal -
            // omitting the key would leave the ambient value inherited - and
            // only the plan copy is touched, never this process's environment.
            if (request.CleanEnv)
            {
                plan = ScrubEnvironment(plan, _apiKeyScrubList);
            }

            // Only a stored provider can ask for a session header, and an
            // unset header opts out of the service entirely. The service is
            // started before any configuration write or harness spawn. No
            // harness sends requests to the decision endpoint in this release,
            // so the output says so instead of implying the header is in use.
            if (sessionProvider?.SessionHeader is { Length: > 0 } sessionHeader)
            {
                if (!SessionHeaderValidator.IsValid(sessionHeader))
                {
                    // Stored settings are hand-editable, so the config-set
                    // validation cannot be assumed here. An invalid name is
                    // ignored (never echoed back: it could carry newlines).
                    await Console.Error.WriteLineAsync(
                        "Ignoring invalid configured session header name; continuing without it.")
                        .ConfigureAwait(false);
                }
                else
                {
                    bool running = await _sessionServiceLauncher
                        .EnsureRunningAsync(ct)
                        .ConfigureAwait(false);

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
                        // The optional service could not be started (missing
                        // executable, port in use, crashed on startup). The
                        // header is not sent in this release either way, so
                        // warn and continue the launch instead of failing it.
                        await Console.Error.WriteLineAsync(
                            $"Session service could not be started at {_sessionServiceLauncher.BaseUri}; " +
                            "continuing without it.")
                            .ConfigureAwait(false);
                    }
                }
            }

            bool persistConfig = request.Persist.Contains("config", StringComparer.OrdinalIgnoreCase);

            // Mode dispatch: a Kind=Gui launch that persists its config
            // applies the writes and returns at process handoff
            // (fire-and-forget); every other launch blocks on the harness,
            // and the finally below restores after the child exits exactly
            // as a CLI launch does.
            bool detached = adapter.Metadata.Kind == HarnessKind.Gui && persistConfig;

            // The restore guarantee, structural: whatever happens inside this
            // try - a config-write fault, a runner fault, a cancellation - the
            // finally attempts the restore. Nothing registered means the
            // restore is a no-op; --persist config opts out via the unchanged
            // parameter (the write is then durable by design).
            CompletedPayload completed;
            try
            {
                foreach (ConfigurationAction action in plan.ConfigurationActions)
                {
                    await ExecuteConfigurationActionAsync(action, ct).ConfigureAwait(false);
                }

                if (detached)
                {
                    completed = new CompletedPayload.HandedOff(_runner.Handoff(plan));
                }
                else
                {
                    // The blocking wait is where the three modes diverge: a
                    // GUI launch waits on a human closing the application, so
                    // its run carries no timeout - the process library's
                    // default 2-minute bound would kill the app mid-session.
                    // A -p/--print launch runs without that bound too (a
                    // one-shot agent run legitimately outlives two minutes)
                    // and stays buffered; its output is captured and
                    // echoed when it exits. An interactive CLI launch hands
                    // the terminal over instead: no redirection, no clock -
                    // the gate above already proved there is a terminal to
                    // hand over.
                    Task<int> blockingRun = adapter.Metadata.Kind == HarnessKind.Gui
                                            || request.Print
                        ? _runner.RunWithoutTimeoutAsync(plan, ct)
                        : _runner.RunInteractiveAsync(plan, ct);

                    completed = new CompletedPayload.ExitStatus(
                        await blockingRun.ConfigureAwait(false));
                }
            }
            finally
            {
                await _backupService.RestoreOnExitAsync(persistConfig, ct).ConfigureAwait(false);
            }

            // Persist after run and restore, outside the try block: a restore
            // fault in the finally propagates and lands in the terminal fold,
            // so the model is never saved onto a launch whose configuration
            // could not be restored (today's ordering where restore throwing
            // meant no persist). Only the provider case has a stored entry to
            // persist onto; an ad-hoc launch never writes settings (it can
            // only arise when no entries exist at all).
            if (request.Persist.Contains("model", StringComparer.OrdinalIgnoreCase)
                && resolvedModel is not null
                && launch is LaunchResolution.ProviderCase selected)
            {
                await PersistDefaultModel(selected.Provider.Name, resolvedModel, ct)
                    .ConfigureAwait(true);
            }

            // --persist reasoning saves the level this invocation carried as a
            // launcher-settings value. It shares the post-restore ordering (and
            // the no-backup-marker rule) with the model save, but needs neither
            // a provider entry nor a config file: a launch with no level writes
            // nothing. The per-run-over-default-over-harness-default precedence
            // is applied by the caller, not here.
            if (request.Persist.Contains("reasoning", StringComparer.OrdinalIgnoreCase)
                && request.ReasoningLevel is { Length: > 0 })
            {
                await PersistDefaultReasoningLevel(request.ReasoningLevel, ct)
                    .ConfigureAwait(true);
            }

            return new LaunchCompleted(completed);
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
    /// warns about a missing required model - a warning, never a refusal.
    /// </remarks>
    private static string? ResolveModel(LaunchResolution launch, IHarnessAdapter adapter)
    {
        string? resolvedModel = ModelOf(launch);

        if (adapter.Metadata.RequiresModel && resolvedModel is null)
        {
            Console.Error.WriteLine($"Warning: {adapter.Metadata.Name} requires a model but none was specified. Launching anyway.");
        }

        return resolvedModel;
    }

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
        // Reload instead of saving the launch-time snapshot. A harness session
        // can outlast concurrent config or provider commands, and a stale write
        // would undo them. Persist onto the stored entry by name only, so
        // per-launch field overrides (--endpoint/--protocol/--model layering)
        // never go back into settings and a --provider launch never re-points
        // DefaultProvider. Only the provider case calls this. An ad-hoc launch
        // has no stored entry to persist onto and never reaches this method.
        LauncherSettings current = await _settingsStore.LoadAsync(ct).ConfigureAwait(true);
        int index = ConfigKeyResolver.IndexOfProvider(current.Providers, providerName);

        if (index < 0)
        {
            return;
        }

        current.Providers[index] = current.Providers[index] with { DefaultModel = model };
        _settingsStore.Save(current);
    }

    /// <summary>
    /// Writes the launcher-wide reasoning default through the same typed-key
    /// setter the config verb uses, so both write paths share one validation
    /// and one on-disk shape. The method reloads settings before saving, which
    /// keeps concurrent writes made during the harness run. Only this one field
    /// changes. No backup marker is recorded, matching the other settings
    /// write paths rather than the harness config actions the restore covers.
    /// </summary>
    private async Task PersistDefaultReasoningLevel(string level, CancellationToken ct)
    {
        LauncherSettings current = await _settingsStore.LoadAsync(ct).ConfigureAwait(true);
        ConfigKeyResult written = ConfigKeyResolver.Set(current, "defaultReasoningLevel", level);
        if (written.IsSuccess && written.Settings is not null)
        {
            _settingsStore.Save(written.Settings);
        }
    }
}