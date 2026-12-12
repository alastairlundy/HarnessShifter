using System.Net;
using Microsoft.AspNetCore.Builder;

namespace HarnessShifter.SessionIdManager.IntegrationTests.Host;

/// <summary>
/// Socket-binding tests for the session ID manager host. These start the
/// real application on a loopback socket and assert on the addresses
/// Kestrel actually binds. They live outside the default solution suite so
/// that suite stays network-free; route behavior is covered there without
/// a listener.
/// </summary>
public class SocketBindingTests
{
    private const string LoopbackUrl = "http://127.0.0.1:0";

    [Test]
    public async Task Health_endpoint_answers_on_a_loopback_socket()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory);
        try
        {
            await app.StartAsync().ConfigureAwait(false);

            await Assert.That(app.Urls.Count).IsEqualTo(1);
            await Assert.That(app.Urls.First().StartsWith("http://127.0.0.1:", StringComparison.Ordinal)).IsTrue();

            using HttpClient client = NewClient(app);
            HttpResponseMessage response = await client.GetAsync(Program.HealthPath).ConfigureAwait(false);

            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            await Assert.That(body.Contains("ok", StringComparison.Ordinal)).IsTrue();
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Inherited_kestrel_endpoint_configuration_cannot_bypass_loopback_binding()
    {
        string directory = CreateTempDir();
        // A Kestrel endpoint supplied through inherited configuration
        // (command line here; appsettings or environment variables in
        // production) must not override the validated loopback URLs.
        WebApplication app = Program.CreateApp(
            ["--urls", LoopbackUrl, "--Kestrel:Endpoints:Bad:Url=http://0.0.0.0:0"],
            directory);
        try
        {
            await app.StartAsync().ConfigureAwait(false);

            await Assert.That(app.Urls.Count).IsEqualTo(1);
            foreach (string url in app.Urls)
            {
                await Assert.That(IsLoopbackUrl(url)).IsTrue();
            }

            using HttpClient client = NewClient(app);
            HttpResponseMessage response = await client.GetAsync(Program.HealthPath).ConfigureAwait(false);
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    private static bool IsLoopbackUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed))
        {
            return false;
        }

        return string.Equals(parsed.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(parsed.Host.Trim('[', ']'), out IPAddress? address)
                && IPAddress.IsLoopback(address));
    }

    private static HttpClient NewClient(WebApplication app) =>
        new() { BaseAddress = new Uri(app.Urls.First() + "/", UriKind.Absolute) };

    private static string CreateTempDir()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"hshifter-sessionid-socket-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
