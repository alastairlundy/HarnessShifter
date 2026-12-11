using System.Text.Json;
using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.SessionIdManager.Tests.Sessions;

/// <summary>
/// The hash must follow logical content, not JSON formatting. These tests
/// cover both canonical forms, array content, tool calls, and the optional
/// tool call identifier.
/// </summary>
public class CanonicalMessageTests
{
    [Test]
    public async Task Different_json_formatting_hashes_identically()
    {
        const string compact = """
            {"role":"user","content":"Hello, world!"}
            """;
        const string expanded = """
            {
              "content" : "Hello, world!",
              "role" : "user"
            }
            """;

        string compactHash = CanonicalMessage.HashHistoryMessage(Parse(compact));
        string expandedHash = CanonicalMessage.HashHistoryMessage(Parse(expanded));

        await Assert.That(expandedHash).IsEqualTo(compactHash);
    }

    [Test]
    public async Task Array_content_concatenates_text_parts()
    {
        const string arrayContent = """
            {"role":"user","content":[{"type":"text","text":"Hello, "},{"type":"text","text":"world!"}]}
            """;
        const string stringContent = """
            {"role":"user","content":"Hello, world!"}
            """;
        const string withNonTextPart = """
            {"role":"user","content":[{"type":"image_url","image_url":{"url":"x"}},{"type":"text","text":"Hello, world!"}]}
            """;

        string expected = CanonicalMessage.HashHistoryMessage(Parse(stringContent));

        await Assert.That(CanonicalMessage.HashHistoryMessage(Parse(arrayContent))).IsEqualTo(expected);
        await Assert.That(CanonicalMessage.HashHistoryMessage(Parse(withNonTextPart))).IsEqualTo(expected);
    }

    [Test]
    public async Task Tool_calls_are_canonicalized()
    {
        const string first = """
            {"role":"assistant","content":null,"tool_calls":[{"id":"call_1","type":"function","function":{"name":"lookup","arguments":"{\"a\": 1, \"b\": 2}"}}]}
            """;
        const string reformatted = """
            {
              "tool_calls" : [
                {
                  "function" : {
                    "arguments" : "{ \"b\":2, \"a\":1 }",
                    "name" : "lookup"
                  },
                  "id" : "call_1",
                  "type" : "function"
                }
              ],
              "content" : null,
              "role" : "assistant"
            }
            """;
        const string differentArguments = """
            {"role":"assistant","content":null,"tool_calls":[{"id":"call_1","type":"function","function":{"name":"lookup","arguments":"{\"a\": 2, \"b\": 2}"}}]}
            """;

        string expected = CanonicalMessage.HashHistoryMessage(Parse(first));

        await Assert.That(CanonicalMessage.HashHistoryMessage(Parse(reformatted))).IsEqualTo(expected);
        await Assert.That(CanonicalMessage.HashHistoryMessage(Parse(differentArguments))).IsNotEqualTo(expected);
    }

    [Test]
    public async Task Malformed_arguments_do_not_collide_with_parsed_arguments()
    {
        const string parsed = """
            {"role":"assistant","content":null,"tool_calls":[{"id":"call_1","type":"function","function":{"name":"lookup","arguments":"{\"a\":1}"}}]}
            """;
        const string malformed = """
            {"role":"assistant","content":null,"tool_calls":[{"id":"call_1","type":"function","function":{"name":"lookup","arguments":"{\"a\":1,}"}}]}
            """;

        string parsedHash = CanonicalMessage.HashHistoryMessage(Parse(parsed));
        string malformedHash = CanonicalMessage.HashHistoryMessage(Parse(malformed));

        await Assert.That(malformedHash).IsNotEqualTo(parsedHash);
    }

