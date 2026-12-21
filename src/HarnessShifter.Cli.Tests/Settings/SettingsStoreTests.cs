using System.Text.Json;
using HarnessShifter.Cli.Tests.Fakes;
using HarnessShifter.Core.Configuration;
using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Settings;

namespace HarnessShifter.Cli.Tests.Settings;

public class SettingsStoreTests
{
    private static async Task WriteRawSettings(SettingsStore store, string json)
    {
        string? dirName = Path.GetDirectoryName(store.SettingsFilePath) ?? Path.GetDirectoryName(store.SettingsDirectory);
        
        if(string.IsNullOrEmpty(dirName))
            throw new DirectoryNotFoundException($"Directory for settings file path '{store.SettingsFilePath}' not found.");
        
        Directory.CreateDirectory(dirName);
        await File.WriteAllTextAsync(store.SettingsFilePath, json).ConfigureAwait(true);
    }

    private static string RawV1Json(string apiKey) =>
        $$"""
        {
          "backends": [
            {
              "name": "default",
              "baseUri": "https://api.example.com/v1",
              "protocol": 0,
              "apiKey": "{{apiKey}}"
            }
          ],
          "defaultBackend": "default",
          "schemaVersion": 1
        }
        """;

    private static string RawVersionJson(int schemaVersion) =>
        $$"""
        {
          "backends": [],
          "defaultBackend": "",
          "schemaVersion": {{schemaVersion}}
        }
        """;

    private static string RawV2Json(string providerName) =>
        $$"""
        {
          "backends": [
            {
              "name": "{{providerName}}",
              "baseUri": "https://api.{{providerName}}.example/v1",
              "protocol": 0,
              "defaultModel": "gpt-4",
              "apiKey": "harness-shifter-key:{{providerName}}"
            }
          ],
          "defaultBackend": "{{providerName}}",
          "schemaVersion": 2
        }
        """;

    private static string CurrentJson(string providerName) =>
        $$"""
        {
          "providers": [
            {
              "name": "{{providerName}}",
              "baseUri": "https://api.{{providerName}}.example/v1",
              "protocol": 0
            }
          ],
          "defaultProvider": "{{providerName}}",
          "schemaVersion": 3
        }
        """;

    private static string CurrentJsonWithLegacyKey(string providerName) =>
        $$"""
        {
          "providers": [
            {
              "name": "{{providerName}}",
              "baseUri": "https://api.{{providerName}}.example/v1",
              "protocol": 0,
              "apiKey": "hgkey:{{providerName}}"
            }
          ],
          "defaultProvider": "{{providerName}}",
          "schemaVersion": 3
        }
        """;

    private static string CurrentJsonWithPlaintextAndLegacyKey() =>
        """
        {
          "providers": [
            {
              "name": "legacy",
              "baseUri": "https://api.legacy.example/v1",
              "protocol": 0,
              "apiKey": "hgkey:legacy"
            },
            {
              "name": "plaintext",
              "baseUri": "https://api.plaintext.example/v1",
              "protocol": 0,
              "apiKey": "sk-current-plaintext"
            }
          ],
          "defaultProvider": "legacy",
          "schemaVersion": 3
        }
        """;

