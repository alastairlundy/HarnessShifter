using System.Text.Json;
using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.SessionProxy.Tests;

public class ProxyRegistryTests
{
    private static readonly ProxyRegistryEntry First = new(
        101,
        9101,
        "https://api.example.com/v1",
        "openai-chat",
        "X-Session-Id",
        ProxyOrigin.Launcher,
        new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static readonly ProxyRegistryEntry Second = new(
        202,
        9102,
        "https://other.example.com/v1",
        "anthropic",
        "session-id",
        ProxyOrigin.Manual,
        new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));

    [Test]
    public async Task Entries_round_trip_through_source_generated_json()
    {
        using TempDirectory directory = new();
        ProxyRegistry registry = new(directory.Path, new StubProbe(_ => true));

        IReadOnlyList<ProxyRegistryEntry> live = await registry.AddAsync(First).ConfigureAwait(false);
        await registry.AddAsync(Second).ConfigureAwait(false);

        await Assert.That(live.Count).IsEqualTo(1);
        IReadOnlyList<ProxyRegistryEntry> read = await registry.ReadLiveAsync().ConfigureAwait(false);
        await Assert.That(read.Count).IsEqualTo(2);
        await Assert.That(read[0]).IsEqualTo(First with { TargetEndpoint = ProxyTargetIdentity.Normalize(First.TargetEndpoint) });
        await Assert.That(read[1]).IsEqualTo(Second with { TargetEndpoint = ProxyTargetIdentity.Normalize(Second.TargetEndpoint) });

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(registry.RegistryPath));
        await Assert.That(document.RootElement.ValueKind).IsEqualTo(JsonValueKind.Array);
        await Assert.That(document.RootElement[0].GetProperty("pid").GetInt32()).IsEqualTo(101);
        await Assert.That(document.RootElement[0].GetProperty("targetEndpoint").GetString())
            .IsEqualTo(ProxyTargetIdentity.Fingerprint("https://api.example.com/v1"));
        await Assert.That(document.RootElement[0].GetProperty("headerName").GetString())
            .IsEqualTo("X-Session-Id");
    }

    [Test]
    public async Task Registry_persists_only_a_fingerprint_of_a_query_bearing_endpoint()
    {
        const string endpoint = "https://api.example.com/v1?key=SECRET_QUERY_VALUE";
        using TempDirectory directory = new();
        ProxyRegistry registry = new(directory.Path, new StubProbe(_ => true));
        await registry.AddAsync(First with { TargetEndpoint = endpoint }).ConfigureAwait(false);

        string json = await File.ReadAllTextAsync(registry.RegistryPath).ConfigureAwait(false);
        await Assert.That(json).DoesNotContain("SECRET_QUERY_VALUE", StringComparison.Ordinal);
        await Assert.That(json).DoesNotContain("key=", StringComparison.Ordinal);
        await Assert.That(json).Contains(ProxyTargetIdentity.Fingerprint(endpoint), StringComparison.Ordinal);

        IReadOnlyList<ProxyRegistryEntry> read = await registry.ReadLiveAsync().ConfigureAwait(false);
        await Assert.That(ProxyTargetIdentity.Matches(read[0].TargetEndpoint, endpoint)).IsTrue();
    }

    [Test]
    public async Task Concurrent_writers_serialize_and_keep_every_entry()
    {
        using TempDirectory directory = new();
        ProxyRegistry registry = new(directory.Path, new StubProbe(_ => true));

        await Task.WhenAll(Enumerable.Range(1, 20).Select(index =>
            registry.AddAsync(First with { Pid = index, Port = 9200 + index }))).ConfigureAwait(false);

        IReadOnlyList<ProxyRegistryEntry> read = await registry.ReadLiveAsync().ConfigureAwait(false);
        await Assert.That(read.Count).IsEqualTo(20);
        await Assert.That(read.Select(entry => entry.Pid).Distinct().Count()).IsEqualTo(20);
    }

    [Test]
    public async Task Dead_entries_are_pruned_on_read()
    {
        using TempDirectory directory = new();
        string path = Path.Combine(directory.Path, ProxyRegistry.RegistryFileName);
        File.WriteAllText(
            path,
            JsonSerializer.Serialize(new[] { First, Second }));
        ProxyRegistry registry = new(directory.Path, new StubProbe(entry => entry.Pid == First.Pid));

        IReadOnlyList<ProxyRegistryEntry> read = await registry.ReadLiveAsync().ConfigureAwait(false);

        await Assert.That(read.Count).IsEqualTo(1);
        await Assert.That(read[0].Pid).IsEqualTo(First.Pid);
        string[] lines = File.ReadAllLines(path);
        await Assert.That(lines.Length).IsEqualTo(1);
        await Assert.That(lines[0].Contains("\"pid\":202", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task Remove_returns_removed_entries_and_keeps_the_rest()
    {
        using TempDirectory directory = new();
        ProxyRegistry registry = new(directory.Path, new StubProbe(_ => true));
        await registry.AddAsync(First).ConfigureAwait(false);
        await registry.AddAsync(Second).ConfigureAwait(false);

        IReadOnlyList<ProxyRegistryEntry> removed =
            await registry.RemoveAsync(entry => entry.Origin == ProxyOrigin.Manual).ConfigureAwait(false);

        await Assert.That(removed.Count).IsEqualTo(1);
        await Assert.That(removed[0].Pid).IsEqualTo(Second.Pid);
        IReadOnlyList<ProxyRegistryEntry> read = await registry.ReadLiveAsync().ConfigureAwait(false);
        await Assert.That(read.Count).IsEqualTo(1);
        await Assert.That(read[0].Pid).IsEqualTo(First.Pid);
    }

    [Test]
    public async Task Registry_holds_only_identity_fields_and_no_secret_material()
    {
        using TempDirectory directory = new();
        ProxyRegistry registry = new(directory.Path, new StubProbe(_ => true));
        await registry.AddAsync(First).ConfigureAwait(false);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(registry.RegistryPath));
        string[] fields = document.RootElement[0].EnumerateObject()
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        string[] expected =
        [
            "headerName",
            "origin",
            "pid",
            "port",
            "protocol",
            "startedAtUtc",
            "targetEndpoint",
        ];

        await Assert.That(string.Join(",", fields)).IsEqualTo(string.Join(",", expected));
    }
}
