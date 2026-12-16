using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.SessionProxy.Tests;

/// <summary>Health probe whose answer a test chooses per entry.</summary>
internal sealed class StubProbe : IProxyHealthProbe
{
    private readonly Func<ProxyRegistryEntry, bool> _isAlive;

    public StubProbe(Func<ProxyRegistryEntry, bool> isAlive)
    {
        _isAlive = isAlive;
    }

    public Task<ProxyHealthPayload?> ProbeAsync(
        ProxyRegistryEntry entry,
        CancellationToken cancellationToken) =>
        Task.FromResult(_isAlive(entry)
            ? new ProxyHealthPayload(
                "ok",
                ProxySettings.HealthServiceIdentifier,
                "0.1.3",
                entry.TargetEndpoint,
                entry.Protocol,
                entry.HeaderName,
                entry.Port,
                entry.Origin)
            : null);
}
