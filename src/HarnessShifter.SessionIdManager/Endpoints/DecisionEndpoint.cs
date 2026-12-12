using System.Text.Json;
using System.Text.Json.Serialization;
using HarnessShifter.SessionIdManager.Core.Sessions;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace HarnessShifter.SessionIdManager.Endpoints;

/// <summary>
/// Maps the decision route. The endpoint reads a Chat Completions body as raw
/// JSON, takes harness and agent declarations from request headers, and returns
/// the session decision.
/// </summary>
public static class DecisionEndpoint
{
    /// <summary>Header carrying the caller's harness declaration.</summary>
    public const string HarnessHeader = "X-Session-Harness";

    /// <summary>Header carrying the caller's agent declaration.</summary>
    public const string AgentHeader = "X-Session-Agent";

    /// <summary>Registers the decision route at the path from service settings.</summary>
    public static void MapDecisionEndpoint(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        ServiceSettings settings = app.Services.GetRequiredService<ServiceSettings>();
        try
        {
            app.MapPost(settings.EndpointPath, HandleAsync);
        }
        catch (RoutePatternException exception)
        {
            // Settings validation rejects malformed templates, but the host
            // must never fail to start over one: fall back to the default
            // route. (Settings warning for the bad value is logged by the
            // host at startup.)
            app.Logger.LogWarning(
                exception,
                "Invalid decision endpoint path '{EndpointPath}'; using default '{DefaultPath}'.",
                settings.EndpointPath,
                ServiceSettings.DefaultEndpointPath);
            app.MapPost(ServiceSettings.DefaultEndpointPath, HandleAsync);
        }
    }

    private static async Task<IResult> HandleAsync(
        HttpRequest request,
        ServiceSettings settings,
        SessionFlow flow,
        Program.SessionTreeLock treeLock)
    {
        JsonElement body;
        try
        {
            using JsonDocument document = await JsonDocument.ParseAsync(request.Body).ConfigureAwait(false);
            body = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (body.ValueKind != JsonValueKind.Object)
        {
            return Results.BadRequest();
        }

        RequestKind kind = Classification.Classify(body, settings);
        SessionContext context = new(
            ReadDeclaration(request, HarnessHeader),
            ReadDeclaration(request, AgentHeader));

        SessionDecision decision = treeLock.Run(() => flow.Decide(body, kind, context));
        return Results.Ok(new DecisionResponse(
            decision.SessionId,
            KindName(decision.Kind),
            decision.Forked));
    }

    private static string? ReadDeclaration(HttpRequest request, string headerName)
    {
        if (!request.Headers.TryGetValue(headerName, out StringValues values))
        {
            return null;
        }

        string? value = values.FirstOrDefault();
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string KindName(RequestKind kind) => kind switch
    {
        RequestKind.Auxiliary => "auxiliary",
        RequestKind.Conversation => "conversation",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    // Named fields keep the response contract independent of the serializer's
    // naming policy.
    private sealed record DecisionResponse(
        [property: JsonPropertyName("sessionId")] string SessionId,
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("forked")] bool Forked);
}
