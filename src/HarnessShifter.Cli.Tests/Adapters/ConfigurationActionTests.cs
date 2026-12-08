using HarnessShifter.Core.Configuration;

namespace HarnessShifter.Cli.Tests.Adapters;

public class ConfigurationActionTests
{
    [Test]
    public async Task CliArgumentAction_stores_argument_and_value()
    {
        CliArgumentAction action = new CliArgumentAction("--model", "gpt-4");

        await Assert.That(action.Argument).IsEqualTo("--model");
        await Assert.That(action.Value).IsEqualTo("gpt-4");
        await Assert.That(action).IsTypeOf<CliArgumentAction>();
    }

    [Test]
    public async Task CliArgumentAction_allows_empty_value()
    {
        CliArgumentAction action = new CliArgumentAction("--verbose", string.Empty);

        await Assert.That(action.Argument).IsEqualTo("--verbose");
        await Assert.That(action.Value).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task ConfigFileWriteAction_stores_path_and_content()
    {
        ConfigFileWriteAction action = new ConfigFileWriteAction("/path/to/config.json", "{ \"key\": \"value\" }");

        await Assert.That(action.TargetPath).IsEqualTo("/path/to/config.json");
        await Assert.That(action.Content).IsEqualTo("{ \"key\": \"value\" }");
        await Assert.That(action).IsTypeOf<ConfigFileWriteAction>();
    }

    [Test]
    public async Task ConfigurationAction_is_abstract_base()
    {
        // The closed family is exactly CliArgumentAction and ConfigFileWriteAction;
        // env vars go on LaunchPlan.Process.EnvironmentVariables.
        ConfigurationAction cli = new CliArgumentAction("--flag", string.Empty);
        ConfigurationAction file = new ConfigFileWriteAction("/tmp", "content");

        await Assert.That(cli).IsTypeOf<CliArgumentAction>();
        await Assert.That(file).IsTypeOf<ConfigFileWriteAction>();
    }
}