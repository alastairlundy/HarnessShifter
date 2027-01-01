using System.Security.Cryptography;
using System.Text.Json;
using HarnessShifter.Core.Settings;

namespace HarnessShifter.Core.Configuration;

public sealed class BackupService
{
    private readonly string _backupsDirectory;
    private readonly IReadOnlySet<string> _allowedTargets;
    private readonly List<BackupRecord> _currentLaunchBackups = [];

    /// <summary>
    /// Creates the service over a backup directory. By default only the files
    /// the launcher owns may be restored by crash recovery: the settings file
    /// and key file beside the backups directory, the Codex config file, and
    /// the Junie model profile. A caller can narrow or replace that set
    /// explicitly (tests use custom targets); the default is deliberately not
    /// "any path", because markers are discovered by globbing a writable
    /// directory and their target comes from the marker's JSON - an
    /// unvalidated target is an arbitrary write.
    /// </summary>
    public BackupService(string backupsDirectory, IEnumerable<string>? allowedTargetPaths = null)
    {
        _backupsDirectory = backupsDirectory;
        _allowedTargets = NormalizeTargets(allowedTargetPaths ?? DefaultAllowedTargets(backupsDirectory));
        Directory.CreateDirectory(_backupsDirectory);
    }

    public IReadOnlyList<BackupRecord> CurrentLaunchBackups => _currentLaunchBackups;

