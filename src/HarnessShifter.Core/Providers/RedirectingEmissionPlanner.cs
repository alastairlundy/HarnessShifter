using HarnessShifter.Core.Providers.Abstractions;

namespace HarnessShifter.Core.Providers;

/// <summary>
/// The emission planner a proxied launch hands to its adapter. It delegates
/// the protocol mapping to the shared planner, then replaces only the base
/// URL value with the proxy's loopback URL. Adapters keep applying their own
/// post-processing to that value; on a loopback base those trims do nothing.
/// The real base is never emitted here. It travels to the proxy in argv, so
/// the proxy can rebuild each upstream target as real base plus request path.
/// </summary>
internal sealed class RedirectingEmissionPlanner : IProtocolEmissionPlanner
{
    private readonly IProtocolEmissionPlanner _inner;
    private readonly string _proxyBaseUrl;

    public RedirectingEmissionPlanner(IProtocolEmissionPlanner inner, Uri proxyBaseUri)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(proxyBaseUri);
        _inner = inner;
        _proxyBaseUrl = ProtocolEmissionPlanner.NormalizeBaseUrl(proxyBaseUri);
    }

    public ProtocolEmission Plan(ProtocolKind protocol, Uri baseUri) =>
        _inner.Plan(protocol, baseUri) with { BaseUrlValue = _proxyBaseUrl };
}
