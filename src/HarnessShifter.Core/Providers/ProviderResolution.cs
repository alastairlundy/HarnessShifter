using HarnessShifter.Core.Settings;

namespace HarnessShifter.Core.Providers;

/// <summary>
/// Profile-aware launch resolution shared by the launch path and the
/// config/wizard read paths: named-entry selection, the strict
/// <c>DefaultProvider</c> pointer read (no first-entry fallback, no
/// auto-promotion), precedence and override layering onto the sealed
/// two-case <see cref="LaunchResolution"/> family, and the launch-time
/// unlisted-model guard. Selection is always explicit - nothing here
/// probes endpoints.
/// </summary>
public static class ProviderResolution
{
    private static readonly string[] ProtocolNames =
        ["openai-chat", "openai-responses", "anthropic"];

    /// <summary>
    /// Resolve a launch: select a saved entry (by name when
    /// <paramref name="providerName"/> is given, otherwise via the strict
    /// default-pointer read), layer the flag pair and per-model precedence on
    /// top of it, and return the provider case or - when no saved provider
    /// exists and the flag pair is complete - the keyless ad-hoc case. The
    /// unlisted-model guard applies here: a named effective model outside a
    /// non-empty models array is refused (exit 3 upstream), unless it is a
    /// qualified <c>provider/model</c> reference whose model part is listed -
    /// that reference resolves to the listed entry and keeps its overrides.
    /// </summary>
    public static ProviderResolutionResult Resolve(
        LauncherSettings settings,
        string? providerName,
        string? endpoint,
        string? protocol,
        string? model)
        => Resolve(settings, providerName, endpoint, protocol, model, applyUnlistedModelGuard: true);

    /// <summary>
    /// Resolve a saved entry for the management and read paths (config
    /// pointer writes, key lifecycle, the wizard's prefill read). Selection,
    /// pairing, and failure shapes match launch, but neither the
    /// unlisted-model guard nor the stored-endpoint gate applies. Those
    /// refusals belong to launch and must never block writing a pointer,
    /// removing, re-keying, or repairing the provider that carries a broken
    /// default model or URL.
    /// </summary>
    public static ProviderResolutionResult ResolveEntry(
        LauncherSettings settings,
        string? providerName)
        => ResolveCore(settings, providerName, endpoint: null, protocol: null, model: null,
            applyUnlistedModelGuard: false, validateStoredEndpoint: false);

    /// <summary>
    /// Launch resolution with the unlisted-model guard waived (Claude Code's
    /// model IDs are never in a curated list). The stored-endpoint gate is not
    /// waivable. This path still leads to a spawned process's environment.
    /// </summary>
    public static ProviderResolutionResult Resolve(
        LauncherSettings settings,
        string? providerName,
        string? endpoint,
        string? protocol,
        string? model,
        bool applyUnlistedModelGuard)
        => ResolveCore(settings, providerName, endpoint, protocol, model,
            applyUnlistedModelGuard, validateStoredEndpoint: true);

    /// <summary>
    /// The flag pair is validated and parsed first, then the saved entry is
    /// selected, then the session overrides are layered: every step keeps the
    /// decision order (and failure messages) of the single-pass resolution.
    /// </summary>
    private static ProviderResolutionResult ResolveCore(
        LauncherSettings settings,
        string? providerName,
        string? endpoint,
        string? protocol,
        string? model,
        bool applyUnlistedModelGuard,
        bool validateStoredEndpoint)
    {
        ProviderResolutionResult? failure = ValidateFlags(
            endpoint, protocol, out Uri? endpointUri, out ProtocolKind? protocolKind);
        if (failure is not null)
        {
            return failure;
        }

        failure = SelectEntry(settings, providerName, out Provider? entry);
        if (failure is not null)
        {
            return failure;
        }

        // Nothing stored to layer onto: a complete raw URL still launches as
        // the keyless ad-hoc case; otherwise there is no provider at all.
        if (entry is null)
        {
            return endpointUri is not null && protocolKind is not null
                ? new ProviderResolutionResult.Resolved(
                    new LaunchResolution.AdHocCase(endpointUri, protocolKind.Value, model))
                : new ProviderResolutionResult.EmptySettings();
        }

        // Precedence: the effective model is --model else the stored default;
        // absent a flag pair the effective model's listed entry layers both of
        // its overrides - endpoint and protocol - over the provider defaults,
        // through the same single lookup. The flag pair wins wholesale for the
        // session and exempts the launch from the unlisted-model guard, so a
        // stored per-model endpoint is silently ignored when it is passed.
        string? effectiveModel = model ?? entry.DefaultModel;
        SessionOverrides overrides = ResolveOverrides(
            entry, effectiveModel, endpointUri, protocolKind,
            applyUnlistedModelGuard, validateStoredEndpoint);
        if (overrides.Failure is not null)
        {
            return overrides.Failure;
        }

        // The whole Provider travels with the case, layered for this session:
        // endpoint and default protocol carry the effective values, so
        // pre-planner consumers reading Provider.DefaultProtocol see the
        // protocol that will actually be emitted.
        Provider sessionProvider = entry with
        {
            BaseUri = overrides.BaseUri,
            DefaultProtocol = overrides.Protocol,
            DefaultModel = effectiveModel,
        };

        return new ProviderResolutionResult.Resolved(
            new LaunchResolution.ProviderCase(sessionProvider, effectiveModel, overrides.Protocol));
    }

