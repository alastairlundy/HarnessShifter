using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionIdManager.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HarnessShifter.SessionIdManager.Tests.Host;

/// <summary>
/// Exercises every route through one host running inside the test process on
/// an in-memory TestServer (no socket is bound). A scripted sequence registers
/// chains with decisions and then reads and retires them through the
/// management routes. Real loopback binding is covered by the separate
/// socket integration suite.
/// </summary>
public class InMemoryHostTests
{
    private const string FirstBody =
        """{"model":"gpt-test","messages":[{"role":"system","content":"Rules"},{"role":"user","content":"Alpha"}]}""";

    private const string DivergedBody =
        """{"model":"gpt-test","messages":[{"role":"system","content":"Rules"},{"role":"user","content":"Beta"}]}""";

    private const string AuxiliaryBody =
        """{"model":"gpt-test","messages":[{"role":"user","content":"short"}],"max_tokens":8}""";

    [Test]
    public async Task Decision_listing_metadata_and_delete_share_one_consistent_session()
    {
        InMemoryHostFixture host = await InMemoryHostFixture.StartAsync().ConfigureAwait(false);
        try
        {
            string sessionId = await RegisterChainsAsync(host).ConfigureAwait(false);
            await AssertListingAsync(host, sessionId).ConfigureAwait(false);
            await AssertMetadataAsync(host, sessionId).ConfigureAwait(false);
            await RetireAndRemintAsync(host, sessionId).ConfigureAwait(false);
        }
        finally
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public async Task Malformed_decision_bodies_return_bad_request_without_registering_chains()
    {
        InMemoryHostFixture host = await InMemoryHostFixture.StartAsync().ConfigureAwait(false);
        try
        {
            string[] bodies = ["{not json", "", "[]", "null", "\"text\"", "42"];
            foreach (string body in bodies)
            {
                using HttpResponseMessage response = await host.PostDecisionAsync(body).ConfigureAwait(false);
                await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
            }

            JsonArray entries = await ReadListingAsync(host).ConfigureAwait(false);
            await Assert.That(entries.Count).IsEqualTo(0);
        }
        finally
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public async Task Auxiliary_decisions_are_unregistered_and_invisible_to_management()
    {
        InMemoryHostFixture host = await InMemoryHostFixture.StartAsync().ConfigureAwait(false);
        try
        {
            using HttpResponseMessage decisionResponse = await host.PostDecisionAsync(AuxiliaryBody)
                .ConfigureAwait(false);
            await Assert.That(decisionResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
            JsonObject decision = await InMemoryHostFixture.ReadObjectAsync(decisionResponse).ConfigureAwait(false);
            string sessionId = decision["sessionId"]!.GetValue<string>();
            await Assert.That(sessionId.StartsWith("ses_", StringComparison.Ordinal)).IsTrue();
            await Assert.That(decision["kind"]!.GetValue<string>()).IsEqualTo("auxiliary");
            await Assert.That(decision["forked"]!.GetValue<bool>()).IsFalse();

            string sessionPath = SessionPath(sessionId);
            using HttpResponseMessage metadataResponse = await host.GetAsync(sessionPath).ConfigureAwait(false);
            await Assert.That(metadataResponse.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

            using HttpResponseMessage deleteResponse = await host.DeleteAsync(sessionPath).ConfigureAwait(false);
            await Assert.That(deleteResponse.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

            JsonArray entries = await ReadListingAsync(host).ConfigureAwait(false);
            await Assert.That(entries.Count).IsEqualTo(0);
        }
        finally
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public async Task Unknown_session_identifiers_are_not_found_on_metadata_and_delete()
    {
        InMemoryHostFixture host = await InMemoryHostFixture.StartAsync().ConfigureAwait(false);
        try
        {
            string sessionPath = SessionPath("ses_unknown");
            using HttpResponseMessage metadataResponse = await host.GetAsync(sessionPath).ConfigureAwait(false);
            await Assert.That(metadataResponse.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

            using HttpResponseMessage deleteResponse = await host.DeleteAsync(sessionPath).ConfigureAwait(false);
            await Assert.That(deleteResponse.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        }
        finally
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public async Task Health_is_available_and_non_loopback_binding_is_refused()
    {
        InMemoryHostFixture host = await InMemoryHostFixture.StartAsync().ConfigureAwait(false);
        try
        {
            using HttpResponseMessage healthResponse = await host.GetAsync(Program.HealthPath)
                .ConfigureAwait(false);
            await Assert.That(healthResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
            string body = await healthResponse.Content.ReadAsStringAsync().ConfigureAwait(false);
            await Assert.That(body.Contains("\"status\":\"ok\"", StringComparison.Ordinal)).IsTrue();
            await Assert.That(body.Contains("\"service\":\"" + ServiceSettings.HealthServiceIdentifier + "\"", StringComparison.Ordinal)).IsTrue();

            await Assert.That(() => Program.CreateApp(["--urls", "http://0.0.0.0:0"], host.ConfigDirectory))
                .Throws<InvalidOperationException>();
            await Assert.That(() => Program.CreateApp(["--urls", "http://[::]:0"], host.ConfigDirectory))
                .Throws<InvalidOperationException>();
        }
        finally
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static string SessionPath(string sessionId) =>
        SessionEndpoints.SessionPath.Replace("{sessionId}", sessionId, StringComparison.Ordinal);

    private static async Task<JsonArray> ReadListingAsync(InMemoryHostFixture host)
    {
        using HttpResponseMessage response = await host.GetAsync(SessionEndpoints.ListingPath)
            .ConfigureAwait(false);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        return await InMemoryHostFixture.ReadArrayAsync(response).ConfigureAwait(false);
    }

    private static async Task<string> RegisterChainsAsync(InMemoryHostFixture host)
    {
        using HttpResponseMessage firstResponse = await host.PostDecisionAsync(
            FirstBody, harness: "opencode", agent: "main").ConfigureAwait(false);
        await Assert.That(firstResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
        JsonObject first = await InMemoryHostFixture.ReadObjectAsync(firstResponse).ConfigureAwait(false);
        string sessionId = first["sessionId"]!.GetValue<string>();
        await Assert.That(sessionId.StartsWith("ses_", StringComparison.Ordinal)).IsTrue();
        await Assert.That(sessionId.Length).IsEqualTo(30);
        await Assert.That(first["kind"]!.GetValue<string>()).IsEqualTo("conversation");
        await Assert.That(first["forked"]!.GetValue<bool>()).IsTrue();
        await Assert.That(first.Count).IsEqualTo(3);

        using HttpResponseMessage repeatResponse = await host.PostDecisionAsync(
            FirstBody, harness: "opencode", agent: "main").ConfigureAwait(false);
        JsonObject repeated = await InMemoryHostFixture.ReadObjectAsync(repeatResponse).ConfigureAwait(false);
        await Assert.That(repeated["sessionId"]!.GetValue<string>()).IsEqualTo(sessionId);
        await Assert.That(repeated["forked"]!.GetValue<bool>()).IsFalse();

        using HttpResponseMessage divergedResponse = await host.PostDecisionAsync(
            DivergedBody, harness: "opencode", agent: "main").ConfigureAwait(false);
        JsonObject diverged = await InMemoryHostFixture.ReadObjectAsync(divergedResponse).ConfigureAwait(false);
        await Assert.That(diverged["sessionId"]!.GetValue<string>()).IsEqualTo(sessionId);
        await Assert.That(diverged["forked"]!.GetValue<bool>()).IsFalse();
        return sessionId;
    }

    private static async Task AssertListingAsync(InMemoryHostFixture host, string sessionId)
    {
        JsonArray entries = await ReadListingAsync(host).ConfigureAwait(false);
        JsonNode?[] sessionEntries = entries
            .Where(entry => string.Equals(
                entry!["sessionId"]!.GetValue<string>(), sessionId, StringComparison.Ordinal))
            .ToArray();
        await Assert.That(entries.Count).IsEqualTo(2);
        await Assert.That(sessionEntries.Length).IsEqualTo(2);
        await Assert.That(sessionEntries
            .Select(entry => entry!["historyHash"]!.GetValue<string>())
            .Distinct(StringComparer.Ordinal)
            .Count()).IsEqualTo(2);
    }

    private static async Task AssertMetadataAsync(InMemoryHostFixture host, string sessionId)
    {
        using HttpResponseMessage response = await host.GetAsync(SessionPath(sessionId))
            .ConfigureAwait(false);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        JsonObject metadata = await InMemoryHostFixture.ReadObjectAsync(response).ConfigureAwait(false);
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

    private static async Task RetireAndRemintAsync(InMemoryHostFixture host, string sessionId)
    {
        string sessionPath = SessionPath(sessionId);
        using HttpResponseMessage deleteResponse = await host.DeleteAsync(sessionPath).ConfigureAwait(false);
        await Assert.That(deleteResponse.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        using HttpResponseMessage missingResponse = await host.GetAsync(sessionPath).ConfigureAwait(false);
        await Assert.That(missingResponse.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        using HttpResponseMessage secondDelete = await host.DeleteAsync(sessionPath).ConfigureAwait(false);
        await Assert.That(secondDelete.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        JsonArray remaining = await ReadListingAsync(host).ConfigureAwait(false);
        await Assert.That(remaining.Count).IsEqualTo(0);

        using HttpResponseMessage remintResponse = await host.PostDecisionAsync(
            FirstBody, harness: "opencode", agent: "main").ConfigureAwait(false);
        JsonObject reminted = await InMemoryHostFixture.ReadObjectAsync(remintResponse).ConfigureAwait(false);
        await Assert.That(reminted["sessionId"]!.GetValue<string>()).IsNotEqualTo(sessionId);
        await Assert.That(reminted["forked"]!.GetValue<bool>()).IsTrue();
    }

    /// <summary>
    /// Starts the session service in the test process on an in-memory
    /// TestServer; no socket is bound. Each instance owns a temporary config
    /// directory. Settings and session state stay isolated between tests.
    /// </summary>
    public sealed class InMemoryHostFixture : IAsyncDisposable
    {
        private const string LoopbackUrl = "http://127.0.0.1:0";

        private readonly string _configDirectory;
        private readonly WebApplication _app;

        private InMemoryHostFixture(string configDirectory, WebApplication app)
        {
            _configDirectory = configDirectory;
            _app = app;
            Client = app.GetTestServer().CreateClient();
        }

        public HttpClient Client { get; }

        public string ConfigDirectory => _configDirectory;

        public ServiceSettings Settings => _app.Services.GetRequiredService<ServiceSettings>();

        public static async Task<InMemoryHostFixture> StartAsync(Func<string, string>? configJson = null)
        {
            string configDirectory = Path.Combine(
                Path.GetTempPath(),
                $"hshifter-session-integration-{Guid.NewGuid():N}");
            Directory.CreateDirectory(configDirectory);
            string? json = configJson?.Invoke(configDirectory);
            if (json is not null)
            {
                File.WriteAllText(ServiceSettings.GetConfigFilePath(configDirectory), json);
            }

            WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], configDirectory, static builder => builder.WebHost.UseTestServer());
            try
            {
                await app.StartAsync().ConfigureAwait(false);
                return new InMemoryHostFixture(configDirectory, app);
            }
            catch
            {
                await app.DisposeAsync().ConfigureAwait(false);
                Directory.Delete(configDirectory, recursive: true);
                throw;
            }
        }

        public Task<HttpResponseMessage> GetAsync(string path) => Client.GetAsync(path);

        public Task<HttpResponseMessage> DeleteAsync(string path) => Client.DeleteAsync(path);

        public async Task<HttpResponseMessage> PostDecisionAsync(
            string body,
            string? harness = null,
            string? agent = null,
            string path = ServiceSettings.DefaultEndpointPath)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, path)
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

            return await Client.SendAsync(request).ConfigureAwait(false);
        }

        public static StringContent JsonBody(string body) => new(body, Encoding.UTF8, "application/json");

        public static async Task<JsonObject> ReadObjectAsync(HttpResponseMessage response)
        {
            string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            return JsonNode.Parse(text)!.AsObject();
        }

        public static async Task<JsonArray> ReadArrayAsync(HttpResponseMessage response)
        {
            string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            return JsonNode.Parse(text)!.AsArray();
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(_configDirectory, recursive: true);
        }
    }
}
