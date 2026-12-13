using System.Reflection;

namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>
/// Version the host returns on its health route and the launcher checks.
/// Both read the version stamped on this shared assembly, so the two sides
/// cannot disagree within one build.
/// </summary>
public static class SessionServiceVersion
{
    /// <summary>Three-part product version of the session service contract.</summary>
    public static string Current { get; } =
        typeof(SessionServiceVersion).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
