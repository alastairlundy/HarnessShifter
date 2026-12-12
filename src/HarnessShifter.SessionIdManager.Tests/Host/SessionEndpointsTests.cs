using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionIdManager.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HarnessShifter.SessionIdManager.Tests.Host;

/// <summary>
/// Host tests for the session read and retire routes. They build the real
/// application, drive it through an in-memory TestServer, and register
/// sessions through the decision route first.
/// </summary>
public class SessionEndpointsTests
{
    private const string LoopbackUrl = "http://127.0.0.1:0";
    private const string FirstBody =
        """{"model":"gpt-test","messages":[{"role":"system","content":"Rules"},{"role":"user","content":"Alpha"}]}""";
    private const string DivergedBody =
        """{"model":"gpt-test","messages":[{"role":"system","content":"Rules"},{"role":"user","content":"Beta"}]}""";
    private const string OtherBody =
        """{"model":"gpt-test","messages":[{"role":"system","content":"Different"},{"role":"user","content":"Gamma"}]}""";
    private const string AuxiliaryBody =
        """{"model":"gpt-test","messages":[{"role":"user","content":"short"}],"max_tokens":8}""";

    [Test]
    public async Task Listing_is_empty_before_any_session_is_registered()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();

            JsonArray entries = await GetJsonAsync(client, SessionEndpoints.ListingPath).ConfigureAwait(false);
            await Assert.That(entries.Count).IsEqualTo(0);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Listing_returns_one_entry_per_registered_chain()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();

            JsonObject first = await PostDecisionAsync(client, FirstBody).ConfigureAwait(false);
            await PostDecisionAsync(client, DivergedBody).ConfigureAwait(false);
            await PostDecisionAsync(client, OtherBody).ConfigureAwait(false);

            JsonArray entries = await GetJsonAsync(client, SessionEndpoints.ListingPath).ConfigureAwait(false);
            string firstId = first["sessionId"]!.GetValue<string>();
            JsonNode?[] firstEntries = entries
                .Where(entry => string.Equals(
                    entry!["sessionId"]!.GetValue<string>(), firstId, StringComparison.Ordinal))
                .ToArray();

            await Assert.That(entries.Count).IsEqualTo(3);
            await Assert.That(firstEntries.Length).IsEqualTo(2);
            await Assert.That(firstEntries.Select(entry => entry!["historyHash"]!.GetValue<string>())
                .Distinct(StringComparer.Ordinal).Count()).IsEqualTo(2);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Metadata_aggregates_all_chains_of_a_session()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();

            JsonObject first = await PostDecisionAsync(
                client, FirstBody, harness: "opencode", agent: "main").ConfigureAwait(false);
            await PostDecisionAsync(
                client, DivergedBody, harness: "opencode", agent: "main").ConfigureAwait(false);
            string sessionId = first["sessionId"]!.GetValue<string>();

            JsonObject metadata = await GetJsonObjectAsync(
                client, SessionEndpoints.SessionPath.Replace("{sessionId}", sessionId, StringComparison.Ordinal))
                .ConfigureAwait(false);

            await Assert.That(metadata["sessionId"]!.GetValue<string>()).IsEqualTo(sessionId);
            await Assert.That(metadata["harness"]!.GetValue<string>()).IsEqualTo("opencode");
            await Assert.That(metadata["agent"]!.GetValue<string>()).IsEqualTo("main");
            await Assert.That(metadata["messageCount"]!.GetValue<int>()).IsEqualTo(4);
            await Assert.That(metadata["historyHashes"]!.AsArray().Count).IsEqualTo(2);

            DateTimeOffset createdAt = metadata["createdAt"]!.GetValue<DateTimeOffset>();
            DateTimeOffset lastActivity = metadata["lastActivity"]!.GetValue<DateTimeOffset>();
            await Assert.That(createdAt.Offset).IsEqualTo(TimeSpan.Zero);
            await Assert.That(lastActivity.Offset).IsEqualTo(TimeSpan.Zero);
            await Assert.That(lastActivity).IsGreaterThanOrEqualTo(createdAt);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Metadata_returns_not_found_for_unknown_and_auxiliary_identifiers()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();
            JsonObject auxiliary = await PostDecisionAsync(client, AuxiliaryBody).ConfigureAwait(false);