    [Test]
    public async Task Load_without_output_cap_field_leaves_it_null()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);
            await WriteRawSettings(store, CurrentJson("plain")).ConfigureAwait(true);

            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);

            await Assert.That(loaded.MaxCapturedOutputBytes).IsNull();
            await Assert.That(loaded.SchemaVersion).IsEqualTo(LauncherSettings.CurrentSchemaVersion);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_of_a_schema_version_3_file_preserves_the_output_cap_and_save_stamps_the_current_version()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);
            await WriteRawSettings(
                store,
                """
                {
                  "providers": [],
                  "defaultProvider": "",
                  "maxCapturedOutputBytes": 1048576,
                  "schemaVersion": 3
                }
                """).ConfigureAwait(true);

            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);

            await Assert.That(loaded.MaxCapturedOutputBytes).IsEqualTo(1_048_576L);
            await Assert.That(loaded.SchemaVersion).IsEqualTo(LauncherSettings.CurrentSchemaVersion);

            store.Save(loaded);

            using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true));
            await Assert.That(document.RootElement.GetProperty("schemaVersion").GetInt32())
                .IsEqualTo(LauncherSettings.CurrentSchemaVersion);
            await Assert.That(document.RootElement.GetProperty("maxCapturedOutputBytes").GetInt64())
                .IsEqualTo(1_048_576L);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task UpdateAsync_preserves_a_cap_committed_after_the_caller_loaded()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);
            store.Save(new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.example.com/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat,
                    }
                ],
                DefaultProvider = "work",
                MaxCapturedOutputBytes = 0,
            });

            // Another writer commits a finite cap after this caller loaded.
            LauncherSettings stale = await store.LoadAsync().ConfigureAwait(true);
            store.Save(stale with { MaxCapturedOutputBytes = 1_048_576 });

            await store.UpdateAsync(current =>
            {
                current.Providers[0] = current.Providers[0] with { DefaultModel = "gpt-5" };
                return current;
            }).ConfigureAwait(true);

            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(loaded.MaxCapturedOutputBytes).IsEqualTo(1_048_576L);
            await Assert.That(loaded.Providers[0].DefaultModel).IsEqualTo("gpt-5");

            string before = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);
            await store.UpdateAsync(_ => null).ConfigureAwait(true);
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true)).IsEqualTo(before);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Round_trip_preserves_the_output_cap()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);
            LauncherSettings settings = new()
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.example.com/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat,
                    }
                ],
                DefaultProvider = "work",
                MaxCapturedOutputBytes = 0,
            };

            store.Save(settings);
            LauncherSettings disabled = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(disabled.MaxCapturedOutputBytes).IsEqualTo(0L);

            settings = settings with { MaxCapturedOutputBytes = 4_194_304 };
            store.Save(settings);
            LauncherSettings capped = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(capped.MaxCapturedOutputBytes).IsEqualTo(4_194_304L);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_current_schema_tolerates_the_output_cap_and_an_unknown_field()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);
            await WriteRawSettings(store, """
                {
                  "providers": [
                    {
                      "name": "capped",
                      "baseUri": "https://api.capped.example/v1",
                      "protocol": 0
                    }
                  ],
                  "defaultProvider": "capped",
                  "maxCapturedOutputBytes": 8388608,
                  "someFutureSetting": { "enabled": true },
                  "schemaVersion": 3
                }
                """).ConfigureAwait(true);

            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);

            await Assert.That(loaded.Providers).Count().IsEqualTo(1);
            await Assert.That(loaded.Providers[0].Name).IsEqualTo("capped");
            await Assert.That(loaded.DefaultProvider).IsEqualTo("capped");
            await Assert.That(loaded.MaxCapturedOutputBytes).IsEqualTo(8_388_608L);
            await Assert.That(loaded.SchemaVersion).IsEqualTo(LauncherSettings.CurrentSchemaVersion);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Round_trip_persists_and_loads_settings()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);

            LauncherSettings settings = new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "test-backend",
                        BaseUri = new Uri("https://api.example.com/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat,
                        DefaultModel = "gpt-4",
                        ApiKey = "harness-shifter-key:test-backend"
                    }
                ],
                DefaultProvider = "test-backend",
                SchemaVersion = 1
            };

            store.Save(settings);
            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);

            await Assert.That(loaded.DefaultProvider).IsEqualTo("test-backend");
            await Assert.That(loaded.SchemaVersion).IsEqualTo(LauncherSettings.CurrentSchemaVersion);
            await Assert.That(loaded.Providers).Count().IsEqualTo(1);
            await Assert.That(loaded.Providers[0].Name).IsEqualTo("test-backend");
            await Assert.That(loaded.Providers[0].BaseUri).IsEqualTo(new Uri("https://api.example.com/v1"));
            await Assert.That(loaded.Providers[0].DefaultProtocol).IsEqualTo(ProtocolKind.OpenAiChat);
            await Assert.That(loaded.Providers[0].DefaultModel).IsEqualTo("gpt-4");
            await Assert.That(loaded.Providers[0].ApiKey).IsEqualTo("harness-shifter-key:test-backend");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_returns_empty_settings_when_no_file_exists()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);

            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);

            await Assert.That(loaded.DefaultProvider).IsEmpty();
            await Assert.That(loaded.SchemaVersion).IsEqualTo(LauncherSettings.CurrentSchemaVersion);
            await Assert.That(loaded.Providers).IsEmpty();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_migrates_a_v1_plaintext_key_to_a_store_reference()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            FakeSecureKeyStore keyStore = new FakeSecureKeyStore();
            SettingsStore store = new SettingsStore(tempDir, keyStore);
            await WriteRawSettings(store, RawV1Json("sk-legacy-plaintext")).ConfigureAwait(true);

            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);

            await Assert.That(loaded.SchemaVersion).IsEqualTo(LauncherSettings.CurrentSchemaVersion);
            await Assert.That(loaded.Providers[0].ApiKey).IsEqualTo("harness-shifter-key:default");

            string stored = await keyStore.RetrieveAsync("harness-shifter-key:default").ConfigureAwait(true);
            await Assert.That(stored).IsEqualTo("sk-legacy-plaintext");

            string fileBytes = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);
            string expectedStamp = $"\"schemaVersion\": {LauncherSettings.CurrentSchemaVersion}";
            await Assert.That(fileBytes.Contains(expectedStamp)).IsTrue();
            await Assert.That(fileBytes.Contains("harness-shifter-key:default")).IsTrue();
            await Assert.That(fileBytes.Contains("sk-legacy-plaintext")).IsFalse();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_v1_with_only_references_bumps_the_version_without_touching_the_store()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            FakeSecureKeyStore keyStore = new FakeSecureKeyStore();
            SettingsStore store = new SettingsStore(tempDir, keyStore);
            await WriteRawSettings(store, RawV1Json("harness-shifter-key:default")).ConfigureAwait(true);

            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);

            await Assert.That(loaded.SchemaVersion).IsEqualTo(LauncherSettings.CurrentSchemaVersion);
            await Assert.That(loaded.Providers[0].ApiKey).IsEqualTo("harness-shifter-key:default");
            await Assert.That(keyStore.StoreCallCount).IsEqualTo(0);

            string fileBytes = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);
            string expectedStamp = $"\"schemaVersion\": {LauncherSettings.CurrentSchemaVersion}";
            await Assert.That(fileBytes.Contains(expectedStamp)).IsTrue();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_migrates_a_legacy_key_reference_in_a_current_settings_file()
    {
        // A current-schema file can still carry the pre-rename prefix. Loading
        // it translates the reference and persists the result, so subsequent
        // builds see only the new spelling.
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            FakeSecureKeyStore keyStore = new();
            SettingsStore store = new(tempDir, keyStore);
            await WriteRawSettings(store, CurrentJsonWithLegacyKey("default")).ConfigureAwait(true);

            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);

            await Assert.That(loaded.Providers[0].ApiKey).IsEqualTo("harness-shifter-key:default");
            await Assert.That(keyStore.StoreCallCount).IsEqualTo(0);
            string after = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);
            await Assert.That(after.Contains("hgkey:default")).IsFalse();
            await Assert.That(after.Contains("harness-shifter-key:default")).IsTrue();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_current_schema_sanitizes_plaintext_keys_before_backing_up()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            FakeSecureKeyStore keyStore = new();
            SettingsStore store = new(tempDir, keyStore);
            await WriteRawSettings(store, CurrentJsonWithPlaintextAndLegacyKey()).ConfigureAwait(true);
            string before = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);

            // Fail the rewrite after the backup was taken: the marker outlives
            // the failure, so it is the copy that must not hold the secret.
            Directory.CreateDirectory(store.SettingsFilePath + ".migrating");

            Exception? caught = null;
            try
            {
                await store.LoadAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true)).IsEqualTo(before);

            string stored = await keyStore.RetrieveAsync("harness-shifter-key:plaintext").ConfigureAwait(true);
            await Assert.That(stored).IsEqualTo("sk-current-plaintext");

            string[] markers = Directory.GetFiles(Path.Combine(tempDir, "backups"), "*.json");
            await Assert.That(markers).Count().IsEqualTo(1);
            BackupRecord? record = JsonSerializer.Deserialize(
                await File.ReadAllTextAsync(markers[0]).ConfigureAwait(true),
                BackupJsonContext.Default.BackupRecord);
            await Assert.That(record).IsNotNull();
            await Assert.That(record.OriginalBytes).IsNotNull();

            string markerJson = System.Text.Encoding.UTF8.GetString(record.OriginalBytes);
            await Assert.That(markerJson.Contains("sk-current-plaintext")).IsFalse();
            await Assert.That(markerJson.Contains("harness-shifter-key:plaintext")).IsTrue();
            await Assert.That(markerJson.Contains("hgkey:legacy")).IsTrue();
            // The marker keeps the declared stamp from the fixture (version
            // 3). Replaying it restores the sanitized file. A build that
            // reads version 3 can still load that file.
            await Assert.That(markerJson.Contains("\"schemaVersion\": 3")).IsTrue();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_v2_with_a_legacy_reference_migrates_it_forward()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            FakeSecureKeyStore keyStore = new();
            SettingsStore store = new(tempDir, keyStore);
            await WriteRawSettings(store, RawV2Json("default").Replace("harness-shifter-key:", "hgkey:")).ConfigureAwait(true);

            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);

            await Assert.That(loaded.Providers[0].ApiKey).IsEqualTo("harness-shifter-key:default");
            await Assert.That(keyStore.StoreCallCount).IsEqualTo(0);
            string after = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);
            await Assert.That(after.Contains("hgkey:default")).IsFalse();
            await Assert.That(after.Contains("harness-shifter-key:default")).IsTrue();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_newer_version_throws_a_typed_refusal_and_leaves_the_file_untouched()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            FakeSecureKeyStore keyStore = new FakeSecureKeyStore();
            SettingsStore store = new SettingsStore(tempDir, keyStore);
            await WriteRawSettings(store, RawVersionJson(LauncherSettings.CurrentSchemaVersion + 1)).ConfigureAwait(true);
            string before = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);

            Exception? caught = null;
            try
            {
                await store.LoadAsync().ConfigureAwait(true);
            }
            catch (UnsupportedSettingsSchemaException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught.Message).Contains("unsupported settings schema version");
            await Assert.That(caught.Message).Contains(store.SettingsFilePath);
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true)).IsEqualTo(before);
            await Assert.That(keyStore.StoreCallCount).IsEqualTo(0);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_malformed_json_throws_a_typed_refusal_and_leaves_the_file_untouched()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            FakeSecureKeyStore keyStore = new FakeSecureKeyStore();
            SettingsStore store = new SettingsStore(tempDir, keyStore);
            await WriteRawSettings(store, """{ "schemaVersion": 3, "providers": [ }""").ConfigureAwait(true);
            string before = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);

            Exception? caught = null;
            try
            {
                await store.LoadAsync().ConfigureAwait(true);
            }
            catch (SettingsFileFormatException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught!.Message).Contains("not valid JSON");
            await Assert.That(caught.Message).Contains(store.SettingsFilePath);
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true)).IsEqualTo(before);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_missing_schema_version_throws_a_typed_refusal()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir, new FakeSecureKeyStore());
            await WriteRawSettings(store, """{ "backends": [], "defaultBackend": "" }""").ConfigureAwait(true);
            string before = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);

            Exception? caught = null;
            try
            {
                await store.LoadAsync().ConfigureAwait(true);
            }
            catch (UnsupportedSettingsSchemaException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught.Message).Contains("unsupported settings schema version");
            await Assert.That(caught.Message).Contains("delete the file");
            // A versionless file that carries the legacy backends shape may
            // only ever be told to declare 1 - recommending the current
            // version would read it as an empty current-shape file and lose
            // its entries at the next save.
            await Assert.That(caught.Message).Contains("legacy backends shape");
            await Assert.That(caught.Message.Contains($"{LauncherSettings.CurrentSchemaVersion} for a current one")).IsFalse();
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true)).IsEqualTo(before);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_missing_schema_version_on_a_current_shape_file_keeps_the_current_version_advice()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir, new FakeSecureKeyStore());
            await WriteRawSettings(store, """{ "providers": [], "defaultProvider": "" }""").ConfigureAwait(true);
            string before = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);

            Exception? caught = null;
            try
            {
                await store.LoadAsync().ConfigureAwait(true);
            }
            catch (UnsupportedSettingsSchemaException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught.Message).Contains("unsupported settings schema version");
            await Assert.That(caught.Message).Contains($"{LauncherSettings.CurrentSchemaVersion} for a current one");
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true)).IsEqualTo(before);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_mixed_shape_file_declaring_current_version_is_refused_not_read_as_empty()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir, new FakeSecureKeyStore());
            await WriteRawSettings(store, RawV2Json("work").Replace("\"schemaVersion\": 2", "\"schemaVersion\": 3")).ConfigureAwait(true);
            string before = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);

            // Declaring the current version while carrying the legacy shape
            // would otherwise deserialize to empty settings - silent loss of
            // the saved entries. It must fail like any other unreadable file.
            Exception? caught = null;
            try
            {
                await store.LoadAsync().ConfigureAwait(true);
            }
            catch (UnsupportedSettingsSchemaException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught.Message).Contains("unsupported settings schema version");
            await Assert.That(caught.Message).Contains("legacy backends shape");
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true)).IsEqualTo(before);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_non_integer_schema_version_throws_a_typed_refusal()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir, new FakeSecureKeyStore());
            await WriteRawSettings(
                store,
                """{ "backends": [], "defaultBackend": "", "schemaVersion": "x" }""").ConfigureAwait(true);
            string before = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);

            Exception? caught = null;
            try
            {
                await store.LoadAsync().ConfigureAwait(true);
            }
            catch (UnsupportedSettingsSchemaException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught.Message).Contains("unsupported settings schema version");
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true)).IsEqualTo(before);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_zero_schema_version_throws_a_typed_refusal()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir, new FakeSecureKeyStore());
            await WriteRawSettings(store, RawVersionJson(0)).ConfigureAwait(true);

            Exception? caught = null;
            try
            {
                await store.LoadAsync().ConfigureAwait(true);
            }
            catch (UnsupportedSettingsSchemaException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught.Message).Contains("unsupported settings schema version");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Save_writes_the_current_provider_shape_with_no_backend_spellings()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);
            LauncherSettings settings = new LauncherSettings
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.example.com/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiChat,
                    }
                ],
                DefaultProvider = "work",
            };

            store.Save(settings);

            using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true));
            JsonElement root = document.RootElement;

            // The schemaVersion bump for this migration is part of the
            // contract: 4 is pinned literally, not read back from the constant
            // the file was just stamped with.
            await Assert.That(root.GetProperty("schemaVersion").GetInt32()).IsEqualTo(4);
            await Assert.That(root.GetProperty("defaultProvider").GetString()).IsEqualTo("work");
            await Assert.That(root.GetProperty("providers").GetArrayLength()).IsEqualTo(1);
            await Assert.That(root.TryGetProperty("backends", out _)).IsFalse();
            await Assert.That(root.TryGetProperty("defaultBackend", out _)).IsFalse();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Save_stamps_the_current_schema_version_onto_the_file()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);
            LauncherSettings settings = new LauncherSettings
            {
                DefaultProvider = string.Empty,
                SchemaVersion = 1
            };

            store.Save(settings);

            using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true));
            int writtenVersion = document.RootElement.GetProperty("schemaVersion").GetInt32();
            await Assert.That(writtenVersion).IsEqualTo(LauncherSettings.CurrentSchemaVersion);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Save_writes_protocol_as_a_canonical_string()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);
            LauncherSettings settings = new()
            {
                Providers =
                [
                    new Provider
                    {
                        Name = "work",
                        BaseUri = new Uri("https://api.example.com/v1"),
                        DefaultProtocol = ProtocolKind.OpenAiResponses,
                        Models = [new ModelEntry { Name = "gpt-5", Protocol = ProtocolKind.Anthropic }],
                    },
                ],
                DefaultProvider = "work",
            };

            store.Save(settings);

            using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true));
            JsonElement provider = document.RootElement.GetProperty("providers")[0];
            await Assert.That(provider.GetProperty("protocol").GetString()).IsEqualTo("openai-responses");
            await Assert.That(provider.GetProperty("models")[0].GetProperty("protocol").GetString())
                .IsEqualTo("anthropic");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_accepts_mixed_case_strings_and_legacy_numbers_and_canonicalizes_on_save()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);
            await WriteRawSettings(store, """
                {
                  "providers": [
                    {"name":"upper","baseUri":"https://api.example.com/v1","protocol":"OPENAI-RESPONSES"},
                    {"name":"legacy","baseUri":"https://legacy.example/v1","protocol":2}
                  ],
                  "defaultProvider":"upper",
                  "schemaVersion":3
                }
                """).ConfigureAwait(true);

            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);

            await Assert.That(loaded.Providers[0].DefaultProtocol).IsEqualTo(ProtocolKind.OpenAiResponses);
            await Assert.That(loaded.Providers[1].DefaultProtocol).IsEqualTo(ProtocolKind.Anthropic);

            store.Save(loaded);

            using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true));
            JsonElement providers = document.RootElement.GetProperty("providers");
            await Assert.That(providers[0].GetProperty("protocol").GetString()).IsEqualTo("openai-responses");
            await Assert.That(providers[1].GetProperty("protocol").GetString()).IsEqualTo("anthropic");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_converts_a_v2_file_to_providers_and_rewrites_through_the_backup_flow()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);
            await WriteRawSettings(store, RawV2Json("work")).ConfigureAwait(true);

            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);

            await Assert.That(loaded.SchemaVersion).IsEqualTo(LauncherSettings.CurrentSchemaVersion);
            await Assert.That(loaded.DefaultProvider).IsEqualTo("work");
            await Assert.That(loaded.Providers).Count().IsEqualTo(1);
            await Assert.That(loaded.Providers[0].Name).IsEqualTo("work");
            await Assert.That(loaded.Providers[0].DefaultProtocol).IsEqualTo(ProtocolKind.OpenAiChat);
            await Assert.That(loaded.Providers[0].DefaultModel).IsEqualTo("gpt-4");
            await Assert.That(loaded.Providers[0].ApiKey).IsEqualTo("harness-shifter-key:work");
            await Assert.That(loaded.Providers[0].Models).IsEmpty();

            using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true));
            JsonElement root = document.RootElement;
            await Assert.That(root.GetProperty("schemaVersion").GetInt32())
                .IsEqualTo(LauncherSettings.CurrentSchemaVersion);
            await Assert.That(root.GetProperty("providers").GetArrayLength()).IsEqualTo(1);
            await Assert.That(root.TryGetProperty("backends", out _)).IsFalse();
            await Assert.That(root.TryGetProperty("defaultBackend", out _)).IsFalse();

            // The rewrite committed its backup: no marker survives a
            // successful conversion, so the next SelfHeal has nothing to
            // replay and the migrated file is durable.
            await Assert.That(Directory.GetFiles(Path.Combine(tempDir, "backups"), "*.json")).IsEmpty();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_second_read_after_conversion_leaves_the_file_byte_identical()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);
            await WriteRawSettings(store, RawV2Json("work")).ConfigureAwait(true);

            LauncherSettings first = await store.LoadAsync().ConfigureAwait(true);
            string converged = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);
            DateTime convergedTimestamp = File.GetLastWriteTimeUtc(store.SettingsFilePath);

            LauncherSettings second = await store.LoadAsync().ConfigureAwait(true);

            await Assert.That(first.DefaultProvider).IsEqualTo("work");
            await Assert.That(second.DefaultProvider).IsEqualTo("work");
            await Assert.That(second.SchemaVersion).IsEqualTo(LauncherSettings.CurrentSchemaVersion);

            // Converged once: the second read neither rewrites the bytes nor
            // touches the file at all.
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true)).IsEqualTo(converged);
            await Assert.That(File.GetLastWriteTimeUtc(store.SettingsFilePath))
                .IsEqualTo(convergedTimestamp);
            await Assert.That(Directory.GetFiles(Path.Combine(tempDir, "backups"), "*.json")).IsEmpty();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_failed_rewrite_leaves_the_old_file_intact_and_surfaces_the_error()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);
            await WriteRawSettings(store, RawV2Json("work")).ConfigureAwait(true);
            string before = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);

            // The rewrite writes through a temp file; turning that path into a
            // directory makes the write fail after the backup was taken, on
            // every platform, without relying on file permissions.
            Directory.CreateDirectory(store.SettingsFilePath + ".migrating");

            Exception? caught = null;
            try
            {
                await store.LoadAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true)).IsEqualTo(before);

            // Backup-before-write held: the marker the failed rewrite took is
            // still on disk, ready for the next SelfHeal replay.
            await Assert.That(Directory.GetFiles(Path.Combine(tempDir, "backups"), "*.json"))
                .Count().IsEqualTo(1);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_v1_failed_rewrite_marker_carries_no_plaintext_key()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            FakeSecureKeyStore keyStore = new FakeSecureKeyStore();
            SettingsStore store = new SettingsStore(tempDir, keyStore);
            await WriteRawSettings(store, RawV1Json("sk-legacy-plaintext")).ConfigureAwait(true);
            string before = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);

            // Fail the rewrite after the backup was taken (see
            // Load_failed_rewrite...): the marker then outlives the failure,
            // so it is the copy that must never hold the secret.
            Directory.CreateDirectory(store.SettingsFilePath + ".migrating");

            Exception? caught = null;
            try
            {
                await store.LoadAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();

            // The user's own file stays exactly as it was - plaintext and all.
            await Assert.That(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true)).IsEqualTo(before);
            await Assert.That(before).Contains("sk-legacy-plaintext");

            // The sweep still ran: the secret lives in the credential store.
            string stored = await keyStore.RetrieveAsync("harness-shifter-key:default").ConfigureAwait(true);
            await Assert.That(stored).IsEqualTo("sk-legacy-plaintext");

            // The backup marker - a second copy in JSON that outlives the
            // failed rewrite - carries the swept shape, never the secret
            // (no-secrets-in-JSON invariant).
            string[] markers = Directory.GetFiles(Path.Combine(tempDir, "backups"), "*.json");
            await Assert.That(markers).Count().IsEqualTo(1);
            BackupRecord? record = JsonSerializer.Deserialize(
                await File.ReadAllTextAsync(markers[0]).ConfigureAwait(true),
                BackupJsonContext.Default.BackupRecord);
            await Assert.That(record).IsNotNull();
            await Assert.That(record.OriginalBytes).IsNotNull();

            string markerJson = System.Text.Encoding.UTF8.GetString(record.OriginalBytes);
            await Assert.That(markerJson.Contains("sk-legacy-plaintext")).IsFalse();
            await Assert.That(markerJson.Contains("harness-shifter-key:default")).IsTrue();
            await Assert.That(markerJson.Contains("\"schemaVersion\": 1")).IsTrue();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Migration_commit_clears_only_its_own_pending_restore_records()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            string settingsDir = Path.Combine(tempDir, "settings");
            Directory.CreateDirectory(settingsDir);
            string backupsDir = Path.Combine(settingsDir, "backups");
            Directory.CreateDirectory(backupsDir);

            // The production wiring (Program.cs) shares ONE BackupService
            // between the store's load-time migration and the flow's
            // restore-pending config records.
            BackupService shared = new BackupService(backupsDir);
            SettingsStore store = new SettingsStore(
                settingsDir, new FakeSecureKeyStore(), shared);
            await File.WriteAllTextAsync(store.SettingsFilePath, RawV2Json("work")).ConfigureAwait(true);

            // A pending config-action backup - the restore guarantee's
            // pre-exit state: original on disk, current in memory.
            string configPath = Path.Combine(tempDir, "harness-config.toml");
            await File.WriteAllTextAsync(configPath, "original").ConfigureAwait(true);
            await shared.BackupAsync(configPath).ConfigureAwait(true);
            await File.WriteAllTextAsync(configPath, "modified").ConfigureAwait(true);

            // ...and must commit only its own: the pending config record
            // keeps its restore obligation, while the migration's own record
            // is gone. (The config marker file itself is consumed earlier -
            // SelfHeal replays any pre-existing marker at the start of Load -
            // which is the same recovery behaviour production relies on.)
            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);
            await Assert.That(loaded.DefaultProvider).IsEqualTo("work");

            await Assert.That(
                    shared.CurrentLaunchBackups.Count(r =>
                        string.Equals(r.TargetPath, configPath, StringComparison.Ordinal)))
                .IsEqualTo(1);
            await Assert.That(
                    shared.CurrentLaunchBackups.Count(r =>
                        string.Equals(r.TargetPath, store.SettingsFilePath, StringComparison.Ordinal)))
                .IsEqualTo(0);

            // The pending restore still executes for the config file, and no
            // marker survives: the migration's by its scoped commit, the
            // config's by that restore.
            await shared.RestoreOnExitAsync(persistConfig: false).ConfigureAwait(true);
            await Assert.That(await File.ReadAllTextAsync(configPath).ConfigureAwait(true)).IsEqualTo("original");
            await Assert.That(Directory.GetFiles(backupsDir, "*.json")).IsEmpty();

            // And the migrated settings file was never part of that restore.
            string settingsBytes = await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true);
            await Assert.That(settingsBytes.Contains(
                $"\"schemaVersion\": {LauncherSettings.CurrentSchemaVersion}")).IsTrue();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Test]
    public async Task Load_replays_leftover_backups_before_converting()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-test-{Guid.NewGuid():N}");
        try
        {
            SettingsStore store = new SettingsStore(tempDir);
            await WriteRawSettings(store, CurrentJson("current")).ConfigureAwait(true);

            // A leftover uncommitted marker from a crashed earlier run: its
            // original bytes are a legacy v2 file naming "replayed".
            string backupsDir = Path.Combine(tempDir, "backups");
            Directory.CreateDirectory(backupsDir);
            BackupRecord leftover = new(
                store.SettingsFilePath,
                System.Text.Encoding.UTF8.GetBytes(RawV2Json("replayed")),
                Persisted: false);
            string markerPath = Path.Combine(backupsDir, "leftover.json");
            await File.WriteAllTextAsync(markerPath, JsonSerializer.Serialize(leftover)).ConfigureAwait(true);

            LauncherSettings loaded = await store.LoadAsync().ConfigureAwait(true);

            // The replay ran first: the conversion saw the replayed legacy
            // bytes, not the file's original current-shape content.
            await Assert.That(loaded.DefaultProvider).IsEqualTo("replayed");
            await Assert.That(loaded.Providers).Count().IsEqualTo(1);
            await Assert.That(loaded.Providers[0].Name).IsEqualTo("replayed");

            using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(store.SettingsFilePath).ConfigureAwait(true));
            await Assert.That(document.RootElement.GetProperty("defaultProvider").GetString())
                .IsEqualTo("replayed");
            await Assert.That(document.RootElement.GetProperty("schemaVersion").GetInt32())
                .IsEqualTo(LauncherSettings.CurrentSchemaVersion);
            await Assert.That(File.Exists(markerPath)).IsFalse();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }
}