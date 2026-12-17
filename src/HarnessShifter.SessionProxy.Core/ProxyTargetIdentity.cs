using System.Security.Cryptography;
using System.Text;

namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// One-way identity for a proxy's real endpoint. A query is part of the
/// forwarding target and can carry a credential (<c>?key=...</c>), so the
/// lifecycle registry and the health reply publish only this fingerprint.
/// Reuse and stop compare fingerprints, which keeps the old exact-match
/// semantics: two endpoints that differ by one character still differ here.
/// </summary>
public static class ProxyTargetIdentity
{
    private const string Prefix = "sha256:";
    private const int HexLength = 64;

    /// <summary>Hashes the exact endpoint text; no part of it is recoverable from the result.</summary>
    public static string Fingerprint(string endpoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        return Prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint)));
    }

    /// <summary>
    /// Accepts either a fingerprint or a raw endpoint, so entries written by
    /// older builds and hand-written test fixtures keep working. Normalizing
    /// is idempotent.
    /// </summary>
    public static string Normalize(string endpointOrFingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointOrFingerprint);
        return IsFingerprint(endpointOrFingerprint)
            ? endpointOrFingerprint
            : Fingerprint(endpointOrFingerprint);
    }

    /// <summary>Compares a stored identity (raw or fingerprint) with a real endpoint.</summary>
    public static bool Matches(string stored, string endpoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        return string.Equals(Normalize(stored), Fingerprint(endpoint), StringComparison.Ordinal);
    }

    private static bool IsFingerprint(string value)
    {
        if (value.Length != Prefix.Length + HexLength
            || !value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        for (int index = Prefix.Length; index < value.Length; index++)
        {
            char digit = value[index];
            if (!((digit >= '0' && digit <= '9') || (digit >= 'A' && digit <= 'F')))
            {
                return false;
            }
        }

        return true;
    }
}
