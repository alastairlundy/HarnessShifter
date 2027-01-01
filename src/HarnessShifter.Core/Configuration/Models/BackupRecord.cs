namespace HarnessShifter.Core.Configuration;

public sealed record BackupRecord(
    string TargetPath,
    byte[]? OriginalBytes,
    bool Persisted)
{
    /// <summary>
    /// Process id of the launcher that wrote the marker, when known. Recovery
    /// leaves a marker alone while that process is still running.
    /// </summary>
    public int? OwnerProcessId { get; init; }

    /// <summary>
    /// UTC start time of the owning process, in ticks. Compared with the id so
    /// a reused pid never keeps a crashed launch's marker from recovering.
    /// </summary>
    public long? OwnerProcessStartTimeUtcTicks { get; init; }
}