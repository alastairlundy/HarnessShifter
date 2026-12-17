using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionProxy.Core;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HarnessShifter.SessionProxy.Tests.Host;

/// <summary>
/// Boots the real application through an in-memory server. Startup, the reuse
/// handshake, and registry registration come from the same host the process
/// runs, so these tests do not bind a socket.
/// </summary>
public class HostProgramTests
{
    private const string LoopbackUrl = "http://127.0.0.1:0";
    private const string TargetEndpoint = "https://api.example.com/v1";
    private const string HeaderName = "X-Session-Id";

    [Test]
    public async Task Health_endpoint_serves_the_reuse_handshake()
    {
        using TempDirectory directory = new();
        WebApplication app = Program.CreateApp(
            Args(LoopbackUrl, "--origin", "launcher"),
            directory.Path,
            static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);

            using HttpClient client = app.GetTestServer().CreateClient();
            HttpResponseMessage response = await client.GetAsync(Program.HealthPath).ConfigureAwait(false);
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);

            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            await Assert.That(root.GetProperty("status").GetString()).IsEqualTo("ok");
            await Assert.That(root.GetProperty("service").GetString())
                .IsEqualTo(ProxySettings.HealthServiceIdentifier);
            await Assert.That(root.GetProperty("version").GetString())
                .IsEqualTo(SessionServiceVersion.Current);
            await Assert.That(root.GetProperty("targetEndpoint").GetString())
                .IsEqualTo(ProxyTargetIdentity.Fingerprint(TargetEndpoint));
            await Assert.That(root.GetProperty("protocol").GetString())
                .IsEqualTo("openai-chat");
            await Assert.That(root.GetProperty("headerName").GetString())
                .IsEqualTo(HeaderName);
            await Assert.That(root.GetProperty("servicePort").GetInt32())
                .IsEqualTo(ServiceSettings.DefaultListenPort);
            await Assert.That(root.GetProperty("origin").GetInt32())
                .IsEqualTo((int)ProxyOrigin.Launcher);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public async Task Health_and_registry_do_not_disclose_a_query_credential()
    {
        const string endpoint = "https://api.example.com/v1?key=SECRET_QUERY_VALUE";
        using TempDirectory directory = new();
        WebApplication app = Program.CreateApp(
            [
                "--endpoint", endpoint,
                "--protocol", "openai-chat",
                "--header", HeaderName,
                "--urls", LoopbackUrl,
            ],
            directory.Path,
            static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);

            using HttpClient client = app.GetTestServer().CreateClient();
            string health = await client.GetStringAsync(Program.HealthPath).ConfigureAwait(false);
            await Assert.That(health).DoesNotContain("SECRET_QUERY_VALUE", StringComparison.Ordinal);
            using (JsonDocument document = JsonDocument.Parse(health))
            {
                await Assert.That(document.RootElement.GetProperty("targetEndpoint").GetString())
                    .IsEqualTo(ProxyTargetIdentity.Fingerprint(endpoint));
            }

            string registry = await File.ReadAllTextAsync(
                Path.Combine(directory.Path, ProxyRegistry.RegistryFileName)).ConfigureAwait(false);
            await Assert.That(registry).DoesNotContain("SECRET_QUERY_VALUE", StringComparison.Ordinal);
            await Assert.That(registry).Contains(ProxyTargetIdentity.Fingerprint(endpoint), StringComparison.Ordinal);

            // The forwarding path still receives the whole endpoint.
            ProxyArguments arguments = app.Services.GetRequiredService<ProxyArguments>();
            await Assert.That(arguments.TargetEndpoint).IsEqualTo(endpoint);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public async Task Non_loopback_binds_are_refused_at_host_creation()
    {
        using TempDirectory directory = new();
        string[] nonLoopback =
        [
            "http://0.0.0.0:0",
            "http://*:0",
            "http://[::]:0",
            "http://example.com:0",
            "http://127.0.0.1:0/?debug=1",
            "http://127.0.0.1:0/#frag",
        ];
        foreach (string url in nonLoopback)
        {
            await Assert.That(() => Program.CreateApp(Args(url), directory.Path))
                .Throws<InvalidOperationException>();
        }
    }

    [Test]
    public async Task Startup_registers_the_proxy_without_probing_a_socket()
    {
        using TempDirectory directory = new();
        WebApplication app = Program.CreateApp(
            Args(LoopbackUrl),
            directory.Path,
            static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);

            string path = Path.Combine(directory.Path, ProxyRegistry.RegistryFileName);
            List<ProxyRegistryEntry> entries =
                JsonSerializer.Deserialize(File.ReadAllText(path), ProxyJsonContext.Default.ListProxyRegistryEntry)
                ?? [];
            await Assert.That(entries.Count).IsEqualTo(1);
            ProxyRegistryEntry entry = entries[0];
            await Assert.That(entry.Pid).IsEqualTo(Environment.ProcessId);
            await Assert.That(entry.Port).IsEqualTo(0);
            await Assert.That(entry.TargetEndpoint).IsEqualTo(ProxyTargetIdentity.Fingerprint(TargetEndpoint));
            await Assert.That(entry.Protocol).IsEqualTo("openai-chat");
            await Assert.That(entry.HeaderName).IsEqualTo(HeaderName);
            await Assert.That(entry.Origin).IsEqualTo(ProxyOrigin.Manual);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public async Task Idle_window_is_wired_for_launcher_origin_only()
    {
        using TempDirectory launcherDirectory = new();
        using TempDirectory manualDirectory = new();
        WebApplication launcher = Program.CreateApp(
            Args(LoopbackUrl, "--origin", "launcher"),
            launcherDirectory.Path,
            static builder => builder.WebHost.UseTestServer());
        WebApplication manual = Program.CreateApp(
            Args(LoopbackUrl),
            manualDirectory.Path,
            static builder => builder.WebHost.UseTestServer());
        try
        {
            ProxyIdleMonitor launcherMonitor = launcher.Services.GetRequiredService<ProxyIdleMonitor>();
            ProxyIdleMonitor manualMonitor = manual.Services.GetRequiredService<ProxyIdleMonitor>();
            await Assert.That(launcherMonitor.IdleWindow)
                .IsEqualTo(ProxyIdleMonitor.DefaultIdleWindow);
            await Assert.That(manualMonitor.IdleWindow).IsNull();
        }
        finally
        {
            await launcher.DisposeAsync().ConfigureAwait(false);
            await manual.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static string[] Args(string urls, params string[] extra) =>
    [
        "--endpoint", TargetEndpoint,
        "--protocol", "openai-chat",
        "--header", HeaderName,
        "--urls", urls,
        .. extra,
    ];
}



