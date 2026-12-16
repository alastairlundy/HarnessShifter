using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.SessionProxy.Tests;

public class ProxyLifetimeTests
{
    [Test]
    public async Task Launcher_has_a_24_hour_idle_window_that_activity_restarts()
    {
        DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        ProxyIdleMonitor monitor = new(ProxyOrigin.Launcher, () => now);

        await Assert.That(monitor.IdleWindow).IsEqualTo(TimeSpan.FromHours(24));
        await Assert.That(monitor.HasTimedOut()).IsFalse();

        now = now.AddHours(24);
        await Assert.That(monitor.HasTimedOut()).IsTrue();

        monitor.NoteProxiedConnection();
        await Assert.That(monitor.HasTimedOut()).IsFalse();
        now = now.AddHours(23).AddMinutes(59);
        await Assert.That(monitor.HasTimedOut()).IsFalse();
        now = now.AddMinutes(1);
        await Assert.That(monitor.HasTimedOut()).IsTrue();
    }

    [Test]
    public async Task Manual_proxy_has_no_idle_window()
    {
        DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        ProxyIdleMonitor monitor = new(ProxyOrigin.Manual, () => now);

        await Assert.That(monitor.IdleWindow is null).IsTrue();
        now = now.AddDays(30);
        await Assert.That(monitor.HasTimedOut()).IsFalse();
    }

    [Test]
    public async Task Log_writes_start_first_degradation_per_kind_and_stop_without_secrets()
    {
        using TempDirectory directory = new();
        const string secretUser = "SECRET_USER_4a71c2";
        const string secretKey = "SECRET_KEY_9d6b30";
        string target = $"https://{secretUser}@api.example.com/v1?key={secretKey}";
        ProxyDiagnosticLog log = new(directory.Path, new ProxySettings(true));

        log.WriteStart(123, 9101, target, "openai-chat", "X-Session-Id", ProxyOrigin.Launcher);
        log.WriteDegradation(ProxyDiagnosticKind.ClassifyUnreachable);
        log.WriteDegradation(ProxyDiagnosticKind.ClassifyUnreachable);
        log.WriteDegradation(ProxyDiagnosticKind.RegistryWriteFailed);
        log.WriteStop();

        string output = File.ReadAllText(log.LogPath);
        string[] lines = File.ReadAllLines(log.LogPath);
        await Assert.That(output.Contains("start ", StringComparison.Ordinal)).IsTrue();
        await Assert.That(output.Contains("origin=Launcher", StringComparison.Ordinal)).IsTrue();
        await Assert.That(lines.Count(line => line.Contains("degradation", StringComparison.Ordinal))).IsEqualTo(2);
        await Assert.That(output.Contains("kind=ClassifyUnreachable", StringComparison.Ordinal)).IsTrue();
        await Assert.That(output.Contains("kind=RegistryWriteFailed", StringComparison.Ordinal)).IsTrue();
        await Assert.That(output.Contains("stop", StringComparison.Ordinal)).IsTrue();
        await Assert.That(output.Contains(secretUser, StringComparison.Ordinal)).IsFalse();
        await Assert.That(output.Contains(secretKey, StringComparison.Ordinal)).IsFalse();
        await Assert.That(output.Contains("api.example.com/v1", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task Opt_out_writes_no_log_file()
    {
        using TempDirectory directory = new();
        ProxyDiagnosticLog log = new(directory.Path, new ProxySettings(false));

        log.WriteStart(123, 9101, "https://api.example.com/v1", "openai-chat", "X-Session-Id", ProxyOrigin.Manual);
        log.WriteDegradation(ProxyDiagnosticKind.ClassifyUnreachable);
        log.WriteStop();

        await Assert.That(log.Enabled).IsFalse();
        await Assert.That(File.Exists(log.LogPath)).IsFalse();
    }

    [Test]
    public async Task Failing_log_sink_does_not_throw()
    {
        using TempDirectory directory = new();
        Directory.CreateDirectory(Path.Combine(directory.Path, ProxyDiagnosticLog.LogFileName));
        ProxyDiagnosticLog log = new(directory.Path, new ProxySettings(true));

        log.WriteStart(123, 9101, "https://api.example.com/v1", "openai-chat", "X-Session-Id", ProxyOrigin.Launcher);
        log.WriteDegradation(ProxyDiagnosticKind.ClassifyUnreachable);
        log.WriteStop();

        await Assert.That(log.Enabled).IsTrue();
    }
}
