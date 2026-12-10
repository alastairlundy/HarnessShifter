using System.Text.Json.Serialization;
using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.SessionIdManager.Endpoints;

/// <summary>
/// Maps the read and retire routes for registered sessions. Listing returns
/// one entry per chain, metadata aggregates a session's chains, and delete
/// removes all of them. Every route takes the host's tree lock.
/// </summary>
public static class SessionEndpoints
{
    /// <summary>Route that lists one entry per registered chain.</summary>
    public const string ListingPath = "/sessions";

    /// <summary>Route for metadata and deletion of one session identifier.</summary>
    public const string SessionPath = "/sessions/{sessionId}";

    /// <summary>Registers the listing, metadata, and deletion routes.</summary>
    public static void MapSessionEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet(ListingPath, List);
        app.MapGet(SessionPath, GetMetadata);
        app.MapDelete(SessionPath, Delete);
    }

    private static IResult List(PrefixTree tree, Program.SessionTreeLock treeLock)
    {
        IReadOnlyList<PrefixTree.ChainEntry> chains = treeLock.Run(tree.List);
        List<ChainEntryResponse> response = new(chains.Count);
        foreach (PrefixTree.ChainEntry chain in chains)
        {
            response.Add(new ChainEntryResponse(chain.SessionId, chain.HistoryHash));
        }

        return Results.Ok(response);
    }

    private static IResult GetMetadata(
        string sessionId,
        SessionFlow flow,
        Program.SessionTreeLock treeLock)
    {
        SessionMetadata? metadata = treeLock.Run(() =>
            flow.TryGetMetadata(sessionId, out SessionMetadata? found) ? found : null);
        if (metadata is null)
        {
            return Results.NotFound();
        }

        return Results.Ok(new MetadataResponse(
            metadata.SessionId,
            metadata.CreatedAtUtc,
            metadata.LastActivityUtc,
            metadata.MessageCount,
            metadata.Harness,
            metadata.Agent,
            metadata.ChainHashes));
    }

    private static IResult Delete(
        string sessionId,
        SessionFlow flow,
        Program.SessionTreeLock treeLock) =>
        treeLock.Run(() => flow.Delete(sessionId)) ? Results.NoContent() : Results.NotFound();

    // Named fields keep the response contract independent of the serializer's
    // naming policy.
    private sealed record ChainEntryResponse(
        [property: JsonPropertyName("sessionId")] string SessionId,
        [property: JsonPropertyName("historyHash")] string HistoryHash);

    private sealed record MetadataResponse(
        [property: JsonPropertyName("sessionId")] string SessionId,
        [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
        [property: JsonPropertyName("lastActivity")] DateTimeOffset LastActivity,
        [property: JsonPropertyName("messageCount")] int MessageCount,
        [property: JsonPropertyName("harness")] string? Harness,
        [property: JsonPropertyName("agent")] string? Agent,
        [property: JsonPropertyName("historyHashes")] IReadOnlyList<string> HistoryHashes);
}
