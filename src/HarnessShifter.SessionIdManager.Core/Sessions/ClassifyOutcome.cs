namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>
/// Result of one classify call. <see cref="SessionId"/> is the identifier the
/// caller applies to its request. <see cref="Forked"/> reports whether the
/// service minted a new identifier for a conversation. A continued conversation
/// and an auxiliary request both carry false.
/// </summary>
/// <param name="SessionId">Identifier minted or continued by the classify call.</param>
/// <param name="Kind">Kind of request the call classified.</param>
/// <param name="Forked">Whether a fresh identifier was minted for a conversation.</param>
public readonly record struct ClassifyOutcome(string SessionId, RequestKind Kind, bool Forked);
