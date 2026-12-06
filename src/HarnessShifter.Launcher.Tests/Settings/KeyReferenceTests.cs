using HarnessShifter.Launcher.Core.Settings.Security;

namespace HarnessShifter.Launcher.Tests.Settings;

public class KeyReferenceTests
{
    [Test]
    public async Task ForProvider_produces_the_prefix_format()
    {
        string reference = KeyReference.ForProvider("default");

        await Assert.That(reference).IsEqualTo("harness-shifter-key:default");
    }

    [Test]
    public async Task IsReference_accepts_a_reference_and_rejects_real_keys()
    {
        bool isReference = KeyReference.IsReference("harness-shifter-key:default");
        bool isRealKey = KeyReference.IsReference("sk-ant-api-key");
        bool isNull = KeyReference.IsReference(null);
        bool isEmpty = KeyReference.IsReference(string.Empty);
        bool isPrefixOnly = KeyReference.IsReference("harness-shifter-key:");

        await Assert.That(isReference).IsTrue();
        await Assert.That(isRealKey).IsFalse();
        await Assert.That(isNull).IsFalse();
        await Assert.That(isEmpty).IsFalse();
        await Assert.That(isPrefixOnly).IsFalse();
    }

    [Test]
    public async Task ProviderName_round_trips_through_ForProvider()
    {
        string reference = KeyReference.ForProvider("secondary");

        string? providerName = KeyReference.ProviderName(reference);

        await Assert.That(providerName).IsEqualTo("secondary");
    }

    [Test]
    public async Task ProviderName_returns_null_for_a_legacy_plaintext_key()
    {
        string? providerName = KeyReference.ProviderName("sk-legacy-key");

        await Assert.That(providerName).IsNull();
    }

    [Test]
    public async Task RequireProviderName_throws_without_echoing_the_reference()
    {
        Exception? caught = null;
        try
        {
            KeyReference.RequireProviderName("not-a-reference");
        }
        catch (SecureKeyStoreException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(caught.Message).Contains("not a HarnessShifter key reference");
        await Assert.That(caught.Message.Contains("not-a-reference")).IsFalse();
    }

    [Test]
    public async Task Legacy_prefix_is_still_recognised_and_resolved()
    {
        // Installs that saved keys before the prefix migration keep working:
        // the old spelling is readable everywhere a reference is accepted.
        const string legacy = "hgkey:default";

        await Assert.That(KeyReference.IsReference(legacy)).IsTrue();
        await Assert.That(KeyReference.IsLegacyReference(legacy)).IsTrue();
        await Assert.That(KeyReference.ProviderName(legacy)).IsEqualTo("default");
        await Assert.That(KeyReference.RequireProviderName(legacy)).IsEqualTo("default");
    }

    [Test]
    public async Task Migrate_rewrites_only_the_legacy_prefix()
    {
        string migrated = KeyReference.Migrate("hgkey:secondary")!;
        string current = KeyReference.Migrate("harness-shifter-key:secondary")!;
        string plaintext = KeyReference.Migrate("sk-ant-api-key")!;

        await Assert.That(migrated).IsEqualTo("harness-shifter-key:secondary");
        await Assert.That(current).IsEqualTo("harness-shifter-key:secondary");
        await Assert.That(plaintext).IsEqualTo("sk-ant-api-key");
        await Assert.That(KeyReference.Migrate(null)).IsNull();
        await Assert.That(KeyReference.IsLegacyReference(migrated)).IsFalse();
    }

    [Test]
    public async Task MigrateEntries_moves_credential_store_keys_to_the_current_prefix()
    {
        Dictionary<string, string> entries = new(StringComparer.Ordinal)
        {
            ["hgkey:legacy"] = "cipher-legacy",
            ["hgkey:conflict"] = "cipher-old",
            ["harness-shifter-key:conflict"] = "cipher-new",
            ["harness-shifter-key:current"] = "cipher-current",
        };

        bool changed = KeyReference.MigrateEntries(entries);

        await Assert.That(changed).IsTrue();
        await Assert.That(entries).Count().IsEqualTo(3);
        await Assert.That(entries["harness-shifter-key:legacy"]).IsEqualTo("cipher-legacy");
        await Assert.That(entries["harness-shifter-key:conflict"]).IsEqualTo("cipher-new");
        await Assert.That(entries["harness-shifter-key:current"]).IsEqualTo("cipher-current");
        await Assert.That(KeyReference.MigrateEntries(entries)).IsFalse();
    }
}
