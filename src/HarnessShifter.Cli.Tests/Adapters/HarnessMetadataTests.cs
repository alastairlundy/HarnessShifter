using HarnessShifter.Core.Adapters;
using HarnessShifter.Core.Adapters.Abstractions;
using HarnessShifter.Core.Providers;

namespace HarnessShifter.Cli.Tests.Adapters;

public class HarnessMetadataTests
{
    [Test]
    public async Task HarnessMetadata_stores_all_fields()
    {
        HarnessMetadata metadata = new HarnessMetadata(
            Name: "opencode",
            CommandName: "opencode",
            ["oc"],
            Kind: HarnessKind.Cli,
            RequiresModel: true,
            InstallHint: "Install via: npm install -g @opencode/cli",
            DetectionCommand: "opencode --version",
            [".opencode/config.json", "~/.config/opencode/config.json"],
            new HashSet<ProtocolKind>
            {
                ProtocolKind.OpenAiChat
            },
            new HashSet<ConfigurationSurface>(),
            []
        );

        await Assert.That(metadata.Name).IsEqualTo("opencode");
        await Assert.That(metadata.CommandName).IsEqualTo("opencode");
        await Assert.That(metadata.Aliases).Count().IsEqualTo(1);
        await Assert.That(metadata.AcceptedTokens).IsEquivalentTo(["opencode", "oc"]);
        await Assert.That(metadata.Kind).IsEqualTo(HarnessKind.Cli);
        await Assert.That(metadata.RequiresModel).IsTrue();
        await Assert.That(metadata.InstallHint).IsEqualTo("Install via: npm install -g @opencode/cli");
        await Assert.That(metadata.DetectionCommand).IsEqualTo("opencode --version");
        await Assert.That(metadata.ConfigFileCandidates).Count().IsEqualTo(2);
        await Assert.That(metadata.SupportedProtocols)
            .IsEquivalentTo([ProtocolKind.OpenAiChat]);
    }

    [Test]
    public async Task HarnessMetadata_stores_detection_command_with_no_aliases()
    {
        HarnessMetadata metadata = new HarnessMetadata(
            Name: "kilo",
            CommandName: "kilo",
            [],
            Kind: HarnessKind.Cli,
            RequiresModel: false,
            InstallHint: "<install hint>",
            DetectionCommand: "kilo --version",
            [],
            new HashSet<ProtocolKind>(),
            new HashSet<ConfigurationSurface>(),
            []
        );

        await Assert.That(metadata.DetectionCommand).IsEqualTo("kilo --version");
        await Assert.That(metadata.ConfigFileCandidates).IsEmpty();
        await Assert.That(metadata.SupportedProtocols).IsEmpty();

        // An empty alias list still yields the command name as the sole
        // accepted token, so lookup never has to special-case "no aliases".
        await Assert.That(metadata.AcceptedTokens).IsEquivalentTo(["kilo"]);
    }

    [Test]
    public async Task HarnessMetadata_declares_only_the_protocols_it_is_given()
    {
        HarnessMetadata metadata = new HarnessMetadata(
            Name: "Claude Code",
            CommandName: "claude-code",
            [],
            Kind: HarnessKind.Cli,
            RequiresModel: false,
            InstallHint: "Install via: npm i -g @anthropic-ai/claude-code",
            DetectionCommand: "claude --version",
            [],
            new HashSet<ProtocolKind>
            {
                ProtocolKind.Anthropic
            },
            new HashSet<ConfigurationSurface>(),
            []
        );

        await Assert.That(metadata.SupportedProtocols).Contains(ProtocolKind.Anthropic);
        await Assert.That(metadata.SupportedProtocols)
            .DoesNotContain(ProtocolKind.OpenAiChat);
        await Assert.That(metadata.SupportedProtocols)
            .DoesNotContain(ProtocolKind.OpenAiResponses);
    }

    [Test]
    public async Task Junie_adapter_metadata_declares_its_tokens_and_protocols()
    {
        HarnessMetadata metadata = new JunieAdapter().Metadata;

        await Assert.That(metadata.Name).IsEqualTo("JetBrains Junie CLI");
        await Assert.That(metadata.CommandName).IsEqualTo("junie");
        await Assert.That(metadata.AcceptedTokens).IsEquivalentTo(["junie", "junie-cli"]);
        await Assert.That(metadata.SupportedProtocols).IsEquivalentTo(
            [ProtocolKind.OpenAiChat, ProtocolKind.OpenAiResponses, ProtocolKind.Anthropic]);
    }

    [Test]
    public async Task HarnessKind_has_cli_and_gui_values()
    {
        await Assert.That(HarnessKind.Cli.ToString()).IsEqualTo("Cli");
        await Assert.That(HarnessKind.Gui.ToString()).IsEqualTo("Gui");
    }
}