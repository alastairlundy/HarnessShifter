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
/// Host tests for the decision route. They build the real application and
/// drive it through an in-memory TestServer, so routing, settings, and the
/// tree lock come from the running service without binding a socket.
/// </summary>
public class DecisionEndpointTests
{
    private const string LoopbackUrl = "http://127.0.0.1:0";
    private const string ConversationBodyText =
        """{"model":"gpt-test","messages":[{"role":"system","content":"Rules"},{"role":"user","content":"Hello"}]}""";

    [Test]
    public async Task Decision_endpoint_returns_identifier_kind_and_forked_flag()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();

            JsonObject decision = await PostDecisionAsync(
                client, ConversationBodyText, ServiceSettings.DefaultEndpointPath).ConfigureAwait(false);

            string sessionId = decision["sessionId"]!.GetValue<string>();
            await Assert.That(sessionId.StartsWith("ses_", StringComparison.Ordinal)).IsTrue();
            await Assert.That(sessionId.Length).IsEqualTo(30);
            await Assert.That(decision["kind"]!.GetValue<string>()).IsEqualTo("conversation");
            await Assert.That(decision["forked"]!.GetValue<bool>()).IsTrue();
            await Assert.That(decision.Count).IsEqualTo(3);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Harness_and_agent_headers_reach_the_continuation_policy()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();
            string path = ServiceSettings.DefaultEndpointPath;

            JsonObject first = await PostDecisionAsync(
                client, ConversationBodyText, path, harness: "opencode", agent: "main").ConfigureAwait(false);
            JsonObject repeated = await PostDecisionAsync(
                client, ConversationBodyText, path, harness: "opencode", agent: "main").ConfigureAwait(false);
            JsonObject otherHarness = await PostDecisionAsync(
                client, ConversationBodyText, path, harness: "kilo", agent: "main").ConfigureAwait(false);
            JsonObject otherAgent = await PostDecisionAsync(
                client, ConversationBodyText, path, harness: "opencode", agent: "review").ConfigureAwait(false);
            JsonObject omitted = await PostDecisionAsync(client, ConversationBodyText, path).ConfigureAwait(false);

            string firstId = first["sessionId"]!.GetValue<string>();
            await Assert.That(repeated["sessionId"]!.GetValue<string>()).IsEqualTo(firstId);
            await Assert.That(repeated["forked"]!.GetValue<bool>()).IsFalse();
            await Assert.That(otherHarness["sessionId"]!.GetValue<string>()).IsNotEqualTo(firstId);
            await Assert.That(otherHarness["forked"]!.GetValue<bool>()).IsTrue();
            await Assert.That(otherAgent["sessionId"]!.GetValue<string>()).IsNotEqualTo(firstId);
            await Assert.That(otherAgent["sessionId"]!.GetValue<string>())
                .IsNotEqualTo(otherHarness["sessionId"]!.GetValue<string>());
            await Assert.That(omitted["sessionId"]!.GetValue<string>()).IsNotEqualTo(firstId);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Auxiliary_body_returns_unregistered_identifier()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();
            const string body =
                """{"model":"gpt-test","messages":[{"role":"user","content":"short"}],"max_tokens":8}""";

            JsonObject decision = await PostDecisionAsync(
                client, body, ServiceSettings.DefaultEndpointPath).ConfigureAwait(false);

            await Assert.That(decision["kind"]!.GetValue<string>()).IsEqualTo("auxiliary");
            await Assert.That(decision["forked"]!.GetValue<bool>()).IsFalse();
            await Assert.That(decision["sessionId"]!.GetValue<string>().StartsWith("ses_", StringComparison.Ordinal)).IsTrue();
            PrefixTree tree = app.Services.GetRequiredService<PrefixTree>();
            await Assert.That(tree.NodeCount).IsEqualTo(0);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Malformed_bodies_return_bad_request()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();
            string[] bodies = ["{not json", "", "[]", "null", "\"text\""];

            foreach (string body in bodies)
            {
                using HttpResponseMessage response = await client.PostAsync(
                    ServiceSettings.DefaultEndpointPath,
                    JsonBody(body)).ConfigureAwait(false);

                await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
            }
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Decision_route_comes_from_service_settings()
    {
        string directory = CreateTempDir();
        File.WriteAllText(
            ServiceSettings.GetConfigFilePath(directory),
            """{"endpointPath":"/custom/decision"}""");
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();

            JsonObject decision = await PostDecisionAsync(
                client, ConversationBodyText, "/custom/decision").ConfigureAwait(false);
            await Assert.That(decision["sessionId"]!.GetValue<string>().StartsWith("ses_", StringComparison.Ordinal)).IsTrue();

            using HttpResponseMessage unregistered = await client.PostAsync(
                ServiceSettings.DefaultEndpointPath,
                JsonBody(ConversationBodyText)).ConfigureAwait(false);
            await Assert.That(unregistered.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Enabled_evidence_log_receives_decision_metadata_from_the_endpoint()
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

            JsonObject decision = await PostDecisionAsync(
                client, ConversationBodyText, ServiceSettings.DefaultEndpointPath).ConfigureAwait(false);

            JsonObject[] entries = File.ReadAllLines(sinkPath)
                .Select(line => JsonNode.Parse(line)!.AsObject())
                .ToArray();
            JsonObject decisionEntry = entries.Single(entry => entry.ContainsKey("kind"));
            await Assert.That(decisionEntry["sessionId"]!.GetValue<string>())
                .IsEqualTo(decision["sessionId"]!.GetValue<string>());
            await Assert.That(decisionEntry["kind"]!.GetValue<string>()).IsEqualTo("conversation");
            await Assert.That(decisionEntry["forked"]!.GetValue<bool>()).IsTrue();
            await Assert.That(decisionEntry["messageCount"]!.GetValue<int>()).IsEqualTo(2);
            await Assert.That(File.ReadAllText(sinkPath).Contains("Hello", StringComparison.Ordinal)).IsFalse();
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
        string path,
        string? harness = null,
        string? agent = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, path);
        request.Content = JsonBody(body);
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
        string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        return JsonNode.Parse(text)!.AsObject();
    }

    private static StringContent JsonBody(string body) => new(body, Encoding.UTF8, "application/json");

    private static string CreateTempDir()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"hshifter-sessionid-decision-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