    [Test]
    public async Task Arguments_with_unpaired_surrogates_do_not_throw_and_stay_distinct()
    {
        // JsonDocument.Parse accepts unpaired-surrogate escapes, but
        // GetString() on them throws InvalidOperationException. Every
        // arguments shape below used to escape canonicalization that way.
        const string loneSurrogateString = """
            {"role":"assistant","content":null,"tool_calls":[{"id":"call_1","type":"function","function":{"name":"lookup","arguments":"\ud800"}}]}
            """;
        const string otherLoneSurrogateString = """
            {"role":"assistant","content":null,"tool_calls":[{"id":"call_1","type":"function","function":{"name":"lookup","arguments":"\udc00"}}]}
            """;
        const string loneSurrogateObject = """
            {"role":"assistant","content":null,"tool_calls":[{"id":"call_1","type":"function","function":{"name":"lookup","arguments":{"a":"\ud800"}}}]}
            """;
        const string loneSurrogateJsonText = """
            {"role":"assistant","content":null,"tool_calls":[{"id":"call_1","type":"function","function":{"name":"lookup","arguments":"{\"a\":\"\\ud800\"}"}}]}
            """;
        const string ordinaryObject = """
            {"role":"assistant","content":null,"tool_calls":[{"id":"call_1","type":"function","function":{"name":"lookup","arguments":{"a":"x"}}}]}
            """;

        string loneStringHash = CanonicalMessage.HashHistoryMessage(Parse(loneSurrogateString));
        string otherLoneHash = CanonicalMessage.HashHistoryMessage(Parse(otherLoneSurrogateString));
        string loneObjectHash = CanonicalMessage.HashHistoryMessage(Parse(loneSurrogateObject));
        string loneJsonTextHash = CanonicalMessage.HashHistoryMessage(Parse(loneSurrogateJsonText));
        string ordinaryHash = CanonicalMessage.HashHistoryMessage(Parse(ordinaryObject));

        await Assert.That(otherLoneHash).IsNotEqualTo(loneStringHash);
        await Assert.That(loneObjectHash).IsNotEqualTo(ordinaryHash);
        await Assert.That(loneJsonTextHash).IsNotEqualTo(loneObjectHash);
        await Assert.That(loneStringHash).IsNotEqualTo(ordinaryHash);
    }

    [Test]
    public async Task Tool_call_id_presence_and_value_change_the_hash()
    {
        const string withId = """
            {"role":"tool","content":"result","tool_call_id":"call_1"}
            """;
        const string withoutId = """
            {"role":"tool","content":"result"}
            """;
        const string differentId = """
            {"role":"tool","content":"result","tool_call_id":"call_2"}
            """;

        string expected = CanonicalMessage.HashHistoryMessage(Parse(withId));

        await Assert.That(CanonicalMessage.HashHistoryMessage(Parse(withoutId))).IsNotEqualTo(expected);
        await Assert.That(CanonicalMessage.HashHistoryMessage(Parse(differentId))).IsNotEqualTo(expected);
    }

    [Test]
    public async Task Role_participates_in_the_history_hash()
    {
        const string userMessage = """
            {"role":"user","content":"Hello"}
            """;
        const string assistantMessage = """
            {"role":"assistant","content":"Hello"}
            """;

        await Assert.That(CanonicalMessage.HashHistoryMessage(Parse(assistantMessage)))
            .IsNotEqualTo(CanonicalMessage.HashHistoryMessage(Parse(userMessage)));
    }

    [Test]
    public async Task Assistant_replies_and_history_messages_use_the_shared_hash()
    {
        const string compactReply = """
            {"content":"Hi","tool_calls":[{"id":"call_1","type":"function","function":{"name":"lookup","arguments":"{\"a\":1}"}}]}
            """;
        const string expandedReply = """
            {
              "tool_calls" : [
                {
                  "function" : {
                    "arguments" : "{ \"a\" : 1 }",
                    "name" : "lookup"
                  },
                  "id" : "call_1",
                  "type" : "function"
                }
              ],
              "content" : "Hi"
            }
            """;
        JsonElement reply = Parse(compactReply);
        JsonElement historyMessage = Parse("""{"role":"user","content":"Hi"}""");

        string expectedReplyHash = CanonicalMessage.Hash(CanonicalMessage.CanonicalizeAssistantReply(reply));
        string expectedMessageHash = CanonicalMessage.Hash(CanonicalMessage.CanonicalizeHistoryMessage(historyMessage));

        await Assert.That(CanonicalMessage.HashAssistantReply(reply)).IsEqualTo(expectedReplyHash);
        await Assert.That(CanonicalMessage.HashAssistantReply(Parse(expandedReply))).IsEqualTo(expectedReplyHash);
        await Assert.That(CanonicalMessage.HashHistoryMessage(historyMessage)).IsEqualTo(expectedMessageHash);
    }

    private static JsonElement Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