    private sealed record SessionOverrides(
        Uri BaseUri, ProtocolKind Protocol, ProviderResolutionResult? Failure);

    /// <summary>
    /// Raw-URL rule: --endpoint and --protocol travel together. A complete
    /// pair is parsed before selection so a bad URL or protocol refuses ahead
    /// of any unknown-provider check.
    /// </summary>
    private static ProviderResolutionResult? ValidateFlags(
        string? endpoint,
        string? protocol,
        out Uri? parsedEndpoint,
        out ProtocolKind? parsedProtocol)
    {
        parsedEndpoint = null;
        parsedProtocol = null;

        if (endpoint is not null && protocol is null)
        {
            return Fail(
                ProviderResolutionFailure.EndpointWithoutProtocol,
                "--endpoint requires --protocol to be specified");
        }

        if (protocol is not null && endpoint is null)
        {
            return Fail(
                ProviderResolutionFailure.ProtocolWithoutEndpoint,
                "--protocol requires --endpoint to be specified");
        }

        if (endpoint is null || protocol is null)
        {
            return null;
        }

        if (!EndpointValidator.TryParse(endpoint, out Uri? uri))
        {
            return Fail(ProviderResolutionFailure.InvalidEndpoint, EndpointValidator.ErrorMessage(endpoint));
        }

        ProtocolKind? kind = TryParseProtocol(protocol);
        if (kind is null)
        {
            return Fail(
                ProviderResolutionFailure.InvalidProtocol,
                $"Invalid protocol '{protocol}'. Must be one of: {string.Join(", ", ProtocolNames)}");
        }

        parsedEndpoint = uri;
        parsedProtocol = kind;
        return null;
    }

    /// <summary>
    /// --provider resolves against the saved list; without it the
    /// DefaultProvider pointer is the only source of truth, and a saved list
    /// with no pointer is a strict usage failure rather than a first-entry
    /// fallback.
    /// </summary>
    private static ProviderResolutionResult? SelectEntry(
        LauncherSettings settings,
        string? providerName,
        out Provider? entry)
    {
        entry = null;

        if (providerName is not null)
        {
            Result<Provider> named = FindByName(settings, providerName);
            if (!named.Success)
            {
                return Fail(
                    ProviderResolutionFailure.UnknownProviderName,
                    UnknownNameMessage(settings, providerName));
            }

            entry = named.Value;
            return null;
        }

        if (!string.IsNullOrEmpty(settings.DefaultProvider))
        {
            Result<Provider> defaultEntry = FindByName(settings, settings.DefaultProvider);
            if (!defaultEntry.Success)
            {
                return Fail(
                    ProviderResolutionFailure.DanglingDefaultProvider,
                    DanglingPointerMessage(settings));
            }

            entry = defaultEntry.Value;
            return null;
        }

        return settings.Providers.Count > 0
            ? Fail(
                ProviderResolutionFailure.AbsentDefaultProvider,
                "no default provider is set while saved provider entries exist. " +
                $"Run '{ExecutableName.Value} config set defaultProvider <name>' to choose a default provider.")
            : null;
    }

    /// <summary>
    /// A complete flag pair wins wholesale; otherwise the effective model's
    /// listed entry (when the guard applies) layers its endpoint and protocol
    /// overrides over the provider defaults through one lookup.
    /// </summary>
    private static SessionOverrides ResolveOverrides(
        Provider entry,
        string? effectiveModel,
        Uri? endpointUri,
        ProtocolKind? protocolKind,
        bool applyUnlistedModelGuard,
        bool validateStoredEndpoint)
    {
        if (endpointUri is not null && protocolKind is not null)
        {
            return new SessionOverrides(endpointUri, protocolKind.Value, null);
        }

        Uri baseUri = entry.BaseUri;
        ProtocolKind protocol = entry.DefaultProtocol;

        if (applyUnlistedModelGuard && effectiveModel is not null && entry.Models.Count > 0)
        {
            ModelEntry? listed = FindListedModel(entry, effectiveModel);
            if (listed is null)
            {
                return new SessionOverrides(
                    baseUri,
                    protocol,
                    Fail(ProviderResolutionFailure.UnlistedModel, UnlistedModelMessage(entry, effectiveModel)));
            }

            protocol = listed.Protocol ?? entry.DefaultProtocol;
            baseUri = listed.Endpoint ?? entry.BaseUri;
        }

        // A stored endpoint (including a per-model override) comes from a
        // settings file that may have been hand-edited. It crosses the same
        // gate as a typed flag before any env var or catalogue fetch sees it,
        // independently of the unlisted-model guard. Waiving that guard for
        // Claude Code does not waive the URL gate. IsAllowed also caps the
        // emitted URL, which never passed through TryParse's length check.
        if (validateStoredEndpoint && !EndpointValidator.IsAllowed(baseUri))
        {
            return new SessionOverrides(
                baseUri,
                protocol,
                Fail(
                    ProviderResolutionFailure.InvalidEndpoint,
                    EndpointValidator.ErrorMessage(baseUri.ToString())));
        }

        return new SessionOverrides(baseUri, protocol, null);
    }

