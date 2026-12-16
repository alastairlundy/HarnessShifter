namespace HarnessShifter.SessionProxy.Tests;

/// <summary>HTTP handler that records a request and returns a scripted response.</summary>
internal sealed class StubHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;

    public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    {
        _respond = respond;
    }

    public HttpMethod? Method { get; private set; }

    public string? Url { get; private set; }

    public string? Body { get; private set; }

    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Method = request.Method;
        Url = request.RequestUri?.ToString();
        Body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
        {
            foreach (string value in header.Value)
            {
                Headers[header.Key] = value;
            }
        }

        return await _respond(request, cancellationToken).ConfigureAwait(false);
    }
}
