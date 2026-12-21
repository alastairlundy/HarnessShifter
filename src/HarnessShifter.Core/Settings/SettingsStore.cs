using System.Text.Json;
using HarnessShifter.Core.Configuration;
using HarnessShifter.Core.Serialization;
using HarnessShifter.Core.Settings.Security;

namespace HarnessShifter.Core.Settings;

public sealed class SettingsStore
{
    private const string SchemaVersionPropertyName = "schemaVersion";

    /// <summary>
    /// Suffix of the temp file the load-time migration writes through before
    /// atomically replacing the settings file, so a failed rewrite can never
    /// leave a half-written file behind.
    /// </summary>
    private const string MigrationTempSuffix = ".migrating";

    // Version 3 predates maxCapturedOutputBytes. This build reads a version
    // 3 file through the current shape and stamps version 4 on the next
    // write. A version 3 build cannot do the reverse. It ignores the cap
    // field when it reads and omits the field when it writes the full
    // record, so the newer stamp is what stops an older build from erasing
    // a saved cap.
    private const int SchemaVersionBeforeCaptureCap = 3;

    private readonly string _settingsDirectory;
    private readonly string _settingsFilePath;
    private readonly string _lockFilePath;
    private readonly BackupService _backupService;
    private ISecureKeyStore? _keyStore;

    /// <param name="settingsDirectory">Directory holding the settings file; defaults to the platform config directory.</param>
    /// <param name="keyStore">Credential store for the v1 plaintext-key sweep; defaults to the platform store.</param>
    /// <param name="backupService">
    /// Backup flow used by the load-time migration. Callers that already own
    /// a <see cref="BackupService"/> over the canonical
    /// <c>&lt;settings dir&gt;/backups</c> directory (the composition root)
    /// share theirs; otherwise the store creates one over that directory, so
    /// the migration's backup-before-write markers are the same ones
    /// <see cref="BackupService.SelfHealAsync"/> replays.
    /// </param>
    public SettingsStore(
        string? settingsDirectory = null,
        ISecureKeyStore? keyStore = null,
        BackupService? backupService = null)
    {
        string directory = settingsDirectory ?? GetPlatformConfigDirectory();
        _settingsDirectory = directory;
        _settingsFilePath = Path.Combine(directory, "HarnessShifter-launcher.json");
        _lockFilePath = _settingsFilePath + ".lock";
        _keyStore = keyStore;
        _backupService = backupService ?? new BackupService(Path.Combine(directory, "backups"));
    }

    public string SettingsFilePath => _settingsFilePath;

    public string SettingsDirectory => _settingsDirectory;

    public async Task<LauncherSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        // Hold the cross-process lock from SelfHeal and the snapshot read all
        // the way through a migration's final move. A concurrent Save in
        // another process then waits, so the converted settings can never
        // overwrite a newer snapshot with stale content.
        using CrossProcessFileLock lockHandle =
            await CrossProcessFileLock.AcquireAsync(_lockFilePath, cancellationToken).ConfigureAwait(false);

        return await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies one read-modify-write update under a single lock acquisition.
    /// The delegate receives the settings as loaded inside the lock. It
    /// returns the record to save, or null to skip this update's save. A null
    /// result does not guarantee the file stays untouched because load-time
    /// crash recovery or a legacy/plaintext-key migration may already have
    /// rewritten it before the delegate ran. The delegate runs inside the
    /// lock, so it must not call back into this store. A separate load and
    /// save leave a window between them. Another writer can commit in that
    /// window. Holding the lock from load through save prevents this update
    /// from overwriting that commit.
    /// </summary>
    public async Task UpdateAsync(
        Func<LauncherSettings, LauncherSettings?> update,
        CancellationToken cancellationToken = default)
    {
        using CrossProcessFileLock lockHandle =
            await CrossProcessFileLock.AcquireAsync(_lockFilePath, cancellationToken).ConfigureAwait(false);

        LauncherSettings current = await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
        LauncherSettings? updated = update(current);
        if (updated is not null)
        {
            SaveLocked(updated);
        }
    }

