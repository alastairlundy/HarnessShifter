using System.Net;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.SessionProxy.Tests;

public class SessionClassifyClientTests
{
    private const string RequestJson = """{"model":"gpt-test","messages":[{"role":"user","content":"Hello"}]}""";
    private const string ReplyJson = """{"sessionId":"ses_1","kind":"conversation","forked":false}""";

    private static ServiceSettings Settings(string path = "/classify") =>
        new() { ListenPort = 9123, EndpointPath = path };

    private static HttpResponseMessage Reply(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    [Test]
    public async Task ConsultAsync_posts_the_body_and_declarations_to_the_configured_endpoint()
    {
        StubHandler handler = new((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, ReplyJson)));
        using HttpClient client = new(handler);
        SessionClassifyClient sut = new(client, Settings());

        ClassifyResponse? response = await sut.ConsultAsync(RequestJson, "opencode", "claude", default).ConfigureAwait(false);

        await Assert.That(response).IsNotNull();
        await Assert.That(response!.SessionId).IsEqualTo("ses_1");
        await Assert.That(response.Kind).IsEqualTo("conversation");
        await Assert.That(response.Forked).IsFalse();
        await Assert.That(sut.Endpoint.ToString()).IsEqualTo("http://127.0.0.1:9123/classify");
        await Assert.That(handler.Method).IsEqualTo(HttpMethod.Post);
        await Assert.That(handler.Url).IsEqualTo("http://127.0.0.1:9123/classify");
        await Assert.That(handler.Body).IsEqualTo(RequestJson);
        await Assert.That(handler.Headers[SessionClassifyClient.HarnessHeader]).IsEqualTo("opencode");
        await Assert.That(handler.Headers[SessionClassifyClient.AgentHeader]).IsEqualTo("claude");
    }

    [Test]
    public async Task Endpoint_path_comes_from_service_settings()
    {
        StubHandler handler = new((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, ReplyJson)));
        using HttpClient client = new(handler);
        SessionClassifyClient sut = new(client, Settings("/custom/classify"));

        await sut.ConsultAsync(RequestJson, null, null, default).ConfigureAwait(false);

        await Assert.That(sut.Endpoint.ToString()).IsEqualTo("http://127.0.0.1:9123/custom/classify");
    }

    [Test]
    public async Task Unreachable_service_returns_null()
    {
        StubHandler handler = new((_, _) => throw new HttpRequestException("no listener"));
        using HttpClient client = new(handler);
        SessionClassifyClient sut = new(client, Settings());

        ClassifyResponse? response = await sut.ConsultAsync(RequestJson, null, null, default).ConfigureAwait(false);

        await Assert.That(response is null).IsTrue();
    }

    [Test]
    public async Task Unexpected_status_returns_null()
    {
        StubHandler handler = new((_, _) => Task.FromResult(Reply(HttpStatusCode.ServiceUnavailable, ReplyJson)));
        using HttpClient client = new(handler);
        SessionClassifyClient sut = new(client, Settings());

        ClassifyResponse? response = await sut.ConsultAsync(RequestJson, null, null, default).ConfigureAwait(false);

        await Assert.That(response is null).IsTrue();
    }

    [Test]
    public async Task Malformed_reply_returns_null()
    {
        StubHandler handler = new((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, "{")));
        using HttpClient client = new(handler);
        SessionClassifyClient sut = new(client, Settings());

        ClassifyResponse? response = await sut.ConsultAsync(RequestJson, null, null, default).ConfigureAwait(false);

        await Assert.That(response is null).IsTrue();
    }

    [Test]
    public async Task Reply_without_a_session_id_returns_null()
    {
        StubHandler handler = new((_, _) =>
            Task.FromResult(Reply(HttpStatusCode.OK, """{"kind":"conversation","forked":false}""")));
        using HttpClient client = new(handler);
        SessionClassifyClient sut = new(client, Settings());

        ClassifyResponse? response = await sut.ConsultAsync(RequestJson, null, null, default).ConfigureAwait(false);

        await Assert.That(response is null).IsTrue();
    }
}
