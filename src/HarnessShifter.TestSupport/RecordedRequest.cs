using System.Collections;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;

namespace HarnessShifter.TestSupport;

/// <summary>
/// One request that the inference stub received.
/// </summary>
public sealed class RecordedRequest
{
    /// <summary>
    /// Creates a recorded request from its path, method, headers, and decoded body.
    /// </summary>
    public RecordedRequest(
        string path,
        string method,
        IReadOnlyDictionary<string, string> headers,
        string body)
    {
        Path = path;
        Method = method;

        Dictionary<string, string> caseInsensitiveHeaders = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> header in headers)
        {
            caseInsensitiveHeaders[header.Key] = header.Value;
        }

        Headers = new ReadOnlyDictionary<string, string>(caseInsensitiveHeaders);
        Body = body;
    }

    /// <summary>
    /// The true request path exactly as received.
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// The HTTP method of the request.
    /// </summary>
    public string Method { get; }

    /// <summary>
    /// The auth-relevant request headers by name.
    /// </summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>
    /// The decoded request body.
    /// </summary>
    public string Body { get; }
}

/// <summary>
/// A thread-safe collection of recorded requests.
/// </summary>
public sealed class RecordedRequestCollection : IEnumerable<RecordedRequest>
{
    private readonly ConcurrentQueue<RecordedRequest> _requests = new();

    /// <summary>
    /// The number of recorded requests.
    /// </summary>
    public int Count => _requests.Count;

    /// <summary>
    /// Appends a request to the collection.
    /// </summary>
    public void Add(RecordedRequest request) => _requests.Enqueue(request);

    /// <summary>
    /// Removes all recorded requests from the collection.
    /// </summary>
    public void Clear() => _requests.Clear();

    /// <summary>
    /// Enumerates the recorded requests in arrival order.
    /// </summary>
    public IEnumerator<RecordedRequest> GetEnumerator() => _requests.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
