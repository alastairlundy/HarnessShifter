namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>
/// The two kinds of request the service separates before any session lookup.
/// </summary>
public enum RequestKind
{
    /// <summary>A short one-shot request that joins no session.</summary>
    Auxiliary,

    /// <summary>A request that enters the session decision pipeline.</summary>
    Conversation,
}
