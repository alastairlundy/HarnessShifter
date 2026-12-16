namespace HarnessShifter.Protocols.Tests;

public class ProtocolParserTests
{
    [Test]
    [Arguments("openai-chat", ProtocolKind.OpenAiChat)]
    [Arguments("OPENAI-CHAT", ProtocolKind.OpenAiChat)]
    [Arguments("OpenAi-Chat", ProtocolKind.OpenAiChat)]
    [Arguments("openai-responses", ProtocolKind.OpenAiResponses)]
    [Arguments("OPENAI-RESPONSES", ProtocolKind.OpenAiResponses)]
    [Arguments("anthropic", ProtocolKind.Anthropic)]
    [Arguments("ANTHROPIC", ProtocolKind.Anthropic)]
    public async Task TryParse_matches_names_without_regard_to_case(string input, ProtocolKind expected)
    {
        await Assert.That(ProtocolParser.TryParse(input)).IsEqualTo(expected);
        await Assert.That(ProtocolParser.IsValid(input)).IsTrue();
    }

    [Test]
    [Arguments("")]
    [Arguments("openai")]
    [Arguments("openai-chat ")]
    [Arguments("anthropic/v1")]
    public async Task TryParse_rejects_names_outside_the_set(string input)
    {
        await Assert.That(ProtocolParser.TryParse(input) is null).IsTrue();
        await Assert.That(ProtocolParser.IsValid(input)).IsFalse();
    }

    [Test]
    public async Task TryParse_rejects_null()
    {
        await Assert.That(ProtocolParser.TryParse(null) is null).IsTrue();
        await Assert.That(ProtocolParser.IsValid(null)).IsFalse();
    }

    [Test]
    public async Task Names_lists_exactly_the_accepted_protocol_names()
    {
        IReadOnlyList<string> names = ProtocolParser.Names;

        await Assert.That(names.Count).IsEqualTo(3);
        await Assert.That(names[0]).IsEqualTo("openai-chat");
        await Assert.That(names[1]).IsEqualTo("openai-responses");
        await Assert.That(names[2]).IsEqualTo("anthropic");
    }

    [Test]
    [Arguments(ProtocolKind.OpenAiChat, "openai-chat")]
    [Arguments(ProtocolKind.OpenAiResponses, "openai-responses")]
    [Arguments(ProtocolKind.Anthropic, "anthropic")]
    public async Task Name_returns_the_lowercase_name(ProtocolKind protocol, string expected)
    {
        await Assert.That(ProtocolParser.Name(protocol)).IsEqualTo(expected);
    }
}
