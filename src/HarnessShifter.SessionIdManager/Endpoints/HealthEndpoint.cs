using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.SessionIdManager.Endpoints;

/// <summary>
/// Maps the health route. The launcher uses the service identifier and
/// version in this body to decide whether a live instance is reusable.
/// </summary>
public static class HealthEndpoint
{
    /// <summary>Registers the health route at <see cref="Program.HealthPath"/>.</summary>
    public static void MapHealthEndpoint(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet(
            Program.HealthPath,
            () => Results.Ok(new HealthResponse(
                "ok",
                ServiceSettings.HealthServiceIdentifier,
                SessionServiceVersion.Current)));
    }
}
