using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// Consults the session ID manager for a session identity. A null result is
/// the fail-open signal. The proxy forwards the request without a new header.
/// </summary>
public interface ISessionClassifyClient
{
    Task<ClassifyResponse?> ConsultAsync(
        string requestJson,
        string? harness,
        string? agent,
        CancellationToken cancellationToken);
}