    public async Task BackupAsync(string targetPath, CancellationToken cancellationToken = default)
    {
        byte[]? originalBytes = null;
        if (File.Exists(targetPath))
        {
            originalBytes = await File.ReadAllBytesAsync(targetPath, cancellationToken).ConfigureAwait(false);
        }

        await RecordBackupAsync(targetPath, originalBytes, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Records a backup from explicit original bytes rather than reading the
    /// target file - used when the on-disk content itself must not be copied
    /// into the marker (the settings migration's plaintext-key sweep backs up
    /// the swept shape, never the secret-bearing file text).
    /// </summary>
    public Task BackupAsync(
        string targetPath,
        byte[] originalBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(originalBytes);
        return RecordBackupAsync(targetPath, originalBytes, cancellationToken);
    }

    private async Task RecordBackupAsync(
        string targetPath,
        byte[]? originalBytes,
        CancellationToken cancellationToken)
    {
        if (_currentLaunchBackups.Exists(b => string.Equals(b.TargetPath, targetPath, StringComparison.Ordinal)))
        {
            return;
        }

        BackupRecord record = new(targetPath, originalBytes, Persisted: false)
        {
            OwnerProcessId = Environment.ProcessId,
            OwnerProcessStartTimeUtcTicks = CurrentProcessStartTimeUtcTicks(),
        };
        _currentLaunchBackups.Add(record);

        string backupPath = GetBackupPath(targetPath);
        string json = JsonSerializer.Serialize(record, BackupJsonContext.Default.BackupRecord);
        await File.WriteAllTextAsync(backupPath, json, cancellationToken).ConfigureAwait(false);
    }

    public async Task RestoreOnExitAsync(bool persistConfig, CancellationToken cancellationToken = default)
    {
        foreach (BackupRecord record in _currentLaunchBackups)
        {
            if (persistConfig)
            {
                string backupPath = GetBackupPath(record.TargetPath);
                if (File.Exists(backupPath))
                {
                    File.Delete(backupPath);
                }
                continue;
            }

            await RestoreRecordAsync(record, cancellationToken).ConfigureAwait(false);

            string backupFilePath = GetBackupPath(record.TargetPath);
            if (File.Exists(backupFilePath))
            {
                File.Delete(backupFilePath);
            }
        }

        _currentLaunchBackups.Clear();
    }

    /// <summary>
    /// Commits one target's backup: the file as written remains (it is never
    /// restored) and its marker is deleted, while every other pending record
    /// keeps its restore obligation. Used by the settings migration, whose
    /// load-time rewrite must be durable without disturbing a launch's
    /// pending config restores - <see cref="RestoreOnExitAsync"/> would drop
    /// them all.
    /// </summary>
    public void CommitBackup(string targetPath)
    {
        _currentLaunchBackups.RemoveAll(b =>
            string.Equals(b.TargetPath, targetPath, StringComparison.Ordinal));

        string backupPath = GetBackupPath(targetPath);
        if (File.Exists(backupPath))
        {
            File.Delete(backupPath);
        }
    }

    public Task SelfHealAsync(CancellationToken cancellationToken = default) =>
        SelfHealCoreAsync(assumeSettingsLockHeld: false, cancellationToken);

    /// <summary>
    /// Self-heal for a caller that already holds the settings lock. The
    /// settings lock is not reentrant, so this entry point skips taking it
    /// again for a settings target.
    /// </summary>
    internal Task SelfHealLockedAsync(CancellationToken cancellationToken = default) =>
        SelfHealCoreAsync(assumeSettingsLockHeld: true, cancellationToken);

    private async Task SelfHealCoreAsync(bool assumeSettingsLockHeld, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(_backupsDirectory))
        {
            return;
        }

        string[] backupFiles = Directory.GetFiles(_backupsDirectory, "*.json");
        foreach (string backupFile in backupFiles)
        {
            string json = await File.ReadAllTextAsync(backupFile, cancellationToken).ConfigureAwait(false);
            BackupRecord? record = JsonSerializer.Deserialize<BackupRecord>(json, BackupJsonContext.Default.BackupRecord);
            if (record is null)
            {
                continue;
            }

            // The marker lives in a directory the user (or anything running as
            // the user) can write, so its target is data, not authority. Never
            // let a hand-authored marker steer a write outside the files this
            // launcher owns. Leave the marker in place for diagnosis.
            if (!IsAllowedTarget(record.TargetPath))
            {
                await Console.Error.WriteLineAsync(
                    $"Ignoring backup marker '{Path.GetFileName(backupFile)}': " +
                    "its target is not a file managed by HarnessShifter.").ConfigureAwait(false);
                continue;
            }

            if (record.Persisted)
            {
                continue;
            }

            if (record.OwnerProcessId is { } ownerProcessId
                && IsProcessAlive(ownerProcessId, record.OwnerProcessStartTimeUtcTicks))
            {
                continue;
            }

            await RestoreMarkerAsync(record, backupFile, json, assumeSettingsLockHeld, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static long? CurrentProcessStartTimeUtcTicks()
    {
        try
        {
            using System.Diagnostics.Process process = System.Diagnostics.Process.GetCurrentProcess();
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception ex) when (
            ex is InvalidOperationException
                or NotSupportedException
                or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static bool IsProcessAlive(int processId, long? startTimeUtcTicks)
    {
        if (processId <= 0)
        {
            return false;
        }

        System.Diagnostics.Process process;
        try
        {
            process = System.Diagnostics.Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Exception ex) when (
            ex is NotSupportedException or System.ComponentModel.Win32Exception)
        {
            // Inspection failed, so the owner's state is unknown: keep its
            // marker rather than restoring under a possibly live process.
            return true;
        }

        using (process)
        {
            try
            {
                if (process.HasExited)
                {
                    return false;
                }

                if (startTimeUtcTicks is not { } expectedTicks || expectedTicks <= 0)
                {
                    // A marker without a start time keeps the pid-only guard.
                    return true;
                }

                return process.StartTime.ToUniversalTime().Ticks == expectedTicks;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
            catch (Exception ex) when (
                ex is NotSupportedException or System.ComponentModel.Win32Exception)
            {
                return true;
            }
        }
    }

    private async Task RestoreMarkerAsync(
        BackupRecord record,
        string backupFile,
        string json,
        bool assumeSettingsLockHeld,
        CancellationToken cancellationToken)
    {
        // Another process can still be committing a settings migration
        // under the settings lock when this pass reads its marker.
        // Reading the marker here and restoring it later, without
        // that lock, can overwrite the committed file and any save
        // that follows it.
        // Take the lock for a settings target, then confirm the marker
        // still holds the bytes this pass read. A committed migration
        // deletes its marker, so a missing or changed marker means
        // this pass must not restore anything. If the lock stays busy
        // for the full try (100 attempts), skip this marker and leave
        // it for the next heal pass. Skipping the restore does not
        // replay stale bytes.
        IDisposable? settingsLock = null;
        try
        {
            if (!assumeSettingsLockHeld && IsSettingsTarget(record.TargetPath))
            {
                try
                {
                    settingsLock = await CrossProcessFileLock.AcquireAsync(
                        SettingsLockPath(), cancellationToken, maxAttempts: 100).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    return;
                }

                if (!File.Exists(backupFile))
                {
                    return;
                }

                string currentJson = await File.ReadAllTextAsync(backupFile, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(currentJson, json, StringComparison.Ordinal))
                {
                    return;
                }
            }

            await RestoreRecordAsync(record, cancellationToken).ConfigureAwait(false);
            File.Delete(backupFile);
        }
        finally
        {
            settingsLock?.Dispose();
        }
    }

    private string SettingsPathForLock()
    {
        string backupsDirectory = Path.GetFullPath(_backupsDirectory);
        string configDirectory = Path.GetDirectoryName(backupsDirectory) ?? backupsDirectory;
        return Path.Combine(configDirectory, "HarnessShifter-launcher.json");
    }

    private string SettingsLockPath() => SettingsPathForLock() + ".lock";

    private bool IsSettingsTarget(string targetPath)
    {
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(
            Path.GetFullPath(targetPath),
            SettingsPathForLock(),
            comparison);
    }

    private async Task RestoreRecordAsync(BackupRecord record, CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(record.TargetPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (record.OriginalBytes is not null)
        {
            await File.WriteAllBytesAsync(record.TargetPath, record.OriginalBytes, cancellationToken).ConfigureAwait(false);
        }
        else if (File.Exists(record.TargetPath))
        {
            File.Delete(record.TargetPath);
        }
    }

    private bool IsAllowedTarget(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(targetPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        return _allowedTargets.Contains(fullPath);
    }

    private static IReadOnlySet<string> NormalizeTargets(IEnumerable<string> paths)
    {
        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

        HashSet<string> result = new(comparer);
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            try
            {
                result.Add(Path.GetFullPath(path));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // An unusable default entry cannot authorize a write.
            }
        }

        return result;
    }

    internal static IEnumerable<string> DefaultAllowedTargets(string backupsDirectory)
    {
        // The launcher's backups directory always lives under the config
        // directory; the two owned files are its siblings.
        string configDirectory = Path.GetDirectoryName(Path.GetFullPath(backupsDirectory))
            ?? Path.GetFullPath(backupsDirectory);

        yield return Path.Combine(configDirectory, "HarnessShifter-launcher.json");
        yield return Path.Combine(configDirectory, "HarnessShifter-keys.json");

        // Same resolution rule as the Codex adapter: CODEX_HOME wins, else
        // ~/.codex. Kept local deliberately - a configuration service should
        // not depend on an adapter for its write boundary.
        string? codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
        yield return string.IsNullOrWhiteSpace(codexHome)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".codex",
                "config.toml")
            : Path.Combine(codexHome, "config.toml");

        // Same resolution rule as the Junie adapter: JUNIE_HOME wins when
        // non-blank, else ~/.junie. Kept local for the same reason as Codex.
        string? junieHome = Environment.GetEnvironmentVariable("JUNIE_HOME");
        string junieProfilePath = string.IsNullOrWhiteSpace(junieHome)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".junie",
                "models",
                "harness-shifter.json")
            : Path.Combine(junieHome, "models", "harness-shifter.json");
        yield return Path.GetFullPath(junieProfilePath);
    }

    private string GetBackupPath(string targetPath)
    {
        // SHA-256 hex: 64 fixed path-safe chars ([0-9A-F]). The previous
        // raw-hex-of-path scheme doubled the target path's length, which
        // broke the platform's per-filename limit (255 chars) for longer
        // targets such as the settings file under a deep temp directory.
        // The filename only has to round-trip within one process (SelfHeal
        // discovers markers by globbing *.json and reads the target out of
        // the record's content), so a stable hash is enough.
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(targetPath)));
        return Path.Combine(_backupsDirectory, $"{name}.json");
    }
}