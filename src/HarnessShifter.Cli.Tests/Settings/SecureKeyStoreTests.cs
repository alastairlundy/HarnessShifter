using System.Text.Json;
using HarnessShifter.Cli.Tests.Fakes;
using HarnessShifter.Core.Settings.Security;

namespace HarnessShifter.Cli.Tests.Settings;

/// <summary>
/// Construction-level coverage plus the delete-outcome policy: the gate never
/// opens a real keychain or spawns a real credential process (fakes strategy) -
/// the interface contract runs against <see cref="FakeSecureKeyStore"/>, the
/// process stores' exit-code interpretation is pinned as pure logic here, and
/// the real round-trips are review-level OS checks outside the gate.
/// </summary>
public class SecureKeyStoreTests
{
    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-keystore-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static Exception? TryConstruct(Action construct)
    {
        try
        {
            construct();
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    [Test]
    public async Task Linux_delete_policy_reports_every_non_zero_exit_as_failure()
    {
        // `secret-tool clear` succeeds when nothing matched (the Secret
        // Service Clear call is vacuous), so a non-zero exit can only be an
        // operational failure - a locked collection, an unreachable session -
        // and must surface as one instead of being swallowed.
        await Assert.That(SecureKeyStoreProcess.LinuxDeleteFailed(0)).IsFalse();
        await Assert.That(SecureKeyStoreProcess.LinuxDeleteFailed(1)).IsTrue();
        await Assert.That(SecureKeyStoreProcess.LinuxDeleteFailed(2)).IsTrue();
    }

    [Test]
    public async Task MacOs_delete_policy_distinguishes_the_absent_item_from_a_real_failure()
    {
        // `security delete-generic-password` exits non-zero for both the
        // idempotent miss and an operational failure; only the recognized
        // "could not be found" miss succeeds, and ambiguity fails loud so a
        // stored secret can never be orphaned silently.
        await Assert.That(SecureKeyStoreProcess.MacOsDeleteFailed(0, string.Empty)).IsFalse();
        await Assert.That(
                SecureKeyStoreProcess.MacOsDeleteFailed(
                    1,
                    "security: SecKeychainSearchCopyNext: The specified item could not be found in the keychain."))
            .IsFalse();
        await Assert.That(
                SecureKeyStoreProcess.MacOsDeleteFailed(1, "security: SecKeychainItemCopyAttributes: authentication failed"))
            .IsTrue();
        await Assert.That(SecureKeyStoreProcess.MacOsDeleteFailed(1, string.Empty)).IsTrue();
        await Assert.That(SecureKeyStoreProcess.MacOsDeleteFailed(1, null)).IsTrue();
    }

    [Test]
    public async Task Factory_returns_the_platform_store_for_this_os()
    {
        string tempDir = CreateTempDir();
        try
        {
            ISecureKeyStore store = SecureKeyStoreFactory.Create(tempDir);

            if (OperatingSystem.IsWindows())
            {
                await Assert.That(store.GetType()).IsEqualTo(typeof(DpapiSecureKeyStore));
            }
            else if (OperatingSystem.IsMacOS())
            {
                await Assert.That(store.GetType()).IsEqualTo(typeof(MacOsKeychainSecureKeyStore));
            }
            else if (OperatingSystem.IsLinux())
            {
                await Assert.That(store.GetType()).IsEqualTo(typeof(LinuxSecretServiceSecureKeyStore));
            }
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task DpapiSecureKeyStore_constructs_only_on_windows()
    {
        string tempDir = CreateTempDir();
        try
        {
            // Constructed inline (not through the shared helper) so the platform
            // guard flows to the call site for the platform-compatibility analyzer.
            bool constructed = false;
            if (OperatingSystem.IsWindows())
            {
                DpapiSecureKeyStore store = new(tempDir);
                constructed = store is not null;
            }

            await Assert.That(constructed).IsEqualTo(OperatingSystem.IsWindows());
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Dpapi_migration_preserves_the_key_file_when_replacement_fails()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string tempDir = CreateTempDir();
        try
        {
            string keysPath = Path.Combine(tempDir, "HarnessShifter-keys.json");
            const string originalContent = "{\"hgkey:default\":\"Y2lwaGVydGV4dA==\"}";
            await File.WriteAllTextAsync(keysPath, originalContent).ConfigureAwait(true);

            DpapiSecureKeyStore store = new(tempDir);

            // Permit reads so the migration can see the legacy entry, but deny
            // the delete an overwriting move needs: the temp write succeeds and
            // the replacement fails, which must leave the original untouched.
            using FileStream lockHandle = new(
                keysPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);

            SecureKeyStoreException? caught = null;
            try
            {
                await store.RetrieveAsync(KeyReference.ForProvider("default")).ConfigureAwait(true);
            }
            catch (SecureKeyStoreException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught!.Message).Contains("migrate");
            await Assert.That(await File.ReadAllTextAsync(keysPath).ConfigureAwait(true)).IsEqualTo(originalContent);
            await Assert.That(Directory.GetFiles(tempDir, "*.tmp")).IsEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Dpapi_legacy_reference_retrieves_the_migrated_entry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string tempDir = CreateTempDir();
        try
        {
            string keysPath = Path.Combine(tempDir, "HarnessShifter-keys.json");
            // Deliberately not real ciphertext: finding the migrated entry
            // makes this a decryption failure, not an absent-key miss.
            await File.WriteAllTextAsync(keysPath, "{\"hgkey:default\":\"bm90LWEta2V5\"}").ConfigureAwait(true);
            DpapiSecureKeyStore store = new(tempDir);

            SecureKeyStoreException? caught = null;
            try
            {
                await store.RetrieveAsync("hgkey:default").ConfigureAwait(true);
            }
            catch (SecureKeyStoreException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught!.IsAbsentKey).IsFalse();
            await Assert.That(caught.Message).Contains("could not be decrypted");
            await Assert.That((await File.ReadAllTextAsync(keysPath).ConfigureAwait(true)).Contains("hgkey:default")).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Dpapi_legacy_reference_deletes_the_migrated_entry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string tempDir = CreateTempDir();
        try
        {
            string keysPath = Path.Combine(tempDir, "HarnessShifter-keys.json");
            await File.WriteAllTextAsync(keysPath, "{\"hgkey:default\":\"bm90LWEta2V5\"}").ConfigureAwait(true);
            DpapiSecureKeyStore store = new(tempDir);

            await store.DeleteAsync("hgkey:default").ConfigureAwait(true);

            string after = await File.ReadAllTextAsync(keysPath).ConfigureAwait(true);
            await Assert.That(after.Contains("hgkey:default")).IsFalse();
            await Assert.That(after.Contains("harness-shifter-key:default")).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Dpapi_legacy_reference_store_replaces_the_migrated_entry_without_a_duplicate()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string tempDir = CreateTempDir();
        try
        {
            DpapiSecureKeyStore store = new(tempDir);
            await store.StoreAsync(KeyReference.ForProvider("default"), "sk-current").ConfigureAwait(true);
            await store.StoreAsync("hgkey:default", "sk-legacy").ConfigureAwait(true);

            string retrieved = await store.RetrieveAsync(KeyReference.ForProvider("default")).ConfigureAwait(true);
            await Assert.That(retrieved).IsEqualTo("sk-legacy");

            string json = await File.ReadAllTextAsync(Path.Combine(tempDir, "HarnessShifter-keys.json")).ConfigureAwait(true);
            Dictionary<string, string>? entries = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            await Assert.That(entries).IsNotNull();
            await Assert.That(entries!).Count().IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Dpapi_lock_failure_is_reported_as_a_store_failure()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string tempDir = CreateTempDir();
        try
        {
            // A directory at the lock path makes opening the lock file fail
            // with UnauthorizedAccessException at once, without the sharing
            // violation retry loop.
            Directory.CreateDirectory(Path.Combine(tempDir, "HarnessShifter-keys.json.lock"));
            DpapiSecureKeyStore store = new(tempDir);

            SecureKeyStoreException? storeFailure = await Capture(() =>
                store.StoreAsync(KeyReference.ForProvider("default"), "sk-test")).ConfigureAwait(true);
            SecureKeyStoreException? loadFailure = await Capture(() =>
                store.RetrieveAsync(KeyReference.ForProvider("default"))).ConfigureAwait(true);
            SecureKeyStoreException? deleteFailure = await Capture(() =>
                store.DeleteAsync(KeyReference.ForProvider("default"))).ConfigureAwait(true);

            await Assert.That(storeFailure).IsNotNull();
            await Assert.That(storeFailure!.Message).Contains("save to the platform credential store");
            await Assert.That(storeFailure.Message).Contains("provider 'default'");
            await Assert.That(storeFailure.Message).Contains("lock could not be acquired");
            await Assert.That(storeFailure.InnerException is UnauthorizedAccessException).IsTrue();

            await Assert.That(loadFailure).IsNotNull();
            await Assert.That(loadFailure!.Message).Contains("load from the platform credential store");
            await Assert.That(loadFailure.Message).Contains("provider 'default'");
            await Assert.That(loadFailure.InnerException is UnauthorizedAccessException).IsTrue();

            await Assert.That(deleteFailure).IsNotNull();
            await Assert.That(deleteFailure!.Message).Contains("delete from the platform credential store");
            await Assert.That(deleteFailure.Message).Contains("provider 'default'");
            await Assert.That(deleteFailure.InnerException is UnauthorizedAccessException).IsTrue();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }

        static async Task<SecureKeyStoreException?> Capture(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(true);
                return null;
            }
            catch (SecureKeyStoreException ex)
            {
                return ex;
            }
        }
    }

    [Test]
    public async Task MacOsKeychainSecureKeyStore_constructs_only_on_macos()
    {
        Exception? caught = TryConstruct(() => new MacOsKeychainSecureKeyStore());

        if (OperatingSystem.IsMacOS())
        {
            await Assert.That(caught).IsNull();
            return;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(caught.Message).Contains("macOS");
    }

    [Test]
    public async Task LinuxSecretServiceSecureKeyStore_constructs_only_on_linux()
    {
        Exception? caught = TryConstruct(() => new LinuxSecretServiceSecureKeyStore());

        if (OperatingSystem.IsLinux())
        {
            await Assert.That(caught).IsNull();
            return;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(caught.Message).Contains("Linux");
    }

    [Test]
    public async Task Store_retrieve_delete_contract_round_trips_on_the_fake()
    {
        FakeSecureKeyStore keyStore = new();

        await keyStore.StoreAsync("harness-shifter-key:default", "sk-round-trip").ConfigureAwait(true);
        string retrieved = await keyStore.RetrieveAsync("harness-shifter-key:default").ConfigureAwait(true);

        await Assert.That(retrieved).IsEqualTo("sk-round-trip");
        await Assert.That(keyStore.StoreCallCount).IsEqualTo(1);
        await Assert.That(keyStore.RetrieveCallCount).IsEqualTo(1);
    }

    [Test]
    public async Task Retrieve_on_a_missing_reference_throws_absent_key()
    {
        FakeSecureKeyStore keyStore = new();

        Exception? caught = null;
        try
        {
            await keyStore.RetrieveAsync("harness-shifter-key:absent").ConfigureAwait(true);
        }
        catch (SecureKeyStoreException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(caught.Message)
            .IsEqualTo(SecureKeyStoreException.AbsentKey("harness-shifter-key:absent").Message);
    }

    [Test]
    public async Task Delete_is_idempotent()
    {
        FakeSecureKeyStore keyStore = new();
        await keyStore.StoreAsync("harness-shifter-key:default", "sk-temp").ConfigureAwait(true);

        await keyStore.DeleteAsync("harness-shifter-key:default").ConfigureAwait(true);
        await keyStore.DeleteAsync("harness-shifter-key:default").ConfigureAwait(true);

        Exception? caught = null;
        try
        {
            await keyStore.RetrieveAsync("harness-shifter-key:default").ConfigureAwait(true);
        }
        catch (SecureKeyStoreException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(caught.Message)
            .IsEqualTo(SecureKeyStoreException.AbsentKey("harness-shifter-key:default").Message);
        await Assert.That(keyStore.DeleteCallCount).IsEqualTo(2);
    }
}
