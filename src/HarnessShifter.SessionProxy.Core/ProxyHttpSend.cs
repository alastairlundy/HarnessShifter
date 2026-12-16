namespace HarnessShifter.SessionProxy.Core;

/// <summary>Sends one outbound request and returns its response headers.</summary>
/// <param name="request">The outbound request.</param>
/// <param name="completion">When the send considers itself complete.</param>
/// <param name="cancellationToken">Cancellation from the caller.</param>
public delegate Task<HttpResponseMessage> ProxyHttpSend(
    HttpRequestMessage request,
    HttpCompletionOption completion,
    CancellationToken cancellationToken);