            string[] ids = [auxiliary["sessionId"]!.GetValue<string>(), "ses_unknown"];
            foreach (string id in ids)
            {
                using HttpResponseMessage response = await client.GetAsync(
                    SessionEndpoints.SessionPath.Replace("{sessionId}", id, StringComparison.Ordinal))
                    .ConfigureAwait(false);

                await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
            }
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Delete_removes_every_chain_and_a_matching_request_mints_fresh()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();

            JsonObject first = await PostDecisionAsync(client, FirstBody).ConfigureAwait(false);
            await PostDecisionAsync(client, DivergedBody).ConfigureAwait(false);
            await PostDecisionAsync(client, OtherBody).ConfigureAwait(false);
            string sessionId = first["sessionId"]!.GetValue<string>();

            using HttpResponseMessage deleted = await client.DeleteAsync(
                SessionEndpoints.SessionPath.Replace("{sessionId}", sessionId, StringComparison.Ordinal))
                .ConfigureAwait(false);
            await Assert.That(deleted.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

            JsonArray remaining = await GetJsonAsync(client, SessionEndpoints.ListingPath).ConfigureAwait(false);
            await Assert.That(remaining.Count).IsEqualTo(1);
            await Assert.That(remaining[0]!["sessionId"]!.GetValue<string>()).IsNotEqualTo(sessionId);

            JsonObject reminted = await PostDecisionAsync(client, FirstBody).ConfigureAwait(false);
            await Assert.That(reminted["sessionId"]!.GetValue<string>()).IsNotEqualTo(sessionId);
            await Assert.That(reminted["forked"]!.GetValue<bool>()).IsTrue();

            using HttpResponseMessage again = await client.DeleteAsync(
                SessionEndpoints.SessionPath.Replace("{sessionId}", sessionId, StringComparison.Ordinal))
                .ConfigureAwait(false);
            await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Delete_on_an_auxiliary_identifier_returns_not_found()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();
            JsonObject auxiliary = await PostDecisionAsync(client, AuxiliaryBody).ConfigureAwait(false);

            using HttpResponseMessage response = await client.DeleteAsync(
                SessionEndpoints.SessionPath.Replace(
                    "{sessionId}", auxiliary["sessionId"]!.GetValue<string>(), StringComparison.Ordinal))
                .ConfigureAwait(false);

            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Enabled_evidence_log_receives_the_deletion_event()
    {
        string directory = CreateTempDir();
        string sinkPath = Path.Combine(directory, "evidence.ndjson");
        File.WriteAllText(
            ServiceSettings.GetConfigFilePath(directory),
            JsonSerializer.Serialize(new { loggingEnabled = true, logSinkPath = sinkPath }));
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();
            JsonObject decision = await PostDecisionAsync(client, FirstBody).ConfigureAwait(false);
            string sessionId = decision["sessionId"]!.GetValue<string>();

            using HttpResponseMessage response = await client.DeleteAsync(
                SessionEndpoints.SessionPath.Replace("{sessionId}", sessionId, StringComparison.Ordinal))
                .ConfigureAwait(false);
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

            JsonObject[] entries = File.ReadAllLines(sinkPath)
                .Select(line => JsonNode.Parse(line)!.AsObject())
                .ToArray();
            JsonObject deletion = entries.Single(entry =>
                string.Equals(entry["event"]?.GetValue<string>(), "delete", StringComparison.Ordinal));
            await Assert.That(deletion["sessionId"]!.GetValue<string>()).IsEqualTo(sessionId);
            await Assert.That(File.ReadAllText(sinkPath).Contains("Alpha", StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<JsonObject> PostDecisionAsync(
        HttpClient client,
        string body,
        string? harness = null,
        string? agent = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, ServiceSettings.DefaultEndpointPath)
        {
            Content = JsonBody(body),
        };
        if (harness is not null)
        {
            request.Headers.Add(DecisionEndpoint.HarnessHeader, harness);
        }

        if (agent is not null)
        {
            request.Headers.Add(DecisionEndpoint.AgentHeader, agent);
        }

        using HttpResponseMessage response = await client.SendAsync(request).ConfigureAwait(false);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false))!.AsObject();
    }

    private static async Task<JsonArray> GetJsonAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.GetAsync(path).ConfigureAwait(false);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false))!.AsArray();
    }

    private static async Task<JsonObject> GetJsonObjectAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.GetAsync(path).ConfigureAwait(false);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false))!.AsObject();
    }

    private static StringContent JsonBody(string body) => new(body, Encoding.UTF8, "application/json");

    private static string CreateTempDir()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"hshifter-sessionid-endpoints-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
