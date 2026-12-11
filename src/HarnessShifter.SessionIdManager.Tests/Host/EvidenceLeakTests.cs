using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionIdManager.Endpoints;
using InMemoryHostFixture = HarnessShifter.SessionIdManager.Tests.Host.InMemoryHostTests.InMemoryHostFixture;

namespace HarnessShifter.SessionIdManager.Tests.Host;

/// <summary>
/// Property tests for the evidence log at the HTTP boundary. Scripted traffic
/// carries distinctive message text that would appear in the file if any raw
/// request data leaked. A separate test makes the sink fail and checks that
/// callers still receive their decisions.
/// </summary>
public class EvidenceLeakTests
{
    private const string ConversationBody =
        """{"model":"gpt-test","messages":[{"role":"system","content":"Rules"},{"role":"user","content":"Hello"}]}""";

    private const string SecretSystem = "SECRET_SYSTEM_4a71c2";
    private const string SecretUser = "SECRET_USER_9d6b30";
    private const string SecretArgument = "SECRET_ARGUMENT_7e2f45";
    private const string SecretAuxiliary = "SECRET_AUXILIARY_1c8a67";

    private static readonly string[] DecisionFields =
    [
        "timestamp",
        "kind",
        "sessionId",
        "forked",
        "messageCount",
        "textLength",
        "limitValue",
        "historyHash",
    ];

    private static readonly string[] TreeEventFields =
    [
        "event",
        "timestamp",
        "sessionId",
        "nodeCount",
        "nodeCap",
        "capPressure",
    ];

