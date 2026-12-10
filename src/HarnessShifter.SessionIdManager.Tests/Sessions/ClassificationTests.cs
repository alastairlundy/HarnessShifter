using System.Text.Json;
using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.SessionIdManager.Tests.Sessions;

/// <summary>
/// The structural conditions and the two thresholds decide auxiliary versus
/// conversation. Each test changes one condition or one boundary value.
/// </summary>
public class ClassificationTests
{
    [Test]
    public async Task Canonical_auxiliary_request_is_auxiliary()
    {
        JsonElement request = Request(OneMessage("\"Generate a title\""), "\"max_tokens\":16", stream: false);

        await Assert.That(Classification.Classify(request, new ServiceSettings()))
            .IsEqualTo(RequestKind.Auxiliary);
    }

    [Test]
    public async Task Canonical_conversation_request_is_conversation()
    {
        const string messages = """
            [{"role":"system","content":"Be brief"},{"role":"user","content":"Hello"}]
            """;

        await Assert.That(Classification.Classify(Request(messages), new ServiceSettings()))
            .IsEqualTo(RequestKind.Conversation);
    }

    [Test]
    public async Task Streaming_request_is_conversation()
    {
        JsonElement request = Request(OneMessage("\"Generate a title\""), "\"max_tokens\":16", stream: true);

        await Assert.That(Classification.Classify(request, new ServiceSettings()))
            .IsEqualTo(RequestKind.Conversation);
    }

    [Test]
    public async Task A_stream_value_that_is_not_the_true_literal_does_not_block_auxiliary()
    {
        const string request = """
            {"stream":"true","messages":[{"role":"user","content":"Title"}],"max_tokens":16}
            """;

        await Assert.That(Classification.Classify(Parse(request), new ServiceSettings()))
            .IsEqualTo(RequestKind.Auxiliary);
    }

    [Test]
    public async Task Two_messages_is_conversation()
    {
        const string messages = """
            [{"role":"user","content":"Title"},{"role":"assistant","content":"Sure"}]
            """;
        JsonElement request = Request(messages, "\"max_tokens\":16");

        await Assert.That(Classification.Classify(request, new ServiceSettings()))
            .IsEqualTo(RequestKind.Conversation);
    }

    [Test]
    public async Task An_empty_messages_array_is_conversation()
    {
        await Assert.That(Classification.Classify(Request("[]", "\"max_tokens\":16"), new ServiceSettings()))
            .IsEqualTo(RequestKind.Conversation);
    }

    [Test]
    public async Task Text_at_the_threshold_is_auxiliary_and_one_over_is_conversation()
    {
        ServiceSettings settings = new();
        string text = new('x', settings.MaxMessageTextCharacters);
        JsonElement atThreshold = Request(OneMessage(JsonSerializer.Serialize(text)), "\"max_tokens\":16");
        JsonElement oneOver = Request(OneMessage(JsonSerializer.Serialize(text + "x")), "\"max_tokens\":16");

        await Assert.That(Classification.Classify(atThreshold, settings)).IsEqualTo(RequestKind.Auxiliary);
        await Assert.That(Classification.Classify(oneOver, settings)).IsEqualTo(RequestKind.Conversation);
    }

    [Test]
    public async Task Limit_at_the_threshold_is_auxiliary_and_one_over_is_conversation()
    {
        ServiceSettings settings = new();
        JsonElement atThreshold = Request(OneMessage("\"Title\""), $"\"max_tokens\":{settings.MaxLimitValue}");
        JsonElement oneOver = Request(OneMessage("\"Title\""), $"\"max_tokens\":{settings.MaxLimitValue + 1}");

        await Assert.That(Classification.Classify(atThreshold, settings)).IsEqualTo(RequestKind.Auxiliary);
        await Assert.That(Classification.Classify(oneOver, settings)).IsEqualTo(RequestKind.Conversation);
    }

