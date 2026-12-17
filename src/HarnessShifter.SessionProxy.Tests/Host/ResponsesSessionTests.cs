using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionProxy.Core;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HarnessShifter.SessionProxy.Tests.Host;

/// <summary>
/// Drives the forwarding route with a classify client that runs the real
/// session flow over the body the proxy actually sends, so a session ID that
/// survives a second turn proves the protocol projection is hashable.
/// </summary>
public class ResponsesSessionTests
{
    private const string TargetEndpoint = "https://api.example.com/v1";
    private const string HeaderName = "X-Session-Id";

    [Test]
    public async Task Consecutive_responses_requests_keep_the_same_session_id()
    {
        using TempDirectory directory = new();
        ForwardCapture capture = new();
        SessionFlowClassifyClient classify = new();
        WebApplication app = CreateApp(directory.Path, capture, classify, "openai-responses");
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();

            string first = """
                {"model":"gpt-5","instructions":"Be brief.","input":[{"type":"message","role":"user","content":[{"type":"input_text","text":"Hello"}]}]}
                """;
            string second = """
                {"model":"gpt-5","instructions":"Be brief.","input":[{"type":"message","role":"user","content":[{"type":"input_text","text":"Hello"}]},{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Hi!"}]},{"type":"message","role":"user","content":[{"type":"input_text","text":"More"}]}]}
                """;

            string? firstId = await SendAsync(client, capture, first).ConfigureAwait(false);
            string? secondId = await SendAsync(client, capture, second).ConfigureAwait(false);

            await Assert.That(firstId).IsNotNull();
            await Assert.That(secondId).IsEqualTo(firstId);
            await Assert.That(classify.RequestBodies.Count).IsEqualTo(2);
            await Assert.That(classify.RequestBodies[1].Contains("\"messages\"", StringComparison.Ordinal))
                .IsTrue();
            await Assert.That(classify.RequestBodies[1].Contains("\"input\"", StringComparison.Ordinal))
                .IsFalse();

            // The upstream still gets the exact Responses body the harness sent.
            await Assert.That(capture.Body).IsEqualTo(second);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    [Arguments("openai-chat")]
    [Arguments("anthropic")]
    public async Task Consecutive_chat_shaped_requests_keep_the_same_session_id(string protocol)
    {
        using TempDirectory directory = new();
        ForwardCapture capture = new();
        SessionFlowClassifyClient classify = new();
        WebApplication app = CreateApp(directory.Path, capture, classify, protocol);
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();

            string first = """
                {"model":"model-x","messages":[{"role":"system","content":"Be brief."},{"role":"user","content":"Hello"}]}
                """;
            string second = """
                {"model":"model-x","messages":[{"role":"system","content":"Be brief."},{"role":"user","content":"Hello"},{"role":"assistant","content":"Hi!"},{"role":"user","content":"More"}]}
                """;

            string? firstId = await SendAsync(client, capture, first, "/v1/messages").ConfigureAwait(false);
            string? secondId = await SendAsync(client, capture, second, "/v1/messages").ConfigureAwait(false);

            await Assert.That(firstId).IsNotNull();
            await Assert.That(secondId).IsEqualTo(firstId);
            await Assert.That(capture.Body).IsEqualTo(second);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public async Task Credentials_reach_the_upstream_but_not_the_classify_service()
    {
        using TempDirectory directory = new();
        ForwardCapture capture = new();
        SessionFlowClassifyClient classify = new();
        WebApplication app = CreateApp(directory.Path, capture, classify, "openai-responses");
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            using HttpClient client = app.GetTestServer().CreateClient();
            using HttpRequestMessage request = new(HttpMethod.Post, "/v1/responses")
            {
                Content = new StringContent("""{"model":"gpt-5","api_key":"secret-key","input":"Hello"}"""),
            };
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer secret-token");
            request.Headers.TryAddWithoutValidation(SessionClassifyClient.HarnessHeader, "opencode");
            request.Headers.TryAddWithoutValidation(SessionClassifyClient.AgentHeader, "claude");

            HttpResponseMessage response = await client.SendAsync(request).ConfigureAwait(false);
            await Assert.That(response.IsSuccessStatusCode).IsTrue();

            await Assert.That(Header(capture, "Authorization")).IsEqualTo("Bearer secret-token");
            await Assert.That(Header(capture, HeaderName)).IsNotNull();
            await Assert.That(classify.RequestBodies[0].Contains("secret-key", StringComparison.Ordinal))
                .IsFalse();
            await Assert.That(classify.RequestBodies[0].Contains("api_key", StringComparison.Ordinal))
                .IsFalse();
            await Assert.That(classify.Harness).IsEqualTo("opencode");
            await Assert.That(classify.Agent).IsEqualTo("claude");
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<string?> SendAsync(
        HttpClient client,
        ForwardCapture capture,
        string body,
        string path = "/v1/responses")
    {
        using HttpRequestMessage request = new(HttpMethod.Post, path)
        {
            Content = new StringContent(body),
        };
        request.Headers.TryAddWithoutValidation(SessionClassifyClient.HarnessHeader, "opencode");
        request.Headers.TryAddWithoutValidation(SessionClassifyClient.AgentHeader, "claude");

        HttpResponseMessage response = await client.SendAsync(request).ConfigureAwait(false);
        await Assert.That(response.IsSuccessStatusCode).IsTrue();
        return Header(capture, HeaderName);
    }

    private static string? Header(ForwardCapture capture, string name) =>
        capture.Headers.FirstOrDefault(header =>
            string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static WebApplication CreateApp(
        string configDirectory,
        ForwardCapture capture,
        ISessionClassifyClient classify,
        string protocol) =>
        Program.CreateApp(
            [
                "--endpoint", TargetEndpoint,
                "--protocol", protocol,
                "--header", HeaderName,
                "--urls", "http://127.0.0.1:0",
            ],
            configDirectory,
            builder =>
            {
                builder.WebHost.UseTestServer();
                builder.Services.AddSingleton(new ProxyForwarder(capture.Send, HeaderName));
                builder.Services.AddSingleton(classify);
            });

    private sealed class SessionFlowClassifyClient : ISessionClassifyClient
    {
        private readonly ServiceSettings _settings = new();
        private readonly SessionFlow _flow = new(new PrefixTree(), new ServiceSettings());

        public List<string> RequestBodies { get; } = [];

        public string? Harness { get; private set; }

        public string? Agent { get; private set; }

        public Task<ClassifyResponse?> ConsultAsync(
            string requestJson,
            string? harness,
            string? agent,
            CancellationToken cancellationToken)
        {
            RequestBodies.Add(requestJson);
            Harness = harness;
            Agent = agent;
            using JsonDocument document = JsonDocument.Parse(requestJson);
            RequestKind kind = Classification.Classify(document.RootElement, _settings);
            ClassifyOutcome outcome = _flow.Classify(
                document.RootElement, kind, new SessionContext(harness, agent));
            return Task.FromResult<ClassifyResponse?>(
                new ClassifyResponse(outcome.SessionId, outcome.Kind.ToString(), outcome.Forked));
        }
    }
}
