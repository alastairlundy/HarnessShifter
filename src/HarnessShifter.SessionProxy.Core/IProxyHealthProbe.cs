namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// Checks whether a registry entry still answers as this proxy. A null result
/// means the entry is dead or belongs to another process.
/// </summary>
public interface IProxyHealthProbe
{
    Task<ProxyHealthPayload?> ProbeAsync(ProxyRegistryEntry entry, CancellationToken cancellationToken);
}