    /// <summary>
    /// Asynchronous counterpart of <see cref="UpdateAsync(Func{LauncherSettings, LauncherSettings?}, CancellationToken)"/>
    /// for updates that must perform external asynchronous work - such as a
    /// credential-store write conditioned on the current record - without
    /// releasing the settings lock between the validation and the commit.
    /// Returning null skips only the update save. Load-time recovery or a
    /// migration may already have rewritten the file before the delegate ran.
    /// The delegate runs inside the lock, so it must not call back into this
    /// store; awaiting an independent store is fine.
    /// </summary>
    public Task UpdateAsync(
        Func<LauncherSettings, CancellationToken, Task<LauncherSettings?>> update,
        CancellationToken cancellationToken = default) =>
        UpdateAsync(update, afterSave: null, cancellationToken);

    /// <summary>
    /// Asynchronous update variant whose <paramref name="afterSave"/> callback
    /// runs after the updated settings are saved and before the settings lock
    /// is released. The callback is skipped when the update delegate returns
    /// null or when saving fails. The callback must not re-enter this store.
    /// </summary>
    public async Task UpdateAsync(
        Func<LauncherSettings, CancellationToken, Task<LauncherSettings?>> update,
        Func<CancellationToken, Task>? afterSave,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        using CrossProcessFileLock lockHandle =
            await CrossProcessFileLock.AcquireAsync(_lockFilePath, cancellationToken).ConfigureAwait(false);

        LauncherSettings current = await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
        LauncherSettings? updated = await update(current, cancellationToken).ConfigureAwait(false);
        if (updated is not null)
        {
            SaveLocked(updated);
            if (afterSave is not null)
            {
                await afterSave(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<LauncherSettings> LoadLockedAsync(CancellationToken cancellationToken)
    {
        // Crash recovery runs before the file is read: replaying leftover
        // backup markers first means a legacy conversion below always
        // converts the bytes the user actually has after the replay. The
        // caller holds the settings lock, so the locked heal does not take
        // it again.
        await _backupService.SelfHealLockedAsync(cancellationToken).ConfigureAwait(false);

        if (!File.Exists(_settingsFilePath))
        {
            return new();
        }

        string json = await File.ReadAllTextAsync(_settingsFilePath, cancellationToken).ConfigureAwait(false);
        try
        {
            return await InterpretSettingsAsync(json, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            // Both the initial JsonDocument.Parse and the source-generated
            // deserialization (including the protocol converter) can throw
            // JsonException. A readable document with an unsupported version
            // throws UnsupportedSettingsSchemaException instead, so this only
            // catches genuinely malformed JSON and never leaks raw file text.
            throw SettingsFileFormatException.Invalid(_settingsFilePath, ex);
        }
    }

    /// <summary>
    /// One parse: the version probe and the body deserialization read the same
    /// document instead of reading the file text twice.
    /// </summary>
    private async Task<LauncherSettings> InterpretSettingsAsync(
        string json,
        CancellationToken cancellationToken)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        int declaredVersion = ReadDeclaredVersion(root);

        if (declaredVersion == LauncherSettings.CurrentSchemaVersion
            || declaredVersion == SchemaVersionBeforeCaptureCap)
        {
            return await LoadCurrentSchemaAsync(root, declaredVersion, cancellationToken).ConfigureAwait(false);
        }

        if (declaredVersion is 1 or 2)
        {
            (LauncherSettings converted, byte[]? markerBytes) =
                await ConvertLegacyShape(root, declaredVersion, cancellationToken).ConfigureAwait(false);
            (LauncherSettings migrated, _) = MigrateKeyReferences(converted);
            await RewriteThroughBackupFlowAsync(migrated, markerBytes, cancellationToken).ConfigureAwait(false);
            return migrated;
        }

        if (declaredVersion > LauncherSettings.CurrentSchemaVersion)
        {
            throw UnsupportedSettingsSchemaException.Newer(
                _settingsFilePath,
                declaredVersion,
                LauncherSettings.CurrentSchemaVersion);
        }

        throw UnsupportedSettingsSchemaException.Malformed(
            _settingsFilePath,
            declaredVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
            HasLegacyShape(root));
    }

    /// <summary>
    /// Reads a current-schema file. A plaintext key can still be present (the
    /// v1 sweep only ran on legacy-shaped files), so it is moved to the
    /// credential store before any rewrite: the backup marker then carries
    /// sanitized bytes instead of a second copy of the secret. Pre-rename
    /// reference prefixes are migrated as before, and a file holding only
    /// references keeps the original file-as-it-stands backup behavior.
    /// A credential-store failure here propagates and blocks the load rather
    /// than leaving the plaintext key in place: the v1 legacy sweep
    /// (<see cref="SweepLegacyPlaintextKeys"/>) uses the same policy, so no
    /// load path that sweeps plaintext keys can silently keep them.
    /// </summary>
    private async Task<LauncherSettings> LoadCurrentSchemaAsync(
        JsonElement root,
        int declaredVersion,
        CancellationToken cancellationToken)
    {
        LauncherSettings settings = ReadCurrentShape(root, declaredVersion);
        (LauncherSettings swept, bool plaintextSwept) =
            await SweepPlaintextProviderKeys(settings, cancellationToken).ConfigureAwait(false);

        (LauncherSettings migrated, bool referencesChanged) = MigrateKeyReferences(swept);

        // A version 3 file carries the current shape under the previous
        // stamp. Normalize the stamp on the migrated result only. A plain
        // load does not rewrite the file. The next Save writes the current
        // version.
        migrated = migrated with { SchemaVersion = LauncherSettings.CurrentSchemaVersion };

        if (plaintextSwept || referencesChanged)
        {
            // The marker keeps the declared stamp. Replaying it restores
            // the sanitized file. A build that reads the declared version
            // can still load that file after an interruption. This build
            // migrates it on the next load. The rewrite below writes the
            // normalized migrated result.
            byte[]? markerBytes = plaintextSwept
                ? Encoding.UTF8.GetBytes(
                    JsonSerializer.Serialize(
                        swept with { SchemaVersion = declaredVersion },
                        SettingsJsonContext.Default.LauncherSettings))
                : null;
            await RewriteThroughBackupFlowAsync(migrated, markerBytes, cancellationToken).ConfigureAwait(false);
        }

        return migrated;
    }

    /// <summary>
    /// Reads and validates the declared <c>schemaVersion</c>, throwing the
    /// documented unsupported-schema failures - with shape-aware remedies, so
    /// a legacy-shaped document is only ever told to declare a migratable
    /// version - for a missing field or a non-integer value.
    /// </summary>
    private int ReadDeclaredVersion(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(SchemaVersionPropertyName, out JsonElement versionElement))
        {
            throw UnsupportedSettingsSchemaException.Missing(_settingsFilePath, HasLegacyShape(root));
        }

        if (versionElement.ValueKind != JsonValueKind.Number
            || !versionElement.TryGetInt32(out int declaredVersion))
        {
            throw UnsupportedSettingsSchemaException.Malformed(
                _settingsFilePath,
                versionElement.GetRawText(),
                HasLegacyShape(root));
        }

        return declaredVersion;
    }

    /// <summary>
    /// Reads a document stamped with the current version, refusing the mixed
    /// shape (a current stamp on legacy content would read as empty settings
    /// and lose its entries at the next save) with the remedy that fits the
    /// shape it carries - version 1, never the current one.
    /// </summary>
    private LauncherSettings ReadCurrentShape(JsonElement root, int declaredVersion)
    {
        if (HasLegacyShape(root))
        {
            throw UnsupportedSettingsSchemaException.Malformed(
                _settingsFilePath,
                declaredVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                legacyShape: true);
        }

        return DeserializeSettings(root);
    }

    /// <summary>
    /// True when the document carries the legacy <c>backends</c> array and no
    /// current <c>providers</c> array: the shape that may only ever be told
    /// to declare a migratable version (1), never the current one.
    /// </summary>
    private static bool HasLegacyShape(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty("backends", out _)
        && !root.TryGetProperty("providers", out _);

    public void Save(LauncherSettings settings)
    {
        // The write side of the same cross-process transaction as LoadAsync:
        // without it a save from another process could land between the
        // migration's read and its commit and be silently overwritten.
        using CrossProcessFileLock lockHandle = CrossProcessFileLock.Acquire(_lockFilePath);

        SaveLocked(settings);
    }

    private void SaveLocked(LauncherSettings settings)
    {
        string? directory = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        LauncherSettings stamped = settings with
        {
            SchemaVersion = LauncherSettings.CurrentSchemaVersion,
        };
        string json = JsonSerializer.Serialize(stamped, SettingsJsonContext.Default.LauncherSettings);
        File.WriteAllText(_settingsFilePath, json);
    }

    /// <summary>
    /// Reads a schemaVersion 1 or 2 file through the legacy read model and
    /// converts it to the current shape: the v1 plaintext-key sweep runs
    /// first (unchanged behaviour), then the legacy-key mapping rules apply. The
    /// result is stamped with the current schema version. Also returns the
    /// bytes the rewrite should back up - for v1 the swept legacy shape, so
    /// the marker never becomes a second copy of a plaintext key; for v2
    /// (references only) the caller backs up the file as it stands. Nothing
    /// here writes to disk - that is <see cref="RewriteThroughBackupFlowAsync"/>'s job.
    /// </summary>
    private async Task<(LauncherSettings Settings, byte[]? MarkerBytes)> ConvertLegacyShape(
        JsonElement root,
        int declaredVersion,
        CancellationToken cancellationToken)
    {
#pragma warning disable CS0618 // the legacy read model is deliberately obsolete (removed in the first release after v1)
        LegacySettings legacy = root.Deserialize(SettingsJsonContext.Default.LegacySettings)
                                ?? new LegacySettings();

        byte[]? markerBytes = null;
        if (declaredVersion == 1)
        {
            // SchemaVersion 1 keeps flowing through the plaintext-key
            // migration first; schemaVersion 2 files already carry references.
            await SweepLegacyPlaintextKeys(legacy, cancellationToken).ConfigureAwait(false);

            // Back up the swept shape, not the plaintext the file still holds
            // on disk: a failed or crashed migration must not leave a
            // secret-bearing marker behind (no-secrets-in-JSON). Restoring
            // these bytes yields a valid v1 file whose keys are references,
            // which re-migrates idempotently.
            markerBytes = Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(legacy, SettingsJsonContext.Default.LegacySettings));
        }

        return (LegacySettings.ToLauncherSettings(legacy), markerBytes);
#pragma warning restore CS0618
    }

    /// <summary>
    /// Moves plaintext provider keys in a current-schema file into the credential
    /// store, replacing each with its opaque reference. Mirrors the v1 legacy
    /// sweep: a load-time rewrite must never copy a secret into its backup
    /// marker, which outlives a failed rewrite and is replayed by SelfHeal.
    /// Returns the sanitized settings and whether anything changed.
    /// </summary>
    private async Task<(LauncherSettings Settings, bool Changed)> SweepPlaintextProviderKeys(
        LauncherSettings settings,
        CancellationToken cancellationToken)
    {
        bool changed = false;
        List<Provider> providers = [];

        foreach (Provider provider in settings.Providers)
        {
            if (provider.ApiKey is not null && !KeyReference.IsReference(provider.ApiKey))
            {
                string reference = KeyReference.ForProvider(provider.Name);

                ISecureKeyStore keyStore = _keyStore ??= SecureKeyStoreFactory.Create(_settingsDirectory);
                await keyStore.StoreAsync(reference, provider.ApiKey, cancellationToken).ConfigureAwait(false);

                providers.Add(provider with { ApiKey = reference });
                changed = true;
            }
            else
            {
                providers.Add(provider);
            }
        }

        return (settings with { Providers = providers }, changed);
    }

    /// <summary>
    /// Rewrites pre-rename <c>harness-shifter-key:</c> key references to the current
    /// <c>harness-shifter-key:</c> spelling in memory. The caller persists the result through
    /// the backup flow only when something actually changed, so a load of an
    /// up-to-date file stays read-only.
    /// </summary>
    private static (LauncherSettings Settings, bool Changed) MigrateKeyReferences(LauncherSettings settings)
    {
        bool changed = false;
        List<Provider> providers = [];

        foreach (Provider provider in settings.Providers)
        {
            string? migrated = KeyReference.Migrate(provider.ApiKey);
            if (!string.Equals(migrated, provider.ApiKey, StringComparison.Ordinal))
            {
                changed = true;
                providers.Add(provider with { ApiKey = migrated });
            }
            else
            {
                providers.Add(provider);
            }
        }

        return (settings with { Providers = providers }, changed);
    }

    /// <summary>
    /// Rewrites the settings file through the BackupService flow:
    /// backup the current state first (explicit swept bytes when plaintext
    /// keys were moved to the store, otherwise the file as it stands), then
    /// write the converted shape through a temp file and an atomic move - a
    /// failed write leaves the old
    /// file intact and the error propagates to the caller - and finally
    /// commit the change so neither the launch-time restore nor the next
    /// SelfHeal replay can undo the migration. Reached by both legacy-shape
    /// conversion and the key-reference migration; both are idempotent, so a
    /// rewrite is only triggered when the on-disk content actually changes.
    /// </summary>
    private async Task RewriteThroughBackupFlowAsync(
        LauncherSettings converted,
        byte[]? markerBytes,
        CancellationToken cancellationToken)
    {
        if (markerBytes is not null)
        {
            await _backupService.BackupAsync(_settingsFilePath, markerBytes, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await _backupService.BackupAsync(_settingsFilePath, cancellationToken).ConfigureAwait(false);
        }

        string tempPath = _settingsFilePath + MigrationTempSuffix;
        string json = JsonSerializer.Serialize(converted, SettingsJsonContext.Default.LauncherSettings);
        await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, _settingsFilePath, overwrite: true);

        // Commit semantics: the migrated file remains as written and its
        // marker is dropped, so neither the launch-time restore nor the next
        // SelfHeal replay can undo the migration. Scoped to this target only:
        // a shared BackupService may still hold a launch's pending config
        // restores, which keep their obligation.
        _backupService.CommitBackup(_settingsFilePath);
    }

#pragma warning disable CS0618 // sweeps the deliberately-obsolete read model (removed in the first release after v1)
    /// <summary>
    /// Moves a v1 file's plaintext API keys into the credential store,
    /// replacing each with its opaque <c>harness-shifter-key:&lt;name&gt;</c> reference in
    /// place, before conversion maps the entries onto providers. A store
    /// failure aborts the load (the same policy as
    /// <see cref="SweepPlaintextProviderKeys"/>): the file is left untouched,
    /// never rewritten with a key that was not actually stored.
    /// </summary>
    private async Task SweepLegacyPlaintextKeys(LegacySettings legacy, CancellationToken cancellationToken)
    {
        for (int index = 0; index < legacy.Backends.Count; index++)
        {
            LegacyBackend backend = legacy.Backends[index];
            if (backend.ApiKey is null || KeyReference.IsReference(backend.ApiKey))
            {
                continue;
            }

            string reference = KeyReference.ForProvider(backend.Name);

            ISecureKeyStore keyStore = _keyStore ??= SecureKeyStoreFactory.Create(_settingsDirectory);
            await keyStore.StoreAsync(reference, backend.ApiKey, cancellationToken).ConfigureAwait(false);

            legacy.Backends[index] = backend with { ApiKey = reference };
        }
    }
#pragma warning restore CS0618

    private static LauncherSettings DeserializeSettings(JsonElement root) =>
        root.Deserialize<LauncherSettings>(SettingsJsonContext.Default.LauncherSettings)
        ?? new LauncherSettings();

    public static string GetPlatformConfigDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "HarnessShifter");
        }

        if (OperatingSystem.IsMacOS())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", "HarnessShifter");
        }

        // Linux and others
        string? xdgConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrEmpty(xdgConfig))
        {
            return Path.Combine(xdgConfig, "HarnessShifter");
        }

        string linuxHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(linuxHome, ".config", "HarnessShifter");
    }
}