namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>
/// Read view of a registered session. The timestamps and the declared harness
/// and agent come from the state SessionFlow keeps for the session; the chain
/// hashes list one entry per chain the tree still owns.
/// </summary>
/// <param name="SessionId">Identifier owning the chains.</param>
/// <param name="CreatedAtUtc">Time the session was first registered.</param>
/// <param name="LastActivityUtc">Time of the last classify call on the session.</param>
/// <param name="MessageCount">Registered messages across all the session's chains.</param>
/// <param name="Harness">Declared harness name, or null when omitted.</param>
/// <param name="Agent">Declared agent name, or null when omitted.</param>
/// <param name="ChainHashes">History hash of each chain the session owns.</param>
public sealed record SessionMetadata(
    string SessionId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset LastActivityUtc,
    int MessageCount,
    string? Harness,
    string? Agent,
    IReadOnlyList<string> ChainHashes);
