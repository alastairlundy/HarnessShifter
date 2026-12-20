namespace HarnessShifter.Core.Settings;

/// <summary>
/// Cross-process exclusion for a read-modify-write transaction on a file. The
/// lock is a sibling file opened with <see cref="FileShare.None"/>: the OS
/// releases the handle when its owner exits, so a crashed process cannot leave
/// the resource permanently locked, and unlike a mutex the handle has no
/// thread affinity, so it stays valid across awaits. Callers must hold it from
/// the read that produces a snapshot through the write that commits it -
/// protecting only the final move leaves a window in which two processes can
/// read the same bytes and overwrite each other with stale snapshots.
/// </summary>
internal sealed class CrossProcessFileLock : IDisposable
{
    private const int RetryDelayMilliseconds = 10;
    private const int MaxAttempts = 3000; // 30 seconds at 10 ms per attempt.

    private readonly FileStream _handle;

    private CrossProcessFileLock(FileStream handle)
    {
        _handle = handle;
    }

    /// <summary>Acquires the lock, waiting while another process or thread holds it.</summary>
    public static CrossProcessFileLock Acquire(string lockFilePath)
    {
        PrepareDirectory(lockFilePath);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return new CrossProcessFileLock(
                    new FileStream(lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException) when (attempt < MaxAttempts)
            {
                // The only expected failure here is a sharing violation. Bound
                // the wait so a genuine, repeating I/O error surfaces instead
                // of spinning forever.
                Thread.Sleep(RetryDelayMilliseconds);
            }
        }
    }

    /// <summary>
    /// Asynchronous counterpart of <see cref="Acquire(string)"/>. A caller
    /// that prefers to skip the work passes a smaller
    /// <paramref name="maxAttempts"/>. It handles the
    /// <see cref="IOException"/> the method throws when attempts run out.
    /// </summary>
    public static async Task<CrossProcessFileLock> AcquireAsync(
        string lockFilePath,
        CancellationToken cancellationToken = default,
        int maxAttempts = MaxAttempts)
    {
        PrepareDirectory(lockFilePath);
        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new CrossProcessFileLock(
                    new FileStream(lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                await Task.Delay(RetryDelayMilliseconds, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        _handle.Dispose();
    }

    private static void PrepareDirectory(string lockFilePath)
    {
        string? directory = Path.GetDirectoryName(lockFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }
}