    [Test]
    public async Task Scripted_traffic_writes_only_metadata_and_no_message_text()
    {
        InMemoryHostFixture host = await StartLoggingHostAsync().ConfigureAwait(false);
        try
        {
            TrafficBodies bodies = BuildBodies();
            string sessionId = await SendTrafficAsync(host, bodies).ConfigureAwait(false);
            await DeleteSessionAsync(host, sessionId).ConfigureAwait(false);
            await AssertNoRawTextAsync(host, bodies).ConfigureAwait(false);
            await AssertOnlyMetadataFieldsAsync(host).ConfigureAwait(false);
        }
        finally
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public async Task A_failing_sink_does_not_change_decisions_and_writes_on_the_next_request()
    {
        InMemoryHostFixture host = await InMemoryHostFixture.StartAsync(directory =>
        {
            string sinkPath = Path.Combine(directory, "blocked-evidence.ndjson");
            Directory.CreateDirectory(sinkPath);
            return JsonSerializer.Serialize(new { loggingEnabled = true, logSinkPath = sinkPath });
        }).ConfigureAwait(false);
        try
        {
            string sinkPath = host.Settings.LogSinkPath;
            await Assert.That(host.Settings.LoggingEnabled).IsTrue();
            await Assert.That(Directory.Exists(sinkPath)).IsTrue();

            JsonObject first = await PostAndReadAsync(host, ConversationBody).ConfigureAwait(false);
            string sessionId = first["sessionId"]!.GetValue<string>();
            await Assert.That(first["forked"]!.GetValue<bool>()).IsTrue();
            await Assert.That(File.Exists(sinkPath)).IsFalse();

            JsonObject second = await PostAndReadAsync(host, ConversationBody).ConfigureAwait(false);
            await Assert.That(second["sessionId"]!.GetValue<string>()).IsEqualTo(sessionId);
            await Assert.That(second["forked"]!.GetValue<bool>()).IsFalse();
            await Assert.That(File.Exists(sinkPath)).IsFalse();

            Directory.Delete(sinkPath);

            JsonObject third = await PostAndReadAsync(host, ConversationBody).ConfigureAwait(false);
            await Assert.That(third["sessionId"]!.GetValue<string>()).IsEqualTo(sessionId);
            await Assert.That(File.Exists(sinkPath)).IsTrue();

            JsonObject[] entries = File.ReadAllLines(sinkPath)
                .Select(line => JsonNode.Parse(line)!.AsObject())
                .ToArray();
            await Assert.That(entries.Count(entry => entry.ContainsKey("kind"))).IsEqualTo(1);
        }
        finally
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<InMemoryHostFixture> StartLoggingHostAsync() =>
        await InMemoryHostFixture.StartAsync(directory => JsonSerializer.Serialize(new
        {
            loggingEnabled = true,
            logSinkPath = Path.Combine(directory, "evidence.ndjson"),
        })).ConfigureAwait(false);

    private static TrafficBodies BuildBodies() => new(
        Conversation: JsonSerializer.Serialize(new
        {
            model = "gpt-test",
            messages = new object[]
            {
                new { role = "system", content = SecretSystem },
                new
                {
                    role = "user",
                    content = SecretUser,
                    tool_calls = new[]
                    {
                        new
                        {
                            id = "call-secret",
                            type = "function",
                            function = new { name = "lookup_secret", arguments = $"{{\"key\":\"{SecretArgument}\"}}" },
                        },
                    },
                },
            },
            max_tokens = 64,
        }),
        Diverged: JsonSerializer.Serialize(new
        {
            model = "gpt-test",
            messages = new object[]
            {
                new { role = "system", content = SecretSystem },
                new { role = "user", content = "Follow-up " + SecretUser },
            },
        }),
        Auxiliary: JsonSerializer.Serialize(new
        {
            model = "gpt-test",
            messages = new[] { new { role = "user", content = SecretAuxiliary } },
            max_tokens = 8,
        }));

    private static async Task<string> SendTrafficAsync(InMemoryHostFixture host, TrafficBodies bodies)
    {
        using HttpResponseMessage firstResponse = await host.PostDecisionAsync(bodies.Conversation)
            .ConfigureAwait(false);
        await Assert.That(firstResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
        JsonObject first = await InMemoryHostFixture.ReadObjectAsync(firstResponse).ConfigureAwait(false);
        string sessionId = first["sessionId"]!.GetValue<string>();
        await Assert.That(first["kind"]!.GetValue<string>()).IsEqualTo("conversation");

        JsonObject repeated = await PostAndReadAsync(host, bodies.Conversation).ConfigureAwait(false);
        await Assert.That(repeated["sessionId"]!.GetValue<string>()).IsEqualTo(sessionId);

        using HttpResponseMessage divergedResponse = await host.PostDecisionAsync(bodies.Diverged)
            .ConfigureAwait(false);
        await Assert.That(divergedResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
        JsonObject diverged = await InMemoryHostFixture.ReadObjectAsync(divergedResponse).ConfigureAwait(false);
        await Assert.That(diverged["sessionId"]!.GetValue<string>()).IsEqualTo(sessionId);

        JsonObject auxiliary = await PostAndReadAsync(host, bodies.Auxiliary).ConfigureAwait(false);
        await Assert.That(auxiliary["kind"]!.GetValue<string>()).IsEqualTo("auxiliary");
        return sessionId;
    }

    private static async Task DeleteSessionAsync(InMemoryHostFixture host, string sessionId)
    {
        string path = SessionEndpoints.SessionPath.Replace(
            "{sessionId}", sessionId, StringComparison.Ordinal);
        using HttpResponseMessage response = await host.DeleteAsync(path).ConfigureAwait(false);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
    }

    private static async Task AssertNoRawTextAsync(InMemoryHostFixture host, TrafficBodies bodies)
    {
        string output = File.ReadAllText(host.Settings.LogSinkPath);
        string[] forbidden =
        [
            SecretSystem,
            SecretUser,
            SecretArgument,
            SecretAuxiliary,
            "lookup_secret",
            "call-secret",
            "Follow-up",
            "gpt-test",
            "\"content\"",
            "\"messages\"",
            "\"tool_calls\"",
            "\"arguments\"",
        ];
        foreach (string secret in forbidden)
        {
            await Assert.That(output.Contains(secret, StringComparison.Ordinal)).IsFalse();
        }

        await Assert.That(output.Contains(bodies.Conversation, StringComparison.Ordinal)).IsFalse();
        await Assert.That(output.Contains(bodies.Diverged, StringComparison.Ordinal)).IsFalse();
        await Assert.That(output.Contains(bodies.Auxiliary, StringComparison.Ordinal)).IsFalse();
    }

    private static async Task AssertOnlyMetadataFieldsAsync(InMemoryHostFixture host)
    {
        JsonObject[] entries = File.ReadAllLines(host.Settings.LogSinkPath)
            .Select(line => JsonNode.Parse(line)!.AsObject())
            .ToArray();
        await Assert.That(entries.Count(entry => entry.ContainsKey("kind"))).IsEqualTo(4);
        await Assert.That(entries.Count(entry => entry.ContainsKey("event"))).IsGreaterThanOrEqualTo(4);
        foreach (JsonObject entry in entries)
        {
            string[] allowed = entry.ContainsKey("kind") ? DecisionFields : TreeEventFields;
            await Assert.That(entry.All(item => allowed.Contains(item.Key, StringComparer.Ordinal))).IsTrue();
        }
    }

    private static async Task<JsonObject> PostAndReadAsync(InMemoryHostFixture host, string body)
    {
        using HttpResponseMessage response = await host.PostDecisionAsync(body).ConfigureAwait(false);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        return await InMemoryHostFixture.ReadObjectAsync(response).ConfigureAwait(false);
    }

    private sealed record TrafficBodies(string Conversation, string Diverged, string Auxiliary);
}
