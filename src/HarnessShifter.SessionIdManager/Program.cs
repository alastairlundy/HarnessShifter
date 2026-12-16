using System.Net;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionIdManager.Endpoints;
using HarnessShifter.SessionIdManager.Serialization;

WebApplication app = Program.CreateApp(args);
app.Run();

/// <summary>
/// Host builder for the session ID manager. The executable and the host tests
/// both use <see cref="CreateApp"/>. The tests boot the same service that runs
/// in production.
/// </summary>
public partial class Program
{
    /// <summary>Route the launcher probes to detect a running instance.</summary>
    public const string HealthPath = "/health";

    private const string UrlsKey = "urls";

    /// <summary>
    /// Loads settings, pins the server to loopback, and registers the domain
    /// objects and the tree lock. The caller starts the returned application.
    /// </summary>
    /// <param name="args">Command line arguments passed to the host.</param>
    /// <param name="configDirectory">
    /// Directory holding the service config file, or null for the per-OS
    /// HarnessShifter config directory.
    /// </param>
    /// <param name="configureBuilder">
    /// Optional customization applied to the builder before it builds, for
    /// example installing an in-memory test server in tests. Production
    /// callers leave this null.
    /// </param>
    public static WebApplication CreateApp(
        string[]? args = null,
        string? configDirectory = null,
        Action<WebApplicationBuilder>? configureBuilder = null)
    {
        ServiceSettings settings = ServiceSettings.Load(configDirectory);
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args ?? []);
        // AOT has no reflection-based JSON serializer. HostJsonContext describes
        // every endpoint response instead.
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, HostJsonContext.Default));
        builder.WebHost.UseUrls(ResolveLoopbackUrls(builder, settings));
        // Kestrel endpoints from inherited configuration (Kestrel:Endpoints in
        // appsettings, environment variables, or command line) override
        // UseUrls and reload at runtime by default. Replace that loader with
        // an empty, non-reloading one so the validated loopback URLs above
        // are the only addresses Kestrel can bind.
        builder.WebHost.ConfigureKestrel(serverOptions =>
            serverOptions.Configure(new ConfigurationBuilder().Build().GetSection("Kestrel"), reloadOnChange: false));

        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton<SessionTreeLock>();
        builder.Services.AddSingleton(provider =>
            new EvidenceLog(provider.GetRequiredService<ServiceSettings>(), configDirectory));
        builder.Services.AddSingleton(provider =>
            new PrefixTree(
                provider.GetRequiredService<ServiceSettings>().NodeCap,
                provider.GetRequiredService<EvidenceLog>()));
        builder.Services.AddSingleton(provider =>
            new SessionFlow(
                provider.GetRequiredService<PrefixTree>(),
                provider.GetRequiredService<ServiceSettings>(),
                provider.GetRequiredService<EvidenceLog>()));

        configureBuilder?.Invoke(builder);
        WebApplication app = builder.Build();

        foreach (string warning in settings.Warnings)
        {
            app.Logger.LogWarning("{Warning}", warning);
        }

        app.MapHealthEndpoint();
        app.MapClassifyEndpoint();
        app.MapSessionEndpoints();
        return app;
    }

    private static string[] ResolveLoopbackUrls(WebApplicationBuilder builder, ServiceSettings settings)
    {
        string? configured = builder.Configuration[UrlsKey];
        string[] urls = string.IsNullOrWhiteSpace(configured)
            ? [$"http://127.0.0.1:{settings.ListenPort}"]
            : configured.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (urls.Length == 0 || urls.Any(url => !IsLoopbackUrl(url)))
        {
            throw new InvalidOperationException(
                "The session ID manager binds to loopback only. The configured URLs are not loopback addresses.");
        }

        return urls;
    }

    private static bool IsLoopbackUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed)
        && string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
        && string.IsNullOrEmpty(parsed.UserInfo)
        && string.IsNullOrEmpty(parsed.Query)
        && string.IsNullOrEmpty(parsed.Fragment)
        && url.IndexOf('?') < 0
        && url.IndexOf('#') < 0
        && (string.Equals(parsed.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(parsed.Host.Trim('[', ']'), out IPAddress? address)
                && IPAddress.IsLoopback(address)));

    /// <summary>
    /// The single lock the host holds around tree access. Endpoints take it for
    /// every classify call, timestamp update, delete, and listing. The held section
    /// stays short because no I/O happens inside the lock.
    /// </summary>
    public sealed class SessionTreeLock
    {
        private readonly Lock _lock = new();

        /// <summary>Runs an action under the host's tree lock.</summary>
        public void Run(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            lock (_lock)
            {
                action();
            }
        }

        /// <summary>Runs a function under the host's tree lock and returns its result.</summary>
        public TResult Run<TResult>(Func<TResult> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            lock (_lock)
            {
                return action();
            }
        }
    }
}
