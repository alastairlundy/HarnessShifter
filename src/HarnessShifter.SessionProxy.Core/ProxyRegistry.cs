using System.Text.Json;

namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// Lifecycle registry for running proxies. Every read probes entries and
/// prunes dead ones, so no sweeper process exists. A write holds a
/// cross-process lock from the read that builds the snapshot to the atomic
/// replace that commits it.
/// </summary>
public sealed class ProxyRegistry
{
    /// <summary>Name of the registry file in the per-OS config directory.</summary>
    public const string RegistryFileName = "hshifter-session-proxy-registry.json";

    private readonly string _registryPath;
    private readonly string _lockPath;
    private readonly IProxyHealthProbe _probe;

    public ProxyRegistry(string? configDirectory = null, IProxyHealthProbe? probe = null)
    {
        string directory = configDirectory ?? ProxySettings.GetPlatformConfigDirectory();
        _registryPath = Path.Combine(directory, RegistryFileName);
        _lockPath = _registryPath + ".lock";
        _probe = probe ?? new ProxyHealthProbe();
    }

    /// <summary>Full path of the registry file.</summary>
    public string RegistryPath => _registryPath;

    /// <summary>Prunes dead entries, adds one, and returns the live set.</summary>
    public async Task<IReadOnlyList<ProxyRegistryEntry>> AddAsync(
        ProxyRegistryEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        using ProxyFileLock handle = await ProxyFileLock
            .AcquireAsync(_lockPath, cancellationToken).ConfigureAwait(false);
        List<ProxyRegistryEntry> live = await PruneAndPersistAsync(cancellationToken).ConfigureAwait(false);
        live.Add(entry);
        await WriteAsync(live, cancellationToken).ConfigureAwait(false);
        return live;
    }

    /// <summary>Reads the registry, probing and pruning dead entries on the way.</summary>
    public async Task<IReadOnlyList<ProxyRegistryEntry>> ReadLiveAsync(
        CancellationToken cancellationToken = default)
    {
        using ProxyFileLock handle = await ProxyFileLock
            .AcquireAsync(_lockPath, cancellationToken).ConfigureAwait(false);
        return await PruneAndPersistAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Prunes dead entries, removes the ones matching <paramref name="predicate"/>,
    /// and returns the entries that were removed so a caller can stop them.
    /// </summary>
    public async Task<IReadOnlyList<ProxyRegistryEntry>> RemoveAsync(
        Func<ProxyRegistryEntry, bool> predicate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        using ProxyFileLock handle = await ProxyFileLock
            .AcquireAsync(_lockPath, cancellationToken).ConfigureAwait(false);
        List<ProxyRegistryEntry> live = await PruneAndPersistAsync(cancellationToken).ConfigureAwait(false);
        List<ProxyRegistryEntry> removed = live.Where(predicate).ToList();
        if (removed.Count > 0)
        {
            await WriteAsync(live.Except(removed).ToList(), cancellationToken).ConfigureAwait(false);
        }

        return removed;
    }

    private async Task<List<ProxyRegistryEntry>> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_registryPath))
        {
            return [];
        }

        try
        {
            string json = await File.ReadAllTextAsync(_registryPath, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize(json, ProxyJsonContext.Default.ListProxyRegistryEntry) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private async Task<List<ProxyRegistryEntry>> PruneAndPersistAsync(CancellationToken cancellationToken)
    {
        List<ProxyRegistryEntry> entries = await ReadAsync(cancellationToken).ConfigureAwait(false);
        List<ProxyRegistryEntry> live = await PruneAsync(entries, cancellationToken).ConfigureAwait(false);
        if (live.Count != entries.Count)
        {
            await WriteAsync(live, cancellationToken).ConfigureAwait(false);
        }

        return live;
    }

    private async Task<List<ProxyRegistryEntry>> PruneAsync(
        List<ProxyRegistryEntry> entries,
        CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return entries;
        }

        ProxyHealthPayload?[] probes = await Task.WhenAll(
            entries.Select(entry => _probe.ProbeAsync(entry, cancellationToken))).ConfigureAwait(false);
        return entries.Where((_, index) => probes[index] is not null).ToList();
    }

    private async Task WriteAsync(List<ProxyRegistryEntry> entries, CancellationToken cancellationToken)
    {
        // The endpoint can carry a credential in its query. Persist only its
        // one-way identity; normalization is idempotent for entries read back
        // from an existing registry file.
        List<ProxyRegistryEntry> persisted = entries
            .Select(entry => entry with { TargetEndpoint = ProxyTargetIdentity.Normalize(entry.TargetEndpoint) })
            .ToList();
        string json = JsonSerializer.Serialize(persisted, ProxyJsonContext.Default.ListProxyRegistryEntry);
        string tempPath = _registryPath + ".tmp";
        await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, _registryPath, overwrite: true);
    }
}
