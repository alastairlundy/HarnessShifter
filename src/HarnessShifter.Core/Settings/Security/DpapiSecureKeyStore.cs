using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using HarnessShifter.Core.Serialization;
using HarnessShifter.Core.Text;

namespace HarnessShifter.Core.Settings.Security;

/// <summary>
/// Windows implementation. Secrets are DPAPI-protected for the current user and
/// the base64 ciphertext is persisted as <c>{ "harness-shifter-key:&lt;name&gt;": "&lt;base64&gt;" }</c>
/// in <c>HarnessShifter-keys.json</c>, a sibling of the settings file. A copy of
/// that file on another machine fails decryption, which surfaces as a dangling
/// reference (exit 7) - keys are bound to this machine.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiSecureKeyStore : ISecureKeyStore
{
    private const string KeysFileName = "HarnessShifter-keys.json";

    private const string StoreOperation = "save to the platform credential store";
    private const string LoadOperation = "load from the platform credential store";
    private const string DeleteOperation = "delete from the platform credential store";
    private const string MigrateOperation = "migrate the credential store references";

    // Constant entropy binds the ciphertext to this application's purpose without
    // introducing a second secret the user has to manage.
    private static readonly byte[] Entropy = [.. "HarnessShifter.SecureKeyStore.v1"u8];

    private readonly string _keysFilePath;
    private readonly string _lockFilePath;

    public DpapiSecureKeyStore(string settingsDirectory)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw SecureKeyStoreException.UnsupportedPlatform(
                "the DPAPI key store only runs on Windows.");
        }

        _keysFilePath = Path.Combine(settingsDirectory, KeysFileName);
        _lockFilePath = _keysFilePath + ".lock";
    }

    public async Task StoreAsync(string reference, string secret, CancellationToken cancellationToken = default)
    {
        // ReadEntries migrates stored legacy keys to the current prefix, so
        // canonicalize the incoming reference the same way before inserting:
        // otherwise a legacy spelling would add a duplicate that the next
        // read silently drops. Resolve the provider before the lock so a lock
        // failure can be reported against it.
        reference = KeyReference.Migrate(reference)!;
        string providerName = KeyReference.RequireProviderName(reference);

        // One transaction per process: the read (including any legacy-entry
        // migration), the in-memory edit and the file replacement all run
        // under the same cross-process lock, so a second process cannot base
        // its write on the snapshot this one is about to replace.
        using CrossProcessFileLock lockHandle =
            await AcquireLockAsync(providerName, StoreOperation, cancellationToken).ConfigureAwait(false);

        Dictionary<string, string> entries = await ReadEntries(providerName).ConfigureAwait(false);

        try
        {
            byte[] protectedBytes = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(secret),
                Entropy,
                DataProtectionScope.CurrentUser);
            entries[reference] = Convert.ToBase64String(protectedBytes);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            throw SecureKeyStoreException.OperationFailed(
                providerName, StoreOperation, "the data protection API rejected the secret.", ex);
        }

        await WriteEntries(providerName, entries, StoreOperation).ConfigureAwait(false);
    }

    public async Task<string> RetrieveAsync(string reference, CancellationToken cancellationToken = default)
    {
        reference = KeyReference.Migrate(reference)!;
        string providerName = KeyReference.RequireProviderName(reference);

        // ReadEntries can rewrite legacy entries, so a retrieval is a write
        // transaction too: hold the same lock as StoreAsync and DeleteAsync.
        using CrossProcessFileLock lockHandle =
            await AcquireLockAsync(providerName, LoadOperation, cancellationToken).ConfigureAwait(false);

        Dictionary<string, string> entries = await ReadEntries(providerName).ConfigureAwait(false);

        if (!entries.TryGetValue(reference, out string? cipherText))
        {
            throw SecureKeyStoreException.AbsentKey(reference);
        }

        try
        {
            byte[] plainBytes = ProtectedData.Unprotect(
                Convert.FromBase64String(cipherText),
                Entropy,
                DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            // Undecryptable ciphertext: the file came from another machine or was
            // tampered with. Curated detail only - never the raw exception, which
            // could echo material derived from the secret.
            throw SecureKeyStoreException.SecureOperationFailed(
                "DPAPI",
                $"the stored entry could not be decrypted on this machine; " +
                $"re-save it with '{ExecutableName.Value} provider set-key {providerName}'.");
        }
    }

    public async Task DeleteAsync(string reference, CancellationToken cancellationToken = default)
    {
        reference = KeyReference.Migrate(reference)!;
        string providerName = KeyReference.RequireProviderName(reference);

        using CrossProcessFileLock lockHandle =
            await AcquireLockAsync(providerName, DeleteOperation, cancellationToken).ConfigureAwait(false);

        if (!File.Exists(_keysFilePath))
        {
            return;
        }

        Dictionary<string, string> entries = await ReadEntries(providerName).ConfigureAwait(false);
        if (!entries.Remove(reference))
        {
            return;
        }

        await WriteEntries(providerName, entries, DeleteOperation).ConfigureAwait(false);
    }

    private async Task<CrossProcessFileLock> AcquireLockAsync(
        string providerName,
        string operation,
        CancellationToken cancellationToken)
    {
        try
        {
            return await CrossProcessFileLock.AcquireAsync(_lockFilePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cancellation propagates unchanged; an inability to open the lock
            // is a store failure, reported with curated detail and the provider.
            throw SecureKeyStoreException.OperationFailed(
                providerName,
                operation,
                "the credential store lock could not be acquired.",
                ex);
        }
    }

    private async Task<Dictionary<string, string>> ReadEntries(string providerName)
    {
        if (!File.Exists(_keysFilePath))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            string json = await File.ReadAllTextAsync(_keysFilePath).ConfigureAwait(false);

            Dictionary<string, string> entries =
                JsonSerializer.Deserialize<Dictionary<string, string>>(json, SettingsJsonContext.Default.DictionaryStringString)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);

            // The pre-rename prefix was the dictionary key itself. Move those
            // entries forward on first use; a current-prefix entry wins if
            // both spellings are present.
            if (KeyReference.MigrateEntries(entries))
            {
                await WriteEntries(providerName, entries, MigrateOperation).ConfigureAwait(false);
            }

            return entries;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw SecureKeyStoreException.OperationFailed(
                providerName, LoadOperation, $"the key file '{KeysFileName}' could not be read.", ex);
        }
    }

    private async Task WriteEntries(string providerName, Dictionary<string, string> entries, string operation)
    {
        string? directory = Path.GetDirectoryName(_keysFilePath);
        string tempFilePath = Path.Combine(
            directory ?? string.Empty,
            $"{KeysFileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Write the complete ciphertext file beside the original first, then
            // swap it in. A failed write or move leaves the original key file
            // intact - critical for the load-time migration, which rewrites the
            // file before any caller can inspect the migrated entries.
            await File.WriteAllTextAsync(
                tempFilePath,
                JsonSerializer.Serialize(entries, SettingsJsonContext.Default.DictionaryStringString)).ConfigureAwait(false);

            File.Move(tempFilePath, _keysFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw SecureKeyStoreException.OperationFailed(
                providerName, operation, $"the key file '{KeysFileName}' could not be written.", ex);
        }
        finally
        {
            // Best effort only: a leftover temp file must never mask the real
            // write or replace failure, and it holds DPAPI-protected material.
            try
            {
                if (File.Exists(tempFilePath))
                {
                    File.Delete(tempFilePath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Swallowed deliberately.
            }
        }
    }
}