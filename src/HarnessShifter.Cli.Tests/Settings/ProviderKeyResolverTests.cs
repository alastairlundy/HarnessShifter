using HarnessShifter.Cli.Tests.Fakes;
using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Settings.Security;

namespace HarnessShifter.Cli.Tests.Settings;

public class ProviderKeyResolverTests
{
    private static Provider Entry(string? apiKey) => new()
    {
        Name = "default",
        BaseUri = new Uri("https://api.example.com/v1"),
        DefaultProtocol = ProtocolKind.OpenAiChat,
        ApiKey = apiKey
    };

    [Test]
    public async Task Null_ApiKey_returns_unchanged_without_touching_the_store()
    {
        FakeSecureKeyStore keyStore = new();

        Provider resolved = await ProviderKeyResolver.ResolveAsync(Entry(null), keyStore).ConfigureAwait(true);

        await Assert.That(resolved.ApiKey).IsNull();
        await Assert.That(keyStore.RetrieveCallCount).IsEqualTo(0);
    }

    [Test]
    public async Task Reference_resolves_to_the_stored_secret_on_a_fresh_record()
    {
        FakeSecureKeyStore keyStore = new();
        keyStore.Seed("harness-shifter-key:default", "sk-stored");
        Provider entry = Entry("harness-shifter-key:default");

        Provider resolved = await ProviderKeyResolver.ResolveAsync(entry, keyStore).ConfigureAwait(true);

        await Assert.That(resolved.ApiKey).IsEqualTo("sk-stored");
        // The settings-owned record keeps the reference; only the returned copy
        // carries the secret, so no Save path can write a secret back out.
        await Assert.That(entry.ApiKey).IsEqualTo("harness-shifter-key:default");
    }

    [Test]
    public async Task Dangling_reference_throws_the_store_absent_key()
    {
        FakeSecureKeyStore keyStore = new();

        Exception? caught = null;
        try
        {
            await ProviderKeyResolver.ResolveAsync(Entry("harness-shifter-key:default"), keyStore).ConfigureAwait(true);
        }
        catch (SecureKeyStoreException ex)
        {
            caught = ex;
        }

        // The store classifies absence at its source, so the message the
        // caller sees is the store's.
        await Assert.That(caught).IsNotNull();
        await Assert.That(caught.Message)
            .IsEqualTo(SecureKeyStoreException.AbsentKey("harness-shifter-key:default").Message);
    }

    [Test]
    public async Task Legacy_plaintext_key_passes_through_untouched()
    {
        // Only the reference-writing path migrates a key, so an older
        // plaintext value stays usable in memory as-is.
        FakeSecureKeyStore keyStore = new();
        Provider entry = Entry("sk-legacy");

        Provider resolved = await ProviderKeyResolver.ResolveAsync(entry, keyStore).ConfigureAwait(true);

        await Assert.That(resolved.ApiKey).IsEqualTo("sk-legacy");
        await Assert.That(keyStore.RetrieveCallCount).IsEqualTo(0);
    }
}
