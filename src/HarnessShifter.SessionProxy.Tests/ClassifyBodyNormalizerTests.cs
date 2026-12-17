using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.SessionProxy.Tests;

/// <summary>
/// The classify projection carries conversation history only. Forwarding uses
/// the original body; these tests pin what the session service receives.
/// </summary>
public class ClassifyBodyNormalizerTests
{
    private const string ResponsesProtocol = "openai-responses";

    [Test]
    public async Task Responses_history_is_projected_into_chat_messages()
    {
        string request = """
            {"model":"gpt-5","api_key":"secret-key","instructions":"Be brief.","input":[{"type":"message","role":"user","content":[{"type":"input_text","text":"Hello"}]},{"type":"function_call","call_id":"c1","name":"lookup","arguments":"{\"q\":1}"},{"type":"function_call_output","call_id":"c1","output":"found"},{"type":"reasoning","id":"r1"}]}
            """;

        string body = ClassifyBodyNormalizer.ForClassify(request, ResponsesProtocol);

        await Assert.That(body).IsEqualTo(
            """
            {"messages":[{"role":"system","content":"Be brief."},{"role":"user","content":"Hello"},{"role":"assistant","content":"","tool_calls":[{"id":"c1","type":"function","function":{"name":"lookup","arguments":"{\u0022q\u0022:1}"}}]},{"role":"tool","content":"found","tool_call_id":"c1"}]}
            """);
        await Assert.That(body.Contains("secret-key", StringComparison.Ordinal)).IsFalse();
        await Assert.That(body.Contains("api_key", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task Responses_string_input_becomes_one_user_message()
    {
        string request = """{"input":"Hello","max_output_tokens":64}""";

        string body = ClassifyBodyNormalizer.ForClassify(request, ResponsesProtocol);

        await Assert.That(body).IsEqualTo("""{"messages":[{"role":"user","content":"Hello"}]}""");
    }

    [Test]
    public async Task Chat_completions_body_keeps_classification_fields_and_drops_everything_else()
    {
        string request = """
            {"model":"gpt-test","api_key":"secret-key","messages":[{"role":"user","content":"Hello"}],"stream":true,"max_tokens":64,"temperature":0.5}
            """;

        string body = ClassifyBodyNormalizer.ForClassify(request, "openai-chat");

        await Assert.That(body).IsEqualTo(
            """{"messages":[{"role":"user","content":"Hello"}],"stream":true,"max_tokens":64}""");
        await Assert.That(body.Contains("secret-key", StringComparison.Ordinal)).IsFalse();
        await Assert.That(body.Contains("temperature", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task Anthropic_body_keeps_its_messages()
    {
        string request = """
            {"model":"claude","system":"Be brief.","messages":[{"role":"user","content":[{"type":"text","text":"Hello"}]}]}
            """;

        string body = ClassifyBodyNormalizer.ForClassify(request, "anthropic");

        await Assert.That(body).IsEqualTo(
            """{"messages":[{"role":"user","content":[{"type":"text","text":"Hello"}]}]}""");
    }

    [Test]
    public async Task Responses_shaped_body_under_another_protocol_is_not_rewritten()
    {
        string request = """{"input":"Hello","api_key":"secret-key"}""";

        string body = ClassifyBodyNormalizer.ForClassify(request, "openai-chat");

        await Assert.That(body).IsEqualTo("{}");
    }

    [Test]
    public async Task Malformed_body_is_returned_verbatim()
    {
        string request = "{\"messages\":[";

        string body = ClassifyBodyNormalizer.ForClassify(request, ResponsesProtocol);

        await Assert.That(body).IsEqualTo(request);
    }
}
