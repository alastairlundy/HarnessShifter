using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using HarnessShifter.Protocols;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionProxy.Core;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HarnessShifter.SessionProxy.Tests.Host;

/// <summary>
/// Drives the forwarding route through the in-memory server with stubbed
/// upstream and classify clients, so the host wiring is tested without sockets.
/// </summary>
public class ForwardingEndpointTests
{
    private const string TargetEndpoint = "https://api.example.com/v1";
    private const string HeaderName = "X-Session-Id";

    [Test]
    public async Task Request_is_forwarded_with_the_consulted_session_header()
    {
        using TempDirectory directory = new();
        ForwardCapture capture = new();
        capture.Respond = static _ =>
        {
            HttpResponseMessage response = new(HttpStatusCode.Created)
            {
                Content = new StringContent("upstream-body"),
            };
            response.Headers.TryAddWithoutValidation("X-Upstream", "applied");
            return response;
        };
        StubClassifyClient classify = new()
        {
            Outcome = new ClassifyResponse("session-42", "conversation", false),
        };
        WebApplication app = CreateApp(directory.Path, capture, classify);
        try
        {
            await app.StartAsync().ConfigureAwait(false);

            using HttpClient client = app.GetTestServer().CreateClient();
            using HttpRequestMessage request = new(HttpMethod.Post, "/v1/chat/completions?x=1")
            {
                Content = new StringContent("{\"messages\":[]}"),
            };
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer secret");
            request.Headers.TryAddWithoutValidation("Connection", "keep-alive");
            request.Headers.TryAddWithoutValidation(SessionClassifyClient.HarnessHeader, "opencode");
            request.Headers.TryAddWithoutValidation(SessionClassifyClient.AgentHeader, "test-agent");

            HttpResponseMessage response = await client.SendAsync(request).ConfigureAwait(false);
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
            await Assert.That(await response.Content.ReadAsStringAsync().ConfigureAwait(false))
                .IsEqualTo("upstream-body");
            await Assert.That(response.Headers.GetValues("X-Upstream").Single())
                .IsEqualTo("applied");

            await Assert.That(capture.Method).IsEqualTo(HttpMethod.Post);
            await Assert.That(capture.Url)
                .IsEqualTo("https://api.example.com/v1/v1/chat/completions?x=1");
            await Assert.That(capture.Body).IsEqualTo("{\"messages\":[]}");
            await Assert.That(Header(capture, "Authorization")).IsEqualTo("Bearer secret");
            await Assert.That(Header(capture, HeaderName)).IsEqualTo("session-42");
            await Assert.That(capture.Headers.Any(header =>
                string.Equals(header.Key, "Connection", StringComparison.OrdinalIgnoreCase)))
                .IsFalse();

            await Assert.That(classify.Calls).IsEqualTo(1);
            await Assert.That(classify.RequestJson).IsEqualTo("{\"messages\":[]}");
            await Assert.That(classify.Harness).IsEqualTo("opencode");
            await Assert.That(classify.Agent).IsEqualTo("test-agent");
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public async Task Harness_provided_identifier_skips_consultation()
    {
        using TempDirectory directory = new();
        ForwardCapture capture = new();
        StubClassifyClient classify = new() { ThrowOnCall = true };
        WebApplication app = CreateApp(directory.Path, capture, classify);
        try
        {
            await app.StartAsync().ConfigureAwait(false);

            using HttpClient client = app.GetTestServer().CreateClient();
            using HttpRequestMessage request = new(HttpMethod.Post, "/v1/messages")
            {
                Content = new StringContent("{}"),
            };
            request.Headers.TryAddWithoutValidation("x-session-affinity", "harness-session");

            HttpResponseMessage response = await client.SendAsync(request).ConfigureAwait(false);
            await Assert.That(response.IsSuccessStatusCode).IsTrue();
            await Assert.That(classify.Calls).IsEqualTo(0);
            await Assert.That(capture.Headers.Any(header =>
                string.Equals(header.Key, HeaderName, StringComparison.OrdinalIgnoreCase)))
                .IsFalse();
            await Assert.That(Header(capture, "x-session-affinity"))
                .IsEqualTo("harness-session");
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public async Task Failed_consultation_fails_open_and_logs_the_degradation_once()
    {
        using TempDirectory directory = new();
        ForwardCapture capture = new();
        StubClassifyClient classify = new();
        WebApplication app = CreateApp(directory.Path, capture, classify);
        try
        {
            await app.StartAsync().ConfigureAwait(false);

            using HttpClient client = app.GetTestServer().CreateClient();
            for (int index = 0; index < 2; index++)
            {
                using HttpRequestMessage request = new(HttpMethod.Post, "/v1/chat/completions")
                {
                    Content = new StringContent("{}"),
                };
                HttpResponseMessage response = await client.SendAsync(request).ConfigureAwait(false);
                await Assert.That(response.IsSuccessStatusCode).IsTrue();
            }

            await Assert.That(classify.Calls).IsEqualTo(2);
            await Assert.That(capture.Headers.Any(header =>
                string.Equals(header.Key, HeaderName, StringComparison.OrdinalIgnoreCase)))
                .IsFalse();

            string log = File.ReadAllText(Path.Combine(directory.Path, ProxyDiagnosticLog.LogFileName));
            await Assert.That(log.Split("degradation kind=ClassifyUnreachable", StringSplitOptions.None).Length - 1)
                .IsEqualTo(1);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public async Task Every_supported_protocol_forwards_through_the_host()
    {
        foreach (string protocol in ProtocolParser.Names)
        {
            using TempDirectory directory = new();
            ForwardCapture capture = new();
            StubClassifyClient classify = new()
            {
                Outcome = new ClassifyResponse("session-42", "conversation", false),
            };
            WebApplication app = CreateApp(directory.Path, capture, classify, protocol);
            try
            {
                await app.StartAsync().ConfigureAwait(false);

                using HttpClient client = app.GetTestServer().CreateClient();
                HttpResponseMessage response = await client.GetAsync("/v1/messages").ConfigureAwait(false);
                await Assert.That(response.IsSuccessStatusCode).IsTrue();
                await Assert.That(capture.Url)
                    .IsEqualTo("https://api.example.com/v1/v1/messages");

                string body = await client.GetStringAsync(Program.HealthPath).ConfigureAwait(false);
                using JsonDocument document = JsonDocument.Parse(body);
                await Assert.That(document.RootElement.GetProperty("protocol").GetString())
                    .IsEqualTo(protocol);
            }
            finally
            {
                await app.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static WebApplication CreateApp(
        string configDirectory,
        ForwardCapture capture,
        ISessionClassifyClient classify,
        string protocol = "openai-chat") =>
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

    private static string? Header(ForwardCapture capture, string name) =>
        capture.Headers.FirstOrDefault(header =>
            string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private sealed class StubClassifyClient : ISessionClassifyClient
    {
        public ClassifyResponse? Outcome { get; init; }

        public bool ThrowOnCall { get; init; }

        public int Calls { get; private set; }

        public string? RequestJson { get; private set; }

        public string? Harness { get; private set; }

        public string? Agent { get; private set; }

        public Task<ClassifyResponse?> ConsultAsync(
            string requestJson,
            string? harness,
            string? agent,
            CancellationToken cancellationToken)
        {
            if (ThrowOnCall)
            {
                throw new InvalidOperationException("This request should not consult the service.");
            }

            Calls++;
            RequestJson = requestJson;
            Harness = harness;
            Agent = agent;
            return Task.FromResult(Outcome);
        }
    }
}


