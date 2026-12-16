using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionProxy;
using HarnessShifter.SessionProxy.Core;
using HarnessShifter.SessionProxy.Endpoints;

try
{
    WebApplication app = Program.CreateApp(args);
    app.Run();
    return 0;
}
catch (Exception exception) when (exception is ProxyArguments.ValidationException or InvalidOperationException)
{
    Console.Error.WriteLine(exception.Message);
    return 2;
}

/// <summary>
/// Host builder for the session proxy. The executable and the host tests both
/// call <see cref="CreateApp"/>, so the tests boot the same application that
/// runs in production.
/// </summary>
public partial class Program
{
    /// <summary>Route the launcher and the registry probe use to check liveness.</summary>
    public const string HealthPath = "/health";

    /// <summary>
    /// Validates the private argv, pins the server to loopback, and registers
    /// the domain objects and JSON context. The caller starts the application.
    /// </summary>
    /// <param name="args">Command line arguments passed to the process.</param>
    /// <param name="configDirectory">
    /// Directory holding the proxy and service config files, or null for the
    /// per-OS HarnessShifter config directory.
    /// </param>
    /// <param name="configureBuilder">
    /// Optional customization applied before the builder builds, for example
    /// installing an in-memory test server. Production callers leave this null.
    /// </param>
    public static WebApplication CreateApp(
        string[]? args = null,
        string? configDirectory = null,
        Action<WebApplicationBuilder>? configureBuilder = null)
    {
        ProxyArguments arguments = ProxyArguments.Parse(args ?? []);
        ServiceSettings serviceSettings = ServiceSettings.Load(configDirectory);
        ProxySettings proxySettings = ProxySettings.Load(configDirectory);

        WebApplicationBuilder builder = WebApplication.CreateBuilder(args ?? []);
        // AOT has no reflection-based JSON serializer. The proxy's generated
        // context describes the health payload and the classify reply.
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, ProxyJsonContext.Default));
        builder.WebHost.UseUrls(arguments.Urls.ToArray());
        // Kestrel endpoints from inherited configuration override UseUrls and
        // reload at runtime. An empty, non-reloading source leaves the validated
        // loopback addresses as the only addresses this host can bind.
        builder.WebHost.ConfigureKestrel(serverOptions =>
            serverOptions.Configure(new ConfigurationBuilder().Build().GetSection("Kestrel"), reloadOnChange: false));

        builder.Services.AddSingleton(arguments);
        builder.Services.AddSingleton(serviceSettings);
        builder.Services.AddSingleton(proxySettings);
        builder.Services.AddSingleton(_ => new ProxyRegistry(configDirectory));
        builder.Services.AddSingleton(provider =>
            new ProxyDiagnosticLog(configDirectory, provider.GetRequiredService<ProxySettings>()));
        builder.Services.AddSingleton(_ => new ProxyIdleMonitor(arguments.Origin));
        builder.Services.AddSingleton<ISessionClassifyClient>(_ =>
            new SessionClassifyClient(new HttpClient(), serviceSettings, configDirectory));
        builder.Services.AddSingleton(_ => new ProxyForwarder(new HttpClient(), arguments.HeaderName));
        builder.Services.AddHostedService<ProxyLifecycleService>();

        configureBuilder?.Invoke(builder);
        WebApplication app = builder.Build();

        foreach (string warning in serviceSettings.Warnings)
        {
            app.Logger.LogWarning("{Warning}", warning);
        }

        foreach (string warning in proxySettings.Warnings)
        {
            app.Logger.LogWarning("{Warning}", warning);
        }

        app.MapHealthEndpoint();
        app.MapForwardingEndpoint();
        return app;
    }

    /// <summary>
    /// Writes the startup identity, registers this process, and runs the idle
    /// monitor for launcher-started proxies. Registry writes are best effort.
    /// </summary>
    internal sealed class ProxyLifecycleService : IHostedService
    {
        private readonly ProxyArguments _arguments;
        private readonly ProxyRegistry _registry;
        private readonly ProxyDiagnosticLog _diagnosticLog;
        private readonly ProxyIdleMonitor _idleMonitor;
        private readonly IHostApplicationLifetime _lifetime;
        private readonly ILogger<ProxyLifecycleService> _logger;
        private CancellationTokenSource? _idleCancellation;

        public ProxyLifecycleService(
            ProxyArguments arguments,
            ProxyRegistry registry,
            ProxyDiagnosticLog diagnosticLog,
            ProxyIdleMonitor idleMonitor,
            IHostApplicationLifetime lifetime,
            ILogger<ProxyLifecycleService> logger)
        {
            _arguments = arguments;
            _registry = registry;
            _diagnosticLog = diagnosticLog;
            _idleMonitor = idleMonitor;
            _lifetime = lifetime;
            _logger = logger;
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            _diagnosticLog.WriteStart(
                Environment.ProcessId,
                _arguments.Port,
                _arguments.TargetEndpoint,
                _arguments.Protocol,
                _arguments.HeaderName,
                _arguments.Origin);

            ProxyRegistryEntry entry = new(
                Environment.ProcessId,
                _arguments.Port,
                _arguments.TargetEndpoint,
                _arguments.Protocol,
                _arguments.HeaderName,
                _arguments.Origin,
                DateTimeOffset.UtcNow);

            try
            {
                await _registry.AddAsync(entry, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException exception)
            {
                _diagnosticLog.WriteDegradation(ProxyDiagnosticKind.RegistryWriteFailed);
                _logger.LogWarning(exception, "Could not register the session proxy.");
            }
            catch (UnauthorizedAccessException exception)
            {
                _diagnosticLog.WriteDegradation(ProxyDiagnosticKind.RegistryWriteFailed);
                _logger.LogWarning(exception, "Could not register the session proxy.");
            }

            if (_idleMonitor.IdleWindow is not null)
            {
                _idleCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken, _lifetime.ApplicationStopping);
                _ = WatchForIdleAsync(_idleCancellation.Token);
            }
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            _idleCancellation?.Cancel();
            _idleCancellation?.Dispose();
            _idleCancellation = null;
            _diagnosticLog.WriteStop();
            return Task.CompletedTask;
        }

        private async Task WatchForIdleAsync(CancellationToken cancellationToken)
        {
            try
            {
                await _idleMonitor.RunAsync(
                    () =>
                    {
                        _lifetime.StopApplication();
                        return Task.CompletedTask;
                    },
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
}
