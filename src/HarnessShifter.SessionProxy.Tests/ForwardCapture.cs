using System.Net;
using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.SessionProxy.Tests;

/// <summary>Records an outbound request and returns a scripted upstream response.</summary>
internal sealed class ForwardCapture
{
    public HttpMethod? Method { get; private set; }

    public string? Url { get; private set; }

    public HttpCompletionOption Completion { get; private set; }

    public string? Body { get; private set; }

    public List<KeyValuePair<string, string>> Headers { get; } = [];

    public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ =>
        new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") };

    public ProxyHttpSend Send => async (request, completion, cancellationToken) =>
    {
        Method = request.Method;
        Url = request.RequestUri?.ToString();
        Completion = completion;
        Headers.Clear();
        foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
        {
            foreach (string value in header.Value)
            {
                Headers.Add(new KeyValuePair<string, string>(header.Key, value));
            }
        }

        if (request.Content is not null)
        {
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Content.Headers)
            {
                foreach (string value in header.Value)
                {
                    Headers.Add(new KeyValuePair<string, string>(header.Key, value));
                }
            }

            Body = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }

        return Respond(request);
    };
}
