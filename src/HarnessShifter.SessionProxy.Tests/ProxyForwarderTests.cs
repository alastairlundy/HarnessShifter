using System.Net;
using System.Text;
using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.SessionProxy.Tests;

public class ProxyForwarderTests
{
    private static KeyValuePair<string, string> Header(string name, string value) => new(name, value);

    private static bool HasHeader(
        IEnumerable<KeyValuePair<string, string>> headers,
        string name,
        string value) =>
        headers.Any(header => string.Equals(header.Key, name, StringComparison.Ordinal)
            && string.Equals(header.Value, value, StringComparison.Ordinal));

    private static bool HasHeaderName(IEnumerable<KeyValuePair<string, string>> headers, string name) =>
        headers.Any(header => string.Equals(header.Key, name, StringComparison.Ordinal));

    private static async Task<string> ReadBodyAsync(ProxyForwardResponse response)
    {
        using StreamReader reader = new(response.Body, Encoding.UTF8, leaveOpen: false);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    [Test]
    public async Task Hop_by_hop_headers_are_stripped_and_authorization_is_preserved()
    {
        ForwardCapture capture = new();
        ProxyForwarder sut = new(capture.Send, "X-Session-Id");
        ProxyForwardRequest request = new(
            HttpMethod.Post,
            "https://api.example.com/v1",
            "/chat/completions",
            [
                Header("Authorization", "Bearer SECRET_TOKEN"),
                Header("X-Custom", "kept"),
                Header("Connection", "keep-alive"),
                Header("Keep-Alive", "timeout=5"),
                Header("Transfer-Encoding", "chunked"),
                Header("TE", "trailers"),
                Header("Trailer", "Expires"),
                Header("Proxy-Authorization", "Basic SECRET_PROXY"),
            ]);

        await sut.ForwardAsync(request).ConfigureAwait(false);

        await Assert.That(HasHeader(capture.Headers, "Authorization", "Bearer SECRET_TOKEN")).IsTrue();
        await Assert.That(HasHeader(capture.Headers, "X-Custom", "kept")).IsTrue();
        foreach (string name in new[]
        {
            "Connection",
            "Keep-Alive",
            "Transfer-Encoding",
            "TE",
            "Trailer",
            "Proxy-Authorization",
        })
        {
            await Assert.That(HasHeaderName(capture.Headers, name)).IsFalse();
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Session_header_is_added_only_when_no_harness_identifier_matched(bool hasIdentifier)
    {
        ForwardCapture capture = new();
        ProxyForwarder sut = new(capture.Send, "X-Session-Id");
        List<KeyValuePair<string, string>> headers = [Header("Authorization", "Bearer token")];
        if (hasIdentifier)
        {
            headers.Add(Header("X-Session-Id", "harness-session"));
        }

        ProxyForwardRequest request = new(
            HttpMethod.Post,
            "https://api.example.com/v1",
            "/chat/completions",
            headers,
            SessionHeaderValue: "minted-session",
            InjectSessionHeader: !ProxyForwarder.HasHarnessIdentifier(headers));

        await sut.ForwardAsync(request).ConfigureAwait(false);

        bool injected = HasHeader(capture.Headers, "X-Session-Id", "minted-session");
        await Assert.That(injected).IsEqualTo(!hasIdentifier);
        await Assert.That(HasHeader(capture.Headers, "X-Session-Id", "harness-session")).IsEqualTo(hasIdentifier);
    }

    [Test]
    [Arguments("X-Session-Id")]
    [Arguments("x-session-affinity")]
    [Arguments("x-claude-code-session-id")]
    [Arguments("session-id")]
    [Arguments("X-SESSION-AFFINITY")]
    public async Task Known_session_header_names_count_as_harness_identifiers(string name)
    {
        List<KeyValuePair<string, string>> headers = [Header(name, "some-session")];

        await Assert.That(ProxyForwarder.HasHarnessIdentifier(headers)).IsTrue();
    }

    [Test]
    public async Task Machine_scoped_and_related_identifiers_do_not_count()
    {
        List<KeyValuePair<string, string>> headers =
        [
            Header("device_id", "machine-1"),
            Header("X-KILOCODE-MACHINEID", "machine-2"),
            Header("parent-session-id", "parent-1"),
            Header("subagent-id", "child-1"),
            Header("thread-id", "thread-1"),
        ];

        await Assert.That(ProxyForwarder.HasHarnessIdentifier(headers)).IsFalse();
    }

    [Test]
    public async Task Target_reconstruction_appends_the_incoming_path_and_query()
    {
        ForwardCapture capture = new();
        ProxyForwarder sut = new(capture.Send, "X-Session-Id");

        await sut.ForwardAsync(new ProxyForwardRequest(
            HttpMethod.Post,
            "https://api.example.com/v1/",
            "/messages?stream=true")).ConfigureAwait(false);

        await Assert.That(capture.Url).IsEqualTo("https://api.example.com/v1/messages?stream=true");
    }

    [Test]
    public async Task Target_reconstruction_keeps_a_path_only_base_without_a_query()
    {
        ForwardCapture capture = new();
        ProxyForwarder sut = new(capture.Send, "X-Session-Id");

        await sut.ForwardAsync(new ProxyForwardRequest(
            HttpMethod.Post,
            "https://api.example.com/v1",
            "/chat/completions")).ConfigureAwait(false);

        await Assert.That(capture.Url).IsEqualTo("https://api.example.com/v1/chat/completions");
    }

    [Test]
    public async Task Target_reconstruction_merges_the_base_query_with_the_request_query()
    {
        ForwardCapture capture = new();
        ProxyForwarder sut = new(capture.Send, "X-Session-Id");

        await sut.ForwardAsync(new ProxyForwardRequest(
            HttpMethod.Post,
            "https://api.example.com/v1?api-version=2024-01-01",
            "/messages?stream=true")).ConfigureAwait(false);

        await Assert.That(capture.Url)
            .IsEqualTo("https://api.example.com/v1/messages?api-version=2024-01-01&stream=true");
    }

    [Test]
    public async Task Target_reconstruction_keeps_the_base_query_when_the_request_has_none()
    {
        ForwardCapture capture = new();
        ProxyForwarder sut = new(capture.Send, "X-Session-Id");

        await sut.ForwardAsync(new ProxyForwardRequest(
            HttpMethod.Post,
            "https://api.example.com/v1/?api-version=2024-01-01",
            "/models")).ConfigureAwait(false);

        await Assert.That(capture.Url)
            .IsEqualTo("https://api.example.com/v1/models?api-version=2024-01-01");
    }

    [Test]
    public async Task Target_reconstruction_lets_the_request_query_override_a_base_parameter()
    {
        ForwardCapture capture = new();
        ProxyForwarder sut = new(capture.Send, "X-Session-Id");

        await sut.ForwardAsync(new ProxyForwardRequest(
            HttpMethod.Post,
            "https://api.example.com/v1?api-version=old&keep=1",
            "/messages?API-VERSION=new&flag")).ConfigureAwait(false);

        await Assert.That(capture.Url)
            .IsEqualTo("https://api.example.com/v1/messages?keep=1&API-VERSION=new&flag");
    }

    [Test]
    public async Task Request_body_is_fully_read_before_forwarding()
    {
        ForwardCapture capture = new();
        ProxyForwarder sut = new(capture.Send, "X-Session-Id");
        using MemoryStream body = new(Encoding.UTF8.GetBytes("request-body"));

        await sut.ForwardAsync(new ProxyForwardRequest(
            HttpMethod.Post,
            "https://api.example.com/v1",
            "/chat/completions",
            Body: body)).ConfigureAwait(false);

        await Assert.That(capture.Body).IsEqualTo("request-body");
    }

    [Test]
    public async Task Upstream_errors_pass_through_unchanged()
    {
        const string errorBody = "SECRET_UPSTREAM_ERROR_BODY";
        ForwardCapture capture = new()
        {
            Respond = _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                ReasonPhrase = "Throttled upstream",
                Content = new StringContent(errorBody, Encoding.UTF8, "application/json"),
                Headers = { { "Retry-After", "30" } },
            },
        };
        ProxyForwarder sut = new(capture.Send, "X-Session-Id");

        ProxyForwardResponse response = await sut.ForwardAsync(new ProxyForwardRequest(
            HttpMethod.Post,
            "https://api.example.com/v1",
            "/chat/completions")).ConfigureAwait(false);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
        await Assert.That(response.ReasonPhrase).IsEqualTo("Throttled upstream");
        await Assert.That(HasHeader(response.Headers, "Retry-After", "30")).IsTrue();
        await Assert.That(await ReadBodyAsync(response).ConfigureAwait(false)).IsEqualTo(errorBody);
    }

    [Test]
    public async Task Response_is_streamed_at_headers_read_completion()
    {
        ForwardCapture capture = new();
        ProxyForwarder sut = new(capture.Send, "X-Session-Id");

        ProxyForwardResponse response = await sut.ForwardAsync(new ProxyForwardRequest(
            HttpMethod.Post,
            "https://api.example.com/v1",
            "/chat/completions")).ConfigureAwait(false);

        await Assert.That(capture.Completion).IsEqualTo(HttpCompletionOption.ResponseHeadersRead);
        await Assert.That(await ReadBodyAsync(response).ConfigureAwait(false)).IsEqualTo("ok");
    }

    [Test]
    public async Task Invalid_session_header_name_is_rejected()
    {
        ForwardCapture capture = new();

        await Assert.That(() => new ProxyForwarder(capture.Send, "X Bad:Header"))
            .Throws<ArgumentException>();
    }
}