    [Test]
    public async Task Missing_zero_and_negative_limits_are_conversation()
    {
        JsonElement missing = Request(OneMessage("\"Title\""));
        JsonElement zero = Request(OneMessage("\"Title\""), "\"max_tokens\":0");
        JsonElement negative = Request(OneMessage("\"Title\""), "\"max_tokens\":-1");

        await Assert.That(Classification.Classify(missing, new ServiceSettings())).IsEqualTo(RequestKind.Conversation);
        await Assert.That(Classification.Classify(zero, new ServiceSettings())).IsEqualTo(RequestKind.Conversation);
        await Assert.That(Classification.Classify(negative, new ServiceSettings())).IsEqualTo(RequestKind.Conversation);
    }

    [Test]
    public async Task Every_limit_field_name_qualifies()
    {
        string[] fields = ["max_tokens", "max_completion_tokens", "max_output_tokens"];
        foreach (string field in fields)
        {
            JsonElement request = Request(OneMessage("\"Title\""), $"\"{field}\":16");

            await Assert.That(Classification.Classify(request, new ServiceSettings()))
                .IsEqualTo(RequestKind.Auxiliary);
        }
    }

    [Test]
    public async Task One_qualifying_limit_field_is_enough()
    {
        const string request = """
            {"messages":[{"role":"user","content":"Title"}],"max_tokens":0,"max_completion_tokens":16}
            """;

        await Assert.That(Classification.Classify(Parse(request), new ServiceSettings()))
            .IsEqualTo(RequestKind.Auxiliary);
    }

    [Test]
    public async Task Array_content_uses_the_concatenated_text_length()
    {
        const string arrayContent = """
            [{"type":"text","text":"abc"},{"type":"image_url","image_url":{"url":"ignored"}},{"type":"text","text":"def"}]
            """;
        ServiceSettings settings = new() { MaxMessageTextCharacters = 6 };
        JsonElement request = Request(OneMessage(arrayContent), "\"max_tokens\":16");

        await Assert.That(Classification.Classify(request, settings)).IsEqualTo(RequestKind.Auxiliary);

        ServiceSettings tighter = new() { MaxMessageTextCharacters = 5 };
        await Assert.That(Classification.Classify(request, tighter)).IsEqualTo(RequestKind.Conversation);
    }

    [Test]
    public async Task Changing_a_threshold_flips_a_borderline_request()
    {
        JsonElement request = Request(OneMessage("\"12345678\""), "\"max_tokens\":4");

        await Assert.That(Classification.Classify(request, new ServiceSettings())).IsEqualTo(RequestKind.Auxiliary);

        ServiceSettings textTightened = new() { MaxMessageTextCharacters = 7 };
        await Assert.That(Classification.Classify(request, textTightened)).IsEqualTo(RequestKind.Conversation);

        ServiceSettings limitTightened = new() { MaxLimitValue = 3 };
        await Assert.That(Classification.Classify(request, limitTightened)).IsEqualTo(RequestKind.Conversation);
    }

    [Test]
    public async Task Malformed_requests_are_conversation_requests()
    {
        JsonElement nonObject = Parse("[]");
        JsonElement empty = Parse("{}");
        JsonElement objectMessages = Parse("""{"messages":{},"max_tokens":16}""");

        await Assert.That(Classification.Classify(nonObject, new ServiceSettings())).IsEqualTo(RequestKind.Conversation);
        await Assert.That(Classification.Classify(empty, new ServiceSettings())).IsEqualTo(RequestKind.Conversation);
        await Assert.That(Classification.Classify(objectMessages, new ServiceSettings())).IsEqualTo(RequestKind.Conversation);
    }

    private static string OneMessage(string content) =>
        $"[{{\"role\":\"user\",\"content\":{content}}}]";

    private static JsonElement Request(string messages, string? limit = null, bool? stream = null)
    {
        string streamPart = stream is null ? string.Empty : $"\"stream\":{(stream.Value ? "true" : "false")},";
        string limitPart = limit is null ? string.Empty : $",{limit}";
        return Parse($"{{{streamPart}\"messages\":{messages}{limitPart}}}");
    }

    private static JsonElement Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