    public static bool IsValidProtocol(string? value) =>
        value is not null && TryParseProtocol(value) is not null;

    public static ProtocolKind? TryParseProtocol(string value)
    {
        if (string.Equals(value, ProtocolNames[0], StringComparison.OrdinalIgnoreCase))
        {
            return ProtocolKind.OpenAiChat;
        }

        if (string.Equals(value, ProtocolNames[1], StringComparison.OrdinalIgnoreCase))
        {
            return ProtocolKind.OpenAiResponses;
        }

        return string.Equals(value, ProtocolNames[2], StringComparison.OrdinalIgnoreCase)
            ? ProtocolKind.Anthropic
            : null;
    }

    public static string ProtocolName(ProtocolKind protocol) => protocol switch
    {
        ProtocolKind.OpenAiChat => "openai-chat",
        ProtocolKind.OpenAiResponses => "openai-responses",
        ProtocolKind.Anthropic => "anthropic",
        _ => protocol.ToString(),
    };

    private static Result<Provider> FindByName(LauncherSettings settings, string name) =>
        settings.Providers.FirstOrDefault(b =>
            string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)) is { } match
            ? Result.Ok(match)
            : Result.Fail<Provider>("");

    /// <summary>
    /// Matches an effective model against the entry's saved list: the
    /// reference itself first, then - for a qualified
    /// <c>prefix/modelId</c> reference - the complete model ID after the
    /// first slash, so the reference the ambiguity refusal recommends
    /// re-running with resolves to the same saved entry and keeps that
    /// entry's endpoint and protocol overrides. The prefix is a
    /// harness-side provider identifier, never slash-containing itself,
    /// while model IDs often are (<c>vendor/model-x</c>): splitting at
    /// the first slash keeps the whole model ID intact, where a
    /// last-slash split would look for <c>model-x</c> and either miss
    /// the saved entry or select the wrong one. A reference whose model
    /// ID is not listed is refused like any unlisted model.
    /// </summary>
    private static ModelEntry? FindListedModel(Provider entry, string effectiveModel)
    {
        ModelEntry? direct = entry.Models.FirstOrDefault(m =>
            string.Equals(m.Name, effectiveModel, StringComparison.OrdinalIgnoreCase));
        if (direct is not null)
        {
            return direct;
        }

        int separator = effectiveModel.IndexOf('/');
        if (separator <= 0)
        {
            return null;
        }

        string modelId = effectiveModel[(separator + 1)..];
        return entry.Models.FirstOrDefault(m =>
            string.Equals(m.Name, modelId, StringComparison.OrdinalIgnoreCase));
    }

    private static string UnknownNameMessage(LauncherSettings settings, string name)
    {
        string message = $"unknown provider name '{name}'.";

        // Best-effort close-match hint; non-contractual UX that may be
        // improved or dropped without changing the resolution outcome.
        Result<string> hint = CloseMatch.Best(settings.Providers.Select(b => b.Name), name);
        if (hint.Success)
        {
            message += $" Did you mean '{hint.Value}'?";
        }

        return message;
    }

    private static string DanglingPointerMessage(LauncherSettings settings)
    {
        string message =
            $"unknown provider name '{settings.DefaultProvider}' in the default provider pointer.";

        Result<string> hint = CloseMatch.Best(
            settings.Providers.Select(b => b.Name), settings.DefaultProvider);
        if (hint.Success)
        {
            message += $" Did you mean '{hint.Value}'?";
        }

        return message +
               $" Run '{ExecutableName.Value} config set defaultProvider <name>' to choose a default provider.";
    }

    private static string UnlistedModelMessage(Provider provider, string model)
    {
        string message = $"model '{model}' is not listed for provider '{provider.Name}'.";

        // Best-effort close-match hint over the listed names; non-contractual
        // UX, same rule as the name-resolution hints above.
        Result<string> hint = CloseMatch.Best(provider.Models.Select(m => m.Name), model);
        if (hint.Success)
        {
            message += $" Did you mean '{hint.Value}'?";
        }

        return message +
               $" Pass a listed model with --model, or add it with '{ExecutableName.Value} provider model add " +
               $"{provider.Name} {model}'.";
    }

    private static ProviderResolutionResult Fail(ProviderResolutionFailure failure, string message) =>
        new ProviderResolutionResult.Failed(failure, message);
}
