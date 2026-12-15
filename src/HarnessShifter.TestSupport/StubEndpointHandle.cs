using System.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;

namespace HarnessShifter.TestSupport;

/// <summary>
/// A running stub endpoint. Exposes its base URL and recorded requests, and
/// stops its host when disposed.
/// </summary>
public sealed class StubEndpointHandle : IDisposable, IAsyncDisposable
{
    private readonly WebApplication _app;
    private int _disposed;

    /// <summary>Creates a handle for a started host.</summary>
    /// <param name="app">The started host this handle stops on disposal.</param>
    /// <param name="baseUrl">The resolved loopback address with its OS-assigned port.</param>
    /// <param name="recordedRequests">The requests this host received.</param>
    public StubEndpointHandle(WebApplication app, string baseUrl, RecordedRequestCollection recordedRequests)
    {
        _app = app;
        BaseUrl = baseUrl;
        RecordedRequests = recordedRequests;
    }

    /// <summary>The resolved loopback base URL, including the OS-assigned port.</summary>
    public string BaseUrl { get; }

    /// <summary>The requests this stub received.</summary>
    public RecordedRequestCollection RecordedRequests { get; }

    /// <summary>Stops the host and releases its listener synchronously.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _app.StopAsync().GetAwaiter().GetResult();
        ((IDisposable)_app).Dispose();
    }

    /// <summary>Stops the host and releases its listener asynchronously.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _app.StopAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}
