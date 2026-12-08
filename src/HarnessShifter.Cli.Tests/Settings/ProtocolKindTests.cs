using HarnessShifter.Core.Providers;

namespace HarnessShifter.Cli.Tests.Settings;

public class ProtocolKindTests
{
    [Test]
    public async Task ProtocolKind_maps_to_flag_values()
    {
        await Assert.That(ProtocolKind.OpenAiChat.ToString()).IsEqualTo("OpenAiChat");
        await Assert.That(ProtocolKind.OpenAiResponses.ToString()).IsEqualTo("OpenAiResponses");
        await Assert.That(ProtocolKind.Anthropic.ToString()).IsEqualTo("Anthropic");
    }
}
