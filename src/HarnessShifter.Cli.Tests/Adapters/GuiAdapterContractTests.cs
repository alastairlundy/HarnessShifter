using HarnessShifter.Core.Adapters;
using HarnessShifter.Core.Adapters.Abstractions;
using HarnessShifter.Core.Providers;

namespace HarnessShifter.Cli.Tests.Adapters;

/// <summary>
/// The GUI members of <c>HarnessMetadata</c>, per Kind: Kind=Cli adapters
/// pass both GUI members empty - the CLI path configures the way it always
/// has - and the shipped Kind=Gui adapter declares the researched values the
/// flow's discovery, detection, surface gating, and refusal prose depend on.
/// </summary>
public class GuiAdapterContractTests
{
    private static IHarnessAdapter[] ShippedAdapters() =>
    [
        new OpenCodeAdapter(),
        new OpenCodeDesktopAdapter(),
        new KiloAdapter(),
        new CopilotCliAdapter(),
        new PiAdapter(),
        new CodexAdapter(),
        new ClaudeCodeAdapter(),
        new JunieAdapter()
    ];

    [Test]
    public async Task Cli_adapters_declare_no_gui_members()
    {
        foreach (IHarnessAdapter adapter in ShippedAdapters().Where(a => a.Metadata.Kind == HarnessKind.Cli))
        {
            // Empty, not absent: discovery and detection read these members
            // unconditionally, so a CLI adapter passing empties keeps it
            // out of both mechanisms rather than a null special
            // case somewhere in the flow.
            await Assert.That(adapter.Metadata.SupportedSurfaces).IsEmpty();
            await Assert.That(adapter.Metadata.InstanceProcessNames).IsEmpty();
        }
    }

    [Test]
    public async Task Exactly_one_gui_adapter_ships_today()
    {
        // GUI support shipped with OpenCode Desktop as its first entry; a
        // second GUI harness is a deliberate registry change, and this pin
        // makes adding one a conscious edit rather than an accident.
        IHarnessAdapter[] guiAdapters = [.. ShippedAdapters().Where(a => a.Metadata.Kind == HarnessKind.Gui)];

        await Assert.That(guiAdapters.Length).IsEqualTo(1);
        await Assert.That(guiAdapters[0].Metadata.CommandName).IsEqualTo("opencode-desktop");
    }

    [Test]
    public async Task Opencode_desktop_declares_its_researched_gui_members()
    {
        IHarnessAdapter adapter = ShippedAdapters().OfType<OpenCodeDesktopAdapter>().Single();
        HarnessMetadata metadata = adapter.Metadata;

        await Assert.That(metadata.Kind).IsEqualTo(HarnessKind.Gui);
        await Assert.That(metadata.CommandName).IsEqualTo("opencode-desktop");

        // Environment and Files are the surfaces the desktop app's sidecar
        // actually reads; Flags is deliberately absent - the embedded server
        // parses no command line.
        await Assert.That(metadata.SupportedSurfaces)
            .IsEquivalentTo([ConfigurationSurface.Environment, ConfigurationSurface.Files]);

        // Declared-name order is discovery's first-match order.
        await Assert.That(metadata.InstanceProcessNames).IsEquivalentTo(
            ["OpenCode.exe", "OpenCode.app", "OpenCode", "ai.opencode.desktop"]);

        // The unavailable refusal quotes the install hint verbatim, so it
        // must carry the real install story, not a placeholder.
        await Assert.That(metadata.InstallHint).Contains("brew install --cask opencode-desktop");
        await Assert.That(metadata.InstallHint).Contains("https://opencode.ai/download");

        // The protocol vocabulary mirrors the CLI sibling - the two speak
        // the same backends through different surfaces.
        await Assert.That(metadata.SupportedProtocols)
            .IsEquivalentTo([ProtocolKind.OpenAiChat, ProtocolKind.OpenAiResponses, ProtocolKind.Anthropic]);
    }
}