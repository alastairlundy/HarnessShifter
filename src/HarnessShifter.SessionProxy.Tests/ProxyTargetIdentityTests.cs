using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.SessionProxy.Tests;

/// <summary>
/// The registry and health identity is one-way and exact: it hides an
/// endpoint's query while keeping reuse and stop byte-for-byte discriminating.
/// </summary>
public class ProxyTargetIdentityTests
{
    [Test]
    public async Task Fingerprint_does_not_reveal_the_endpoint_or_its_query()
    {
        const string endpoint = "https://api.example.com/v1?key=SECRET_QUERY_VALUE";

        string fingerprint = ProxyTargetIdentity.Fingerprint(endpoint);

        await Assert.That(fingerprint).StartsWith("sha256:", StringComparison.Ordinal);
        await Assert.That(fingerprint).DoesNotContain("SECRET_QUERY_VALUE", StringComparison.Ordinal);
        await Assert.That(fingerprint).DoesNotContain("api.example.com", StringComparison.Ordinal);
        await Assert.That(fingerprint).IsEqualTo(ProxyTargetIdentity.Fingerprint(endpoint));
    }

    [Test]
    public async Task Fingerprints_distinguish_endpoints_that_differ_only_in_the_query()
    {
        string first = ProxyTargetIdentity.Fingerprint("https://api.example.com/v1?key=one");
        string second = ProxyTargetIdentity.Fingerprint("https://api.example.com/v1?key=two");

        await Assert.That(first).IsNotEqualTo(second);
    }

    [Test]
    public async Task Normalize_is_idempotent_for_both_raw_endpoints_and_fingerprints()
    {
        const string endpoint = "https://api.example.com/v1?key=SECRET_QUERY_VALUE";

        string once = ProxyTargetIdentity.Normalize(endpoint);
        string twice = ProxyTargetIdentity.Normalize(once);

        await Assert.That(once).IsEqualTo(twice);
        await Assert.That(once).IsEqualTo(ProxyTargetIdentity.Fingerprint(endpoint));
    }

    [Test]
    public async Task Matches_accepts_a_raw_endpoint_or_its_fingerprint_but_not_a_near_miss()
    {
        const string endpoint = "https://api.example.com/v1?key=one";
        string fingerprint = ProxyTargetIdentity.Fingerprint(endpoint);

        await Assert.That(ProxyTargetIdentity.Matches(endpoint, endpoint)).IsTrue();
        await Assert.That(ProxyTargetIdentity.Matches(fingerprint, endpoint)).IsTrue();
        await Assert.That(ProxyTargetIdentity.Matches(fingerprint, endpoint + "&extra=1")).IsFalse();
    }
}
