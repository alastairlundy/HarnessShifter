namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// Cross-process exclusion for a registry read-modify-write. The lock is a
/// sibling file opened with <see cref="FileShare.None"/>, so the OS releases it
/// when a crashed process exits. The handle has no thread affinity and stays
/// valid across awaits. A caller holds it from the read that produces a
/// snapshot through the write that commits it.
/// </summary>
internal sealed class ProxyFileLock : IDisposable
{
    private const int RetryDelayMilliseconds = 10;
    private const int MaxAttempts = 3000;

    private readonly FileStream _handle;

    private ProxyFileLock(FileStream handle)
    {
        _handle = handle;
    }

    /// <summary>Acquires the lock, waiting while another holder has it.</summary>
    public static async Task<ProxyFileLock> AcquireAsync(
        string lockFilePath,
        CancellationToken cancellationToken = default)
    {
        string? directory = Path.GetDirectoryName(lockFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new ProxyFileLock(new FileStream(
                    lockFilePath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None));
            }
            catch (IOException) when (attempt < MaxAttempts)
            {
                await Task.Delay(RetryDelayMilliseconds, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        _handle.Dispose();
    }
}
