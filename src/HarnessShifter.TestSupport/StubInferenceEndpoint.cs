using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Primitives;

namespace HarnessShifter.TestSupport;

/// <summary>
/// Starts an inference stub on loopback and serves canned responses for the
/// three launcher wire protocols.
/// </summary>
public static class StubInferenceEndpoint
{
    private const string DefaultModel = "stub-model";
    private const string AnyPath = "/{**path}";

    /// <summary>Starts a stub with the default response text.</summary>
    /// <returns>A running stub handle.</returns>
    public static StubEndpointHandle Start() => Start(new StubInferenceEndpointOptions());

    /// <summary>Starts a stub with the supplied options.</summary>
    /// <param name="options">Canned response settings.</param>
    /// <returns>A running stub handle.</returns>
    public static StubEndpointHandle Start(StubInferenceEndpointOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        // Kestrel endpoints from inherited configuration override UseUrls. Use
        // an empty, non-reloading section so the stub binds only 127.0.0.1:0.
        builder.WebHost.ConfigureKestrel(serverOptions =>
            serverOptions.Configure(new ConfigurationBuilder().Build().GetSection("Kestrel"), reloadOnChange: false));

        WebApplication app = builder.Build();
        RecordedRequestCollection recordedRequests = new();
        app.Map(
            AnyPath,
            (RequestDelegate)(context => HandleAsync(context, recordedRequests, options.ResponseText)));

        app.Start();
        string baseUrl = app.Urls.FirstOrDefault()
            ?? throw new InvalidOperationException("The stub did not bind a loopback address.");

        return new StubEndpointHandle(app, baseUrl, recordedRequests);
    }

    private static async Task HandleAsync(
        HttpContext context,
        RecordedRequestCollection recordedRequests,
        string responseText)
    {
        string body = await ReadBodyAsync(context.Request).ConfigureAwait(false);
        recordedRequests.Add(new RecordedRequest(
            context.Request.Path.Value ?? string.Empty,
            context.Request.Method,
            ReadHeaders(context.Request),
            body));

        if (!HttpMethods.IsPost(context.Request.Method))
        {
            context.Response.Headers.Allow = HttpMethods.Post;
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        (string model, bool stream) = ReadRequestFields(body);
        string routePath = (context.Request.Path.Value ?? string.Empty).TrimEnd('/');
        string response = SelectResponse(routePath, model, responseText, stream);

        context.Response.ContentType = stream ? "text/event-stream" : "application/json";
        if (stream)
        {
            context.Response.Headers.CacheControl = "no-cache";
        }

        await context.Response.WriteAsync(response, context.RequestAborted).ConfigureAwait(false);
    }

    private static string SelectResponse(string routePath, string model, string content, bool stream)
    {
        if (routePath.EndsWith("/messages", StringComparison.OrdinalIgnoreCase))
        {
            return stream
                ? AnthropicResponseBuilder.BuildStream(model, content)
                : AnthropicResponseBuilder.BuildJson(model, content);
        }

        if (routePath.EndsWith("/responses", StringComparison.OrdinalIgnoreCase))
        {
            return stream
                ? OpenAiResponsesResponseBuilder.BuildStream(model, content)
                : OpenAiResponsesResponseBuilder.BuildJson(model, content);
        }

        return stream
            ? OpenAiChatResponseBuilder.BuildStream(model, content)
            : OpenAiChatResponseBuilder.BuildJson(model, content);
    }

    private static async Task<string> ReadBodyAsync(HttpRequest request)
    {
        using StreamReader reader = new(
            request.Body,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            leaveOpen: true);
        return await reader.ReadToEndAsync(request.HttpContext.RequestAborted).ConfigureAwait(false);
    }

    private static IReadOnlyDictionary<string, string> ReadHeaders(HttpRequest request)
    {
        Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, StringValues> header in request.Headers)
        {
            headers[header.Key] = header.Value.ToString();
        }

        return headers;
    }

    private static (string Model, bool Stream) ReadRequestFields(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return (DefaultModel, false);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (DefaultModel, false);
            }

            string model = DefaultModel;
            if (root.TryGetProperty("model", out JsonElement modelElement)
                && modelElement.ValueKind == JsonValueKind.String)
            {
                model = modelElement.GetString() ?? DefaultModel;
            }

            bool stream = root.TryGetProperty("stream", out JsonElement streamElement)
                && streamElement.ValueKind == JsonValueKind.True;
            return (model, stream);
        }
        catch (JsonException)
        {
            return (DefaultModel, false);
        }
    }
}

/// <summary>
/// Options for a stub started by <see cref="StubInferenceEndpoint.Start()"/>.
/// </summary>
public sealed class StubInferenceEndpointOptions
{
    /// <summary>The text placed in every canned response.</summary>
    public string ResponseText { get; init; } = "stub response";
}
