using HarnessShifter.Core.Providers;

namespace HarnessShifter.Cli.Tests.Settings;

public class ProviderTests
{
    [Test]
    public async Task Backend_record_stores_all_fields()
    {
        Provider backend = new Provider
        {
            Name = "my-api",
            BaseUri = new Uri("https://api.openai.com/v1"),
            DefaultProtocol = ProtocolKind.OpenAiChat,
            DefaultModel = "gpt-4",
            SessionHeader = "X-Session-Id",
            ApiKey = "harness-shifter-key:my-api"
        };

        await Assert.That(backend.Name).IsEqualTo("my-api");
        await Assert.That(backend.BaseUri).IsEqualTo(new Uri("https://api.openai.com/v1"));
        await Assert.That(backend.DefaultProtocol).IsEqualTo(ProtocolKind.OpenAiChat);
        await Assert.That(backend.DefaultModel).IsEqualTo("gpt-4");
        await Assert.That(backend.SessionHeader).IsEqualTo("X-Session-Id");
        await Assert.That(backend.ApiKey).IsEqualTo("harness-shifter-key:my-api");
    }

    [Test]
    public async Task Backend_allows_null_optional_fields()
    {
        Provider backend = new Provider
        {
            Name = "minimal",
            BaseUri = new Uri("https://api.example.com"),
            DefaultProtocol = ProtocolKind.Anthropic
        };

        await Assert.That(backend.DefaultModel).IsNull();
        await Assert.That(backend.SessionHeader).IsNull();
        await Assert.That(backend.ApiKey).IsNull();
    }
}
