using System.Text.Json;
using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.SessionProxy.Tests;

public class ProxySettingsTests
{
    [Test]
    public async Task Absent_config_file_produces_defaults_without_warnings()
    {
        using TempDirectory directory = new();

        ProxySettings settings = ProxySettings.Load(directory.Path);

        await Assert.That(settings.DiagnosticLog).IsTrue();
        await Assert.That(settings.Warnings.Count).IsEqualTo(0);
        await Assert.That(ProxySettings.GetConfigFilePath(directory.Path))
            .IsEqualTo(Path.Combine(directory.Path, "hshifter-session-proxy.json"));
    }

    [Test]
    public async Task Config_file_can_turn_diagnostic_logging_off()
    {
        using TempDirectory directory = new();
        File.WriteAllText(
            ProxySettings.GetConfigFilePath(directory.Path),
            JsonSerializer.Serialize(new { diagnosticLog = false }));

        ProxySettings settings = ProxySettings.Load(directory.Path);

        await Assert.That(settings.DiagnosticLog).IsFalse();
        await Assert.That(settings.Warnings.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Invalid_value_falls_back_with_a_warning()
    {
        using TempDirectory directory = new();
        File.WriteAllText(ProxySettings.GetConfigFilePath(directory.Path), """{"diagnosticLog":"no"}""");

        ProxySettings settings = ProxySettings.Load(directory.Path);

        await Assert.That(settings.DiagnosticLog).IsTrue();
        await Assert.That(settings.Warnings.Any(warning => warning.Contains("diagnosticLog", StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task Malformed_json_falls_back_with_a_warning()
    {
        using TempDirectory directory = new();
        File.WriteAllText(ProxySettings.GetConfigFilePath(directory.Path), "{");

        ProxySettings settings = ProxySettings.Load(directory.Path);

        await Assert.That(settings.DiagnosticLog).IsTrue();
        await Assert.That(settings.Warnings.Count).IsEqualTo(1);
    }
}
