namespace HarnessShifter.Launcher.Core.Settings.Security;

/// <summary>
/// Format of the at-rest credential pointer carried by <c>Provider.ApiKey</c> in
/// the settings file: <c>harness-shifter-key:&lt;provider-name&gt;</c>. The prefix is
/// deterministic from the provider name and distinguishable from any real API
/// key, so a legacy plaintext value is still recognised as legacy.
/// </summary>
/// <remarks>
/// <see cref="LegacyPrefix"/> is the pre-rename HarnessGateway spelling. It is
/// still read so existing installs keep working; every write uses
/// <see cref="Prefix"/>, and the settings and credential stores migrate old
/// entries forward on load.
/// </remarks>
public static class KeyReference
{
    public const string Prefix = "harness-shifter-key:";

    public const string LegacyPrefix = "hgkey:";

    /// <summary>Builds the reference for a provider's saved key.</summary>
    public static string ForProvider(string providerName) => Prefix + providerName;

    /// <summary>True when <paramref name="value"/> is a secure-store reference rather than a legacy plaintext key.</summary>
    public static bool IsReference(string? value) =>
        IsPrefixed(value, Prefix) || IsPrefixed(value, LegacyPrefix);

    /// <summary>True when <paramref name="value"/> carries the pre-rename prefix.</summary>
    public static bool IsLegacyReference(string? value) => IsPrefixed(value, LegacyPrefix);

    /// <summary>
    /// Rewrites a legacy reference to the current prefix. Values that are not
    /// legacy references, including plaintext keys and null, are returned
    /// unchanged.
    /// </summary>
    public static string? Migrate(string? value) =>
        IsLegacyReference(value) ? Prefix + value![LegacyPrefix.Length..] : value;

    /// <summary>
    /// Moves every legacy reference in a credential-store entry map to the
    /// current prefix, leaving a current-prefix entry in place when both
    /// spellings exist. Returns whether anything changed.
    /// </summary>
    public static bool MigrateEntries(IDictionary<string, string> entries)
    {
        bool changed = false;

        foreach (string legacyReference in entries.Keys.Where(IsLegacyReference).ToList())
        {
            string currentReference = Migrate(legacyReference)!;
            if (!entries.ContainsKey(currentReference))
            {
                entries[currentReference] = entries[legacyReference];
            }
            entries.Remove(legacyReference);
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Extracts the provider name from a reference; null when
    /// <paramref name="value"/> is not a reference.
    /// </summary>
    public static string? ProviderName(string? value)
    {
        if (value is null)
        {
            return null;
        }

        if (IsPrefixed(value, Prefix))
        {
            return value[Prefix.Length..];
        }

        return IsPrefixed(value, LegacyPrefix) ? value[LegacyPrefix.Length..] : null;
    }

    /// <summary>
    /// Same read as <see cref="ProviderName"/> for store implementations, which
    /// only ever receive references they were handed by a caller.
    /// </summary>
    public static string RequireProviderName(string reference) =>
        ProviderName(reference)
        ?? throw new SecureKeyStoreException("The credential identifier is not a HarnessShifter key reference.");

    private static bool IsPrefixed(string? value, string prefix) =>
        value is not null
        && value.Length > prefix.Length
        && value.StartsWith(prefix, StringComparison.Ordinal);
}
