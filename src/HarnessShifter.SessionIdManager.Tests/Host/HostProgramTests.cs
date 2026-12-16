using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text.Json;
using HarnessShifter.SessionIdManager.Core.Sessions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HarnessShifter.SessionIdManager.Tests.Host;

/// <summary>
/// Host tests build the real application and drive it through an in-memory
/// TestServer, so startup, health, and locking behavior come from the host
/// the service runs without binding a socket. Real loopback binding is
/// covered by the separate socket integration suite.
/// </summary>
public class HostProgramTests
{
    private const string LoopbackUrl = "http://127.0.0.1:0";

    [Test]
    public async Task Health_endpoint_answers_without_authentication()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);

            using HttpClient client = app.GetTestServer().CreateClient();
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
    public async Task Health_endpoint_advertises_the_service_identity_and_version()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);

            using HttpClient client = app.GetTestServer().CreateClient();
            HttpResponseMessage response = await client.GetAsync(Program.HealthPath).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            await Assert.That(root.GetProperty("status").GetString()).IsEqualTo("ok");
            await Assert.That(root.GetProperty("service").GetString()).IsEqualTo(ServiceSettings.HealthServiceIdentifier);
            await Assert.That(root.GetProperty("version").GetString()).IsEqualTo(SessionServiceVersion.Current);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Non_loopback_urls_are_refused_at_host_creation()
    {
        string directory = CreateTempDir();
        try
        {
            await Assert.That(() => Program.CreateApp(["--urls", "http://0.0.0.0:0"], directory))
                .Throws<InvalidOperationException>();

            await Assert.That(() => Program.CreateApp(["--urls", "http://*:0"], directory))
                .Throws<InvalidOperationException>();
            await Assert.That(() => Program.CreateApp(["--urls", "http://127.0.0.1:0/?debug=1"], directory))
                .Throws<InvalidOperationException>();
            await Assert.That(() => Program.CreateApp(["--urls", "http://127.0.0.1:0/#frag"], directory))
                .Throws<InvalidOperationException>();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Absent_config_file_boots_the_domain_on_defaults()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            ServiceSettings settings = app.Services.GetRequiredService<ServiceSettings>();
            PrefixTree tree = app.Services.GetRequiredService<PrefixTree>();
            SessionFlow flow = app.Services.GetRequiredService<SessionFlow>();
            EvidenceLog log = app.Services.GetRequiredService<EvidenceLog>();

            await Assert.That(settings.NodeCap).IsEqualTo(ServiceSettings.DefaultNodeCap);
            await Assert.That(settings.ListenPort).IsEqualTo(ServiceSettings.DefaultListenPort);
            await Assert.That(settings.Warnings.Count).IsEqualTo(0);
            await Assert.That(tree.NodeCap).IsEqualTo(ServiceSettings.DefaultNodeCap);
            await Assert.That(flow).IsNotNull();
            await Assert.That(log).IsNotNull();
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Malformed_endpoint_path_falls_back_and_the_host_still_starts()
    {
        string directory = CreateTempDir();
        File.WriteAllText(
            ServiceSettings.GetConfigFilePath(directory),
            """{"endpointPath":"/{unbalanced"}""");

        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);

            ServiceSettings settings = app.Services.GetRequiredService<ServiceSettings>();
            await Assert.That(settings.EndpointPath).IsEqualTo(ServiceSettings.DefaultEndpointPath);

            using HttpClient client = app.GetTestServer().CreateClient();
            HttpResponseMessage response = await client.GetAsync(Program.HealthPath).ConfigureAwait(false);
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Invalid_config_warns_and_keeps_defaults_without_blocking_startup()
    {
        string directory = CreateTempDir();
        File.WriteAllText(
            ServiceSettings.GetConfigFilePath(directory),
            """{"nodeCap":0,"listenPort":99999,"endpointPath":"decision"}""");

        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            await app.StartAsync().ConfigureAwait(false);

            ServiceSettings settings = app.Services.GetRequiredService<ServiceSettings>();
            await Assert.That(settings.NodeCap).IsEqualTo(ServiceSettings.DefaultNodeCap);
            await Assert.That(settings.ListenPort).IsEqualTo(ServiceSettings.DefaultListenPort);
            await Assert.That(settings.EndpointPath).IsEqualTo(ServiceSettings.DefaultEndpointPath);
            await Assert.That(settings.Warnings.Count).IsEqualTo(3);

            using HttpClient client = app.GetTestServer().CreateClient();
            HttpResponseMessage response = await client.GetAsync(Program.HealthPath).ConfigureAwait(false);
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Concurrent_classify_calls_use_one_shared_tree_lock_without_corruption()
    {
        string directory = CreateTempDir();
        WebApplication app = Program.CreateApp(["--urls", LoopbackUrl], directory, static builder => builder.WebHost.UseTestServer());
        try
        {
            Program.SessionTreeLock gate = app.Services.GetRequiredService<Program.SessionTreeLock>();
            SessionFlow flow = app.Services.GetRequiredService<SessionFlow>();
            PrefixTree tree = app.Services.GetRequiredService<PrefixTree>();

            await Assert.That(ReferenceEquals(gate, app.Services.GetRequiredService<Program.SessionTreeLock>())).IsTrue();

            var decisions = new ConcurrentBag<ClassifyOutcome>();
            Parallel.For(0, 100, index =>
            {
                string[] hashes = [$"h{index}", $"t{index}"];
                decisions.Add(gate.Run(() => flow.Classify(hashes, RequestKind.Conversation, SessionContext.Empty)));
            });

            await Assert.That(decisions.Count).IsEqualTo(100);
            await Assert.That(decisions.Select(decision => decision.SessionId)
                .Distinct(StringComparer.Ordinal).Count()).IsEqualTo(100);
            await Assert.That(tree.List().Count).IsEqualTo(100);
            await Assert.That(tree.NodeCount).IsEqualTo(200);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Core_tree_and_flow_hold_no_locks()
    {
        Type[] types = [typeof(PrefixTree), typeof(SessionFlow)];
        foreach (Type type in types)
        {
            FieldInfo[] fields = type.GetFields(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            await Assert.That(fields.Any(field => field.FieldType == typeof(Lock))).IsFalse();
        }
    }

    private static string CreateTempDir()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"hshifter-sessionid-host-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
