namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>
/// Harness and agent names a caller declares on a decision call. A missing
/// declaration stays distinct from a declared name. A request with no name
/// cannot continue a session registered with one, and a request with a name
/// cannot continue a session registered without it.
/// </summary>
/// <param name="Harness">Declared harness name, or null when the caller omits it.</param>
/// <param name="Agent">Declared agent name, or null when the caller omits it.</param>
/// <remarks>
/// Declarations can be stale. An agent can change silently during an
/// interactive text user interface or desktop run, and the service has no
/// proxy from which to read a replacement name. A stale declaration can
/// therefore continue a session that should have been new.
/// </remarks>
public readonly record struct SessionContext(string? Harness, string? Agent)
{
    /// <summary>A context in which neither name is declared.</summary>
    public static SessionContext Empty => default;
}
