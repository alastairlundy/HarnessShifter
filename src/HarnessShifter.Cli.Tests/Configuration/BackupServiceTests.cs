using HarnessShifter.Core.Configuration;

namespace HarnessShifter.Cli.Tests.Configuration;

public class BackupServiceTests
{
    [Test]
    public async Task Backup_captures_original_bytes()
    {
        string tempDir = CreateTempDir();
        try
        {
            string targetFile = Path.Combine(tempDir, "target.txt");
            await File.WriteAllTextAsync(targetFile, "original content").ConfigureAwait(true);

            string backupDir = Path.Combine(tempDir, "backups");
            BackupService service = new BackupService(backupDir);

            await service.BackupAsync(targetFile).ConfigureAwait(true);

            await Assert.That(service.CurrentLaunchBackups).Count().IsEqualTo(1);
            await Assert.That(service.CurrentLaunchBackups[0].TargetPath).IsEqualTo(targetFile);
            await Assert.That(service.CurrentLaunchBackups[0].OriginalBytes)
                .IsEquivalentTo(System.Text.Encoding.UTF8.GetBytes("original content"));
            await Assert.That(service.CurrentLaunchBackups[0].Persisted).IsFalse();
            await Assert.That(service.CurrentLaunchBackups[0].OwnerProcessId)
                .IsEqualTo(Environment.ProcessId);
            await Assert.That(service.CurrentLaunchBackups[0].OwnerProcessStartTimeUtcTicks)
                .IsNotNull();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Backup_and_commit_work_for_long_target_paths()
    {
        string tempDir = CreateTempDir();
        try
        {
            // The backup marker's filename derives from the target path, so a
            // deep target (the settings file under a long temp directory) must
            // not blow past the platform's per-filename length limit.
            string longDir = Path.Combine(tempDir, new string('a', 120), "settings");
            Directory.CreateDirectory(longDir);
            string targetFile = Path.Combine(longDir, "HarnessShifter-launcher.json");
            await File.WriteAllTextAsync(targetFile, "legacy content").ConfigureAwait(true);

            string backupDir = Path.Combine(tempDir, "backups");
            BackupService service = new BackupService(backupDir);

            await service.BackupAsync(targetFile).ConfigureAwait(true);
            await Assert.That(Directory.GetFiles(backupDir, "*.json")).Count().IsEqualTo(1);

            await service.RestoreOnExitAsync(persistConfig: true).ConfigureAwait(true);
            await Assert.That(Directory.GetFiles(backupDir, "*.json")).IsEmpty();

            // The committed file is untouched by the commit itself.
            await Assert.That(await File.ReadAllTextAsync(targetFile).ConfigureAwait(true)).IsEqualTo("legacy content");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Backup_does_not_duplicate_same_target()
    {
        string tempDir = CreateTempDir();
        try
        {
            string targetFile = Path.Combine(tempDir, "target.txt");
            await File.WriteAllTextAsync(targetFile, "content").ConfigureAwait(true);

            string backupDir = Path.Combine(tempDir, "backups");
            BackupService service = new BackupService(backupDir);

            await service.BackupAsync(targetFile).ConfigureAwait(true);
            await service.BackupAsync(targetFile).ConfigureAwait(true);

            await Assert.That(service.CurrentLaunchBackups).Count().IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Backup_records_null_bytes_for_missing_file()
    {
        string tempDir = CreateTempDir();
        try
        {
            string targetFile = Path.Combine(tempDir, "missing.txt");

            string backupDir = Path.Combine(tempDir, "backups");
            BackupService service = new BackupService(backupDir);

            await service.BackupAsync(targetFile).ConfigureAwait(true);

            await Assert.That(service.CurrentLaunchBackups[0].OriginalBytes).IsNull();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task Backup_persists_record_to_disk()
    {
        string tempDir = CreateTempDir();
        try
        {
            string targetFile = Path.Combine(tempDir, "target.txt");
            await File.WriteAllTextAsync(targetFile, "hello").ConfigureAwait(true);

            string backupDir = Path.Combine(tempDir, "backups");
            BackupService service = new BackupService(backupDir);

            await service.BackupAsync(targetFile).ConfigureAwait(true);

            string[] backupFiles = Directory.GetFiles(backupDir, "*.json");
            await Assert.That(backupFiles).Count().IsEqualTo(1);

            string json = await File.ReadAllTextAsync(backupFiles[0]).ConfigureAwait(true);
            BackupRecord? record = System.Text.Json.JsonSerializer.Deserialize<BackupRecord>(json);
            await Assert.That(record).IsNotNull();
            await Assert.That(record.TargetPath).IsEqualTo(targetFile);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task RestoreOnExit_restores_original_content()
    {
        string tempDir = CreateTempDir();
        try
        {
            string targetFile = Path.Combine(tempDir, "target.txt");
            await File.WriteAllTextAsync(targetFile, "original").ConfigureAwait(true);

            string backupDir = Path.Combine(tempDir, "backups");
            BackupService service = new BackupService(backupDir);

            await service.BackupAsync(targetFile).ConfigureAwait(true);
            await File.WriteAllTextAsync(targetFile, "modified").ConfigureAwait(true);

            await service.RestoreOnExitAsync(persistConfig: false).ConfigureAwait(true);

            string restored = await File.ReadAllTextAsync(targetFile).ConfigureAwait(true);
            await Assert.That(restored).IsEqualTo("original");
            await Assert.That(service.CurrentLaunchBackups).IsEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task RestoreOnExit_deletes_backup_files()
    {
        string tempDir = CreateTempDir();
        try
        {
            string targetFile = Path.Combine(tempDir, "target.txt");
            await File.WriteAllTextAsync(targetFile, "content").ConfigureAwait(true);

            string backupDir = Path.Combine(tempDir, "backups");
            BackupService service = new BackupService(backupDir);

            await service.BackupAsync(targetFile).ConfigureAwait(true);
            await service.RestoreOnExitAsync(persistConfig: false).ConfigureAwait(true);

            string[] backupFiles = Directory.Exists(backupDir) ? Directory.GetFiles(backupDir, "*.json") : [];
            await Assert.That(backupFiles).IsEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task SelfHeal_restores_unmarked_leftover_backups()
    {
        string tempDir = CreateTempDir();
        try
        {
            string targetFile = Path.Combine(tempDir, "target.txt");
            await File.WriteAllTextAsync(targetFile, "original").ConfigureAwait(true);

            string backupDir = Path.Combine(tempDir, "backups");
            Directory.CreateDirectory(backupDir);

            BackupRecord record = new BackupRecord(targetFile, System.Text.Encoding.UTF8.GetBytes("original"), Persisted: false);
            string backupPath = Path.Combine(backupDir, "test.json");
            string json = System.Text.Json.JsonSerializer.Serialize(record);
            await File.WriteAllTextAsync(backupPath, json).ConfigureAwait(true);

            await File.WriteAllTextAsync(targetFile, "corrupted").ConfigureAwait(true);

            BackupService service = new BackupService(backupDir, [targetFile]);
            await service.SelfHealAsync().ConfigureAwait(true);

            string restored = await File.ReadAllTextAsync(targetFile).ConfigureAwait(true);
            await Assert.That(restored).IsEqualTo("original");
            await Assert.That(File.Exists(backupPath)).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task SelfHeal_skips_a_marker_owned_by_a_live_process(bool includeStartTime)
    {
        string tempDir = CreateTempDir();
        try
        {
            string targetFile = Path.Combine(tempDir, "target.txt");
            await File.WriteAllTextAsync(targetFile, "original").ConfigureAwait(true);

            string backupDir = Path.Combine(tempDir, "backups");
            Directory.CreateDirectory(backupDir);
            BackupRecord record = new BackupRecord(
                targetFile, System.Text.Encoding.UTF8.GetBytes("original"), Persisted: false)
            {
                OwnerProcessId = Environment.ProcessId,
                OwnerProcessStartTimeUtcTicks = includeStartTime
                    ? CurrentProcessStartTicks()
                    : null,
            };
            string marker = Path.Combine(backupDir, "live.json");
            await File.WriteAllTextAsync(marker, System.Text.Json.JsonSerializer.Serialize(record))
                .ConfigureAwait(true);
            await File.WriteAllTextAsync(targetFile, "active launch profile").ConfigureAwait(true);

            BackupService service = new(backupDir, [targetFile]);
            await service.SelfHealAsync().ConfigureAwait(true);

            await Assert.That(await File.ReadAllTextAsync(targetFile).ConfigureAwait(true))
                .IsEqualTo("active launch profile");
            await Assert.That(File.Exists(marker)).IsTrue();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task SelfHeal_restores_a_marker_when_its_pid_was_reused_by_another_process()
    {
        string tempDir = CreateTempDir();
        try
        {
            string targetFile = Path.Combine(tempDir, "target.txt");
            await File.WriteAllTextAsync(targetFile, "corrupted").ConfigureAwait(true);

            string backupDir = Path.Combine(tempDir, "backups");
            Directory.CreateDirectory(backupDir);
            BackupRecord record = new BackupRecord(
                targetFile, System.Text.Encoding.UTF8.GetBytes("original"), Persisted: false)
            {
                OwnerProcessId = Environment.ProcessId,
                OwnerProcessStartTimeUtcTicks = CurrentProcessStartTicks() - TimeSpan.FromHours(1).Ticks,
            };
            string marker = Path.Combine(backupDir, "reused.json");
            await File.WriteAllTextAsync(marker, System.Text.Json.JsonSerializer.Serialize(record))
                .ConfigureAwait(true);

            BackupService service = new(backupDir, [targetFile]);
            await service.SelfHealAsync().ConfigureAwait(true);

            await Assert.That(await File.ReadAllTextAsync(targetFile).ConfigureAwait(true))
                .IsEqualTo("original");
            await Assert.That(File.Exists(marker)).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    private static long CurrentProcessStartTicks()
    {
        using System.Diagnostics.Process process = System.Diagnostics.Process.GetCurrentProcess();
        return process.StartTime.ToUniversalTime().Ticks;
    }

    private static (int ProcessId, long StartTimeUtcTicks) StartAndKillSleeper()
    {
        // Start a process that stays alive long enough to read its start time,
        // then kill it. A command that exits immediately can be gone before
        // StartTime is read, which throws on Linux.
        System.Diagnostics.ProcessStartInfo exitInfo = new(
            OperatingSystem.IsWindows() ? "ping" : "sleep");
        if (OperatingSystem.IsWindows())
        {
            exitInfo.ArgumentList.Add("-n");
            exitInfo.ArgumentList.Add("60");
            exitInfo.ArgumentList.Add("127.0.0.1");
            exitInfo.RedirectStandardOutput = true;
        }
        else
        {
            exitInfo.ArgumentList.Add("60");
        }

        exitInfo.UseShellExecute = false;
        using System.Diagnostics.Process exited = System.Diagnostics.Process.Start(exitInfo)!;
        try
        {
            return (
                exited.Id,
                exited.StartTime.ToUniversalTime().Ticks);
        }
        finally
        {
            if (!exited.HasExited)
            {
                exited.Kill(entireProcessTree: true);
            }

            exited.WaitForExit();
        }
    }

    [Test]
    public async Task SelfHeal_restores_a_marker_owned_by_an_exited_process()
    {
        string tempDir = CreateTempDir();
        try
        {
            (int exitedProcessId, long exitedProcessStartTicks) = StartAndKillSleeper();

            string targetFile = Path.Combine(tempDir, "target.txt");
            await File.WriteAllTextAsync(targetFile, "corrupted").ConfigureAwait(true);

            string backupDir = Path.Combine(tempDir, "backups");
            Directory.CreateDirectory(backupDir);
            BackupRecord record = new BackupRecord(
                targetFile, System.Text.Encoding.UTF8.GetBytes("original"), Persisted: false)
            {
                OwnerProcessId = exitedProcessId,
                OwnerProcessStartTimeUtcTicks = exitedProcessStartTicks,
            };
            string marker = Path.Combine(backupDir, "crashed.json");
            await File.WriteAllTextAsync(marker, System.Text.Json.JsonSerializer.Serialize(record))
                .ConfigureAwait(true);

            BackupService service = new(backupDir, [targetFile]);
            await service.SelfHealAsync().ConfigureAwait(true);

            await Assert.That(await File.ReadAllTextAsync(targetFile).ConfigureAwait(true))
                .IsEqualTo("original");
            await Assert.That(File.Exists(marker)).IsFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task SelfHeal_skips_persisted_leftover_backups()
    {
        string tempDir = CreateTempDir();
        try
        {
            string targetFile = Path.Combine(tempDir, "target.txt");
            await File.WriteAllTextAsync(targetFile, "current").ConfigureAwait(true);

            string backupDir = Path.Combine(tempDir, "backups");
            Directory.CreateDirectory(backupDir);

            BackupRecord record = new BackupRecord(targetFile, System.Text.Encoding.UTF8.GetBytes("old"), Persisted: true);
            string backupPath = Path.Combine(backupDir, "test.json");
            string json = System.Text.Json.JsonSerializer.Serialize(record);
            await File.WriteAllTextAsync(backupPath, json).ConfigureAwait(true);

            BackupService service = new BackupService(backupDir, [targetFile]);
            await service.SelfHealAsync().ConfigureAwait(true);

            string content = await File.ReadAllTextAsync(targetFile).ConfigureAwait(true);
            await Assert.That(content).IsEqualTo("current");
            await Assert.That(File.Exists(backupPath)).IsTrue();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task SelfHeal_restores_missing_file_from_backup()
    {
        string tempDir = CreateTempDir();
        try
        {
            string targetFile = Path.Combine(tempDir, "target.txt");

            string backupDir = Path.Combine(tempDir, "backups");
            Directory.CreateDirectory(backupDir);

            BackupRecord record = new BackupRecord(targetFile, System.Text.Encoding.UTF8.GetBytes("was here"), Persisted: false);
            string backupPath = Path.Combine(backupDir, "test.json");
            string json = System.Text.Json.JsonSerializer.Serialize(record);
            await File.WriteAllTextAsync(backupPath, json).ConfigureAwait(true);

            BackupService service = new BackupService(backupDir, [targetFile]);
            await service.SelfHealAsync().ConfigureAwait(true);

            string restored = await File.ReadAllTextAsync(targetFile).ConfigureAwait(true);
            await Assert.That(restored).IsEqualTo("was here");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task SelfHeal_refuses_a_marker_targeting_an_unowned_file()
    {
        string tempDir = CreateTempDir();
        try
        {
            // Simulate a hand-authored marker in the writable backups dir. The
            // default allowlist contains only the launcher's own files, so a
            // target reached through ".." must not be written or deleted.
            string victim = Path.Combine(tempDir, "victim.txt");
            await File.WriteAllTextAsync(victim, "do not touch").ConfigureAwait(true);

            string backupDir = Path.Combine(tempDir, "backups");
            Directory.CreateDirectory(backupDir);
            BackupRecord record = new(
                Path.Combine(backupDir, "..", "victim.txt"),
                System.Text.Encoding.UTF8.GetBytes("pwned"),
                Persisted: false);
            string marker = Path.Combine(backupDir, "evil.json");
            await File.WriteAllTextAsync(marker, System.Text.Json.JsonSerializer.Serialize(record)).ConfigureAwait(true);

            BackupService service = new BackupService(backupDir);
            await service.SelfHealAsync().ConfigureAwait(true);

            await Assert.That(await File.ReadAllTextAsync(victim).ConfigureAwait(true)).IsEqualTo("do not touch");
            await Assert.That(File.Exists(marker)).IsTrue();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    // Shares the constraint key with the other tests that mutate the real process
    // environment, so they never run concurrently.
    [NotInParallel("process-environment")]
    public async Task DefaultAllowedTargets_includes_junie_profile_honoring_JUNIE_HOME()
    {
        string tempDir = CreateTempDir();
        string? previous = Environment.GetEnvironmentVariable("JUNIE_HOME");
        try
        {
            string backupDir = Path.Combine(tempDir, "backups");
            string junieHome = Path.Combine(tempDir, "junie-home");

            Environment.SetEnvironmentVariable("JUNIE_HOME", junieHome);
            string[] withHome = BackupService.DefaultAllowedTargets(backupDir)
                .Select(Path.GetFullPath)
                .ToArray();
            string expectedWithHome = Path.GetFullPath(
                Path.Combine(junieHome, "models", "harness-shifter.json"));
            await Assert.That(withHome.Contains(expectedWithHome)).IsTrue();

            Environment.SetEnvironmentVariable("JUNIE_HOME", "   ");
            string[] withBlankHome = BackupService.DefaultAllowedTargets(backupDir)
                .Select(Path.GetFullPath)
                .ToArray();
            string expectedFallback = Path.GetFullPath(
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".junie",
                    "models",
                    "harness-shifter.json"));
            await Assert.That(withBlankHome.Contains(expectedFallback)).IsTrue();
        }
        finally
        {
            Environment.SetEnvironmentVariable("JUNIE_HOME", previous);
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    [NotInParallel("process-environment")]
    public async Task SelfHeal_restores_junie_profile_original_bytes_from_default_targets()
    {
        string tempDir = CreateTempDir();
        string? previous = Environment.GetEnvironmentVariable("JUNIE_HOME");
        try
        {
            string junieHome = Path.Combine(tempDir, "junie-home");
            Environment.SetEnvironmentVariable("JUNIE_HOME", junieHome);
            string profilePath = Path.Combine(junieHome, "models", "harness-shifter.json");
            Directory.CreateDirectory(Path.GetDirectoryName(profilePath)!);
            await File.WriteAllTextAsync(profilePath, "original profile").ConfigureAwait(true);

            string backupDir = Path.Combine(tempDir, "backups");
            Directory.CreateDirectory(backupDir);
            BackupRecord record = new(
                profilePath,
                System.Text.Encoding.UTF8.GetBytes("original profile"),
                Persisted: false);
            string marker = Path.Combine(backupDir, "junie.json");
            await File.WriteAllTextAsync(marker, System.Text.Json.JsonSerializer.Serialize(record))
                .ConfigureAwait(true);

            await File.WriteAllTextAsync(profilePath, "corrupted profile").ConfigureAwait(true);

            BackupService service = new(backupDir);
            await service.SelfHealAsync().ConfigureAwait(true);

            string restored = await File.ReadAllTextAsync(profilePath).ConfigureAwait(true);
            await Assert.That(restored).IsEqualTo("original profile");
            await Assert.That(File.Exists(marker)).IsFalse();
        }
        finally
        {
            Environment.SetEnvironmentVariable("JUNIE_HOME", previous);
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    [NotInParallel("process-environment")]
    public async Task SelfHeal_deletes_junie_profile_created_after_backup_from_default_targets()
    {
        string tempDir = CreateTempDir();
        string? previous = Environment.GetEnvironmentVariable("JUNIE_HOME");
        try
        {
            string junieHome = Path.Combine(tempDir, "junie-home");
            Environment.SetEnvironmentVariable("JUNIE_HOME", junieHome);
            string profilePath = Path.Combine(junieHome, "models", "harness-shifter.json");
            Directory.CreateDirectory(Path.GetDirectoryName(profilePath)!);

            string backupDir = Path.Combine(tempDir, "backups");
            Directory.CreateDirectory(backupDir);
            BackupRecord record = new(profilePath, null, Persisted: false);
            string marker = Path.Combine(backupDir, "junie.json");
            await File.WriteAllTextAsync(marker, System.Text.Json.JsonSerializer.Serialize(record))
                .ConfigureAwait(true);

            await File.WriteAllTextAsync(profilePath, "written by the launcher").ConfigureAwait(true);

            BackupService service = new(backupDir);
            await service.SelfHealAsync().ConfigureAwait(true);

            await Assert.That(File.Exists(profilePath)).IsFalse();
            await Assert.That(File.Exists(marker)).IsFalse();
        }
        finally
        {
            Environment.SetEnvironmentVariable("JUNIE_HOME", previous);
            Directory.Delete(tempDir, true);
        }
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
