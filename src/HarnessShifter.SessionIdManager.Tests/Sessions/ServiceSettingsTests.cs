using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.SessionIdManager.Tests.Sessions;

/// <summary>
/// The settings model keeps the stated defaults and reads its own config file.
/// These tests also cover the rule that a bad value warns and falls back.
/// </summary>
public class ServiceSettingsTests
{
    [Test]
    public async Task Fresh_settings_have_the_stated_defaults()
    {
        ServiceSettings settings = new();

        await Assert.That(settings.MaxMessageTextCharacters).IsEqualTo(240);
        await Assert.That(settings.MaxLimitValue).IsEqualTo(64);
        await Assert.That(settings.NodeCap).IsEqualTo(10_000);
        await Assert.That(settings.UnwindWindow).IsEqualTo(TimeSpan.FromMinutes(30));
        await Assert.That(settings.LoggingEnabled).IsFalse();
        await Assert.That(settings.LogSinkPath).IsEqualTo("hshifter-sessionid-manager.ndjson");
        await Assert.That(settings.ListenPort).IsEqualTo(8420);
        await Assert.That(settings.EndpointPath).IsEqualTo("/decision");
        await Assert.That(settings.Warnings.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Absent_config_file_yields_defaults_without_warnings()
    {
        string directory = CreateTempDir();
        try
        {
            ServiceSettings settings = ServiceSettings.Load(directory);

            await Assert.That(settings.MaxMessageTextCharacters).IsEqualTo(ServiceSettings.DefaultMaxMessageTextCharacters);
            await Assert.That(settings.MaxLimitValue).IsEqualTo(ServiceSettings.DefaultMaxLimitValue);
            await Assert.That(settings.NodeCap).IsEqualTo(ServiceSettings.DefaultNodeCap);
            await Assert.That(settings.UnwindWindow).IsEqualTo(TimeSpan.FromMinutes(ServiceSettings.DefaultUnwindWindowMinutes));
            await Assert.That(settings.LoggingEnabled).IsFalse();
            await Assert.That(settings.ListenPort).IsEqualTo(ServiceSettings.DefaultListenPort);
            await Assert.That(settings.EndpointPath).IsEqualTo(ServiceSettings.DefaultEndpointPath);
            await Assert.That(settings.Warnings.Count).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Present_typed_keys_are_honored()
    {
        string directory = CreateTempDir();
        try
        {
            const string json = """
                {
                  "maxMessageTextCharacters": 120,
                  "maxLimitValue": 32,
                  "nodeCap": 500,
                  "unwindWindowMinutes": 5,
                  "loggingEnabled": true,
                  "logSinkPath": "evidence.ndjson",
                  "listenPort": 9123,
                  "endpointPath": "/decide"
                }
                """;
            File.WriteAllText(ServiceSettings.GetConfigFilePath(directory), json);

            ServiceSettings settings = ServiceSettings.Load(directory);

            await Assert.That(settings.MaxMessageTextCharacters).IsEqualTo(120);
            await Assert.That(settings.MaxLimitValue).IsEqualTo(32);
            await Assert.That(settings.NodeCap).IsEqualTo(500);
            await Assert.That(settings.UnwindWindow).IsEqualTo(TimeSpan.FromMinutes(5));
            await Assert.That(settings.LoggingEnabled).IsTrue();
            await Assert.That(settings.LogSinkPath).IsEqualTo("evidence.ndjson");
            await Assert.That(settings.ListenPort).IsEqualTo(9123);
            await Assert.That(settings.EndpointPath).IsEqualTo("/decide");
            await Assert.That(settings.Warnings.Count).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Invalid_values_fall_back_to_defaults_with_one_warning_each()
    {
        string directory = CreateTempDir();
        try
        {
            const string json = """
                {
                  "maxMessageTextCharacters": 0,
                  "maxLimitValue": -5,
                  "nodeCap": 0,
                  "unwindWindowMinutes": -1,
                  "loggingEnabled": "yes",
                  "logSinkPath": 42,
                  "listenPort": 70000,
                  "endpointPath": "decision"
                }
                """;
            File.WriteAllText(ServiceSettings.GetConfigFilePath(directory), json);

            ServiceSettings settings = ServiceSettings.Load(directory);

            await Assert.That(settings.MaxMessageTextCharacters).IsEqualTo(ServiceSettings.DefaultMaxMessageTextCharacters);
            await Assert.That(settings.MaxLimitValue).IsEqualTo(ServiceSettings.DefaultMaxLimitValue);
            await Assert.That(settings.NodeCap).IsEqualTo(ServiceSettings.DefaultNodeCap);
            await Assert.That(settings.UnwindWindow).IsEqualTo(TimeSpan.FromMinutes(ServiceSettings.DefaultUnwindWindowMinutes));
            await Assert.That(settings.LoggingEnabled).IsFalse();
            await Assert.That(settings.LogSinkPath).IsEqualTo(ServiceSettings.DefaultLogSinkPath);
            await Assert.That(settings.ListenPort).IsEqualTo(ServiceSettings.DefaultListenPort);
            await Assert.That(settings.EndpointPath).IsEqualTo(ServiceSettings.DefaultEndpointPath);
            await Assert.That(settings.Warnings.Count).IsEqualTo(8);

            string[] keys =
            [
                "maxMessageTextCharacters",
                "maxLimitValue",
                "nodeCap",
                "unwindWindowMinutes",
                "loggingEnabled",
                "logSinkPath",
                "listenPort",
                "endpointPath",
            ];
            foreach (string key in keys)
            {
                await Assert.That(settings.Warnings.Any(warning => warning.Contains(key, StringComparison.Ordinal))).IsTrue();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Malformed_endpoint_templates_fall_back_instead_of_crashing_the_host()
    {
        string directory = CreateTempDir();
        try
        {
            string path = ServiceSettings.GetConfigFilePath(directory);
            foreach (string template in new[]
            {
                "/{unbalanced", "/decide path", "/decide?", "/decide//sub", "/{}",
                "/decide/{id:unknown}", "/decide/{id:int(1)}", "/decide/{name:minlength()}",
                "/decide/{name:minlength(-1)}", "/decide/{name:minlength(abc)}",
                "/decide/{age:range(120,18)}", "/decide/{name:length(16,8)}",
                "/decide/{name:length(0,3000000000)}", "/decide/{name:length(-1,5)}",
                "/decide/{age:min(abc)}", "/decide/{name:regex(}",
            })
            {
                File.WriteAllText(path, $$"""{"endpointPath":"{{template}}"}""");

                ServiceSettings settings = ServiceSettings.Load(directory);

                await Assert.That(settings.EndpointPath).IsEqualTo(ServiceSettings.DefaultEndpointPath);
                await Assert.That(settings.Warnings.Any(warning => warning.Contains("endpointPath", StringComparison.Ordinal))).IsTrue();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Supported_route_constraints_are_preserved()
    {
        string directory = CreateTempDir();
        try
        {
            string path = ServiceSettings.GetConfigFilePath(directory);
            foreach (string template in new[]
            {
                "/decide/{id:int}", "/decide/{id:guid}", "/decide/{name:alpha}",
                "/decide/{name:minlength(4)}", "/decide/{name:maxlength(8)}",
                "/decide/{name:length(12)}", "/decide/{name:length(8,16)}",
                "/decide/{age:min(18)}", "/decide/{age:max(120)}", "/decide/{age:range(18,120)}",
                "/decide/{age:range(-5,120)}", "/decide/{age:range(0,3000000000)}",
                "/decide/{name:length(0,2147483647)}", "/decide/{id:int:range(1,10)}",
            })
            {
                File.WriteAllText(path, $$"""{"endpointPath":"{{template}}"}""");

                ServiceSettings settings = ServiceSettings.Load(directory);

                await Assert.That(settings.EndpointPath).IsEqualTo(template);
                await Assert.That(settings.Warnings.Count).IsEqualTo(0);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Malformed_or_non_object_config_falls_back_with_a_warning()
    {
        string directory = CreateTempDir();
        try
        {
            string path = ServiceSettings.GetConfigFilePath(directory);

            File.WriteAllText(path, "{ not json");
            ServiceSettings malformed = ServiceSettings.Load(directory);
            await Assert.That(malformed.NodeCap).IsEqualTo(ServiceSettings.DefaultNodeCap);
            await Assert.That(malformed.Warnings.Count).IsEqualTo(1);

            File.WriteAllText(path, "[]");
            ServiceSettings nonObject = ServiceSettings.Load(directory);
            await Assert.That(nonObject.ListenPort).IsEqualTo(ServiceSettings.DefaultListenPort);
            await Assert.That(nonObject.Warnings.Count).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Settings_use_a_file_separate_from_the_launcher_settings()
    {
        string directory = CreateTempDir();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "HarnessShifter-launcher.json"),
                """{"schemaVersion":3,"providers":[]}""");

            ServiceSettings settings = ServiceSettings.Load(directory);

            await Assert.That(ServiceSettings.ConfigFileName).IsNotEqualTo("HarnessShifter-launcher.json");
            await Assert.That(settings.MaxMessageTextCharacters).IsEqualTo(ServiceSettings.DefaultMaxMessageTextCharacters);
            await Assert.That(settings.Warnings.Count).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Unknown_keys_are_ignored_and_carry_no_secret_material()
    {
        string directory = CreateTempDir();
        try
        {
            File.WriteAllText(
                ServiceSettings.GetConfigFilePath(directory),
                """{"apiKey":"do-not-store","maxMessageTextCharacters":100}""");

            ServiceSettings settings = ServiceSettings.Load(directory);

            await Assert.That(settings.MaxMessageTextCharacters).IsEqualTo(100);
            await Assert.That(settings.Warnings.Count).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTempDir()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"hshifter-sessionid-settings-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
