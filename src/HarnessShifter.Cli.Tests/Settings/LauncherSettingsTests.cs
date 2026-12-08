using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Settings;

namespace HarnessShifter.Cli.Tests.Settings;

public class LauncherSettingsTests
{
    [Test]
    public async Task LauncherSettings_defaults_are_valid()
    {
        LauncherSettings settings = new LauncherSettings();

        await Assert.That(settings.Providers).IsEmpty();
        await Assert.That(settings.DefaultProvider).IsEmpty();
        await Assert.That(settings.SchemaVersion).IsEqualTo(LauncherSettings.CurrentSchemaVersion);
    }

    [Test]
    public async Task LauncherSettings_tolerates_multiple_providers_without_behavior_change()
    {
        LauncherSettings settings = new LauncherSettings
        {
            Providers =
            [
                new Provider { Name = "first", BaseUri = new Uri("https://a.com"), DefaultProtocol = ProtocolKind.OpenAiChat },
                new Provider { Name = "second", BaseUri = new Uri("https://b.com"), DefaultProtocol = ProtocolKind.Anthropic }
            ],
            DefaultProvider = "first",
            SchemaVersion = 1
        };

        await Assert.That(settings.Providers).Count().IsEqualTo(2);
        await Assert.That(settings.DefaultProvider).IsEqualTo("first");
    }
}
