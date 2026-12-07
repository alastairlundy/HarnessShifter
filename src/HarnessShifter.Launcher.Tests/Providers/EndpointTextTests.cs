using HarnessShifter.Launcher.Core.Providers;

namespace HarnessShifter.Launcher.Tests.Providers;

public class EndpointTextTests
{
    [Test]
    public async Task TrimTrailingPathSlash_trims_a_path_slash_and_a_bare_origin()
    {
        // The two common contracts: a /v1/ base reaches the harness as /v1,
        // and a bare origin keeps dropping its root slash.
        await Assert.That(
            EndpointText.TrimTrailingPathSlash(new Uri("https://host/v1/"))).IsEqualTo("https://host/v1");
        await Assert.That(
            EndpointText.TrimTrailingPathSlash(new Uri("https://host/"))).IsEqualTo("https://host");
        await Assert.That(
            EndpointText.TrimTrailingPathSlash(new Uri("https://host/v1"))).IsEqualTo("https://host/v1");
    }

    [Test]
    public async Task TrimTrailingPathSlash_does_not_mangle_a_query_ending_in_a_slash()
    {
        // Trailing-slash trimming is a path concern only: trimming the whole
        // string used to chop a query's final "/" off (https://host/v1?next=/
        // became https://host/v1?next=), corrupting it.
        await Assert.That(
            EndpointText.TrimTrailingPathSlash(new Uri("https://host/v1?next=/")))
            .IsEqualTo("https://host/v1?next=/");
        await Assert.That(
            EndpointText.TrimTrailingPathSlash(new Uri("https://host/v1/?next=/")))
            .IsEqualTo("https://host/v1?next=/");
        await Assert.That(
            EndpointText.TrimTrailingPathSlash(new Uri("https://host/v1?key=abc")))
            .IsEqualTo("https://host/v1?key=abc");
    }

    [Test]
    public async Task TrimTrailingPathSlash_trims_before_a_fragment_only()
    {
        // The fragment is left untouched; the slash before it is still
        // part of the path and is trimmed.
        await Assert.That(
            EndpointText.TrimTrailingPathSlash(new Uri("https://host/v1/#top")))
            .IsEqualTo("https://host/v1#top");
    }

    [Test]
    public async Task TrimTrailingResponsesSuffix_drops_a_single_trailing_segment()
    {
        // The launch-side normalisation for the adapters whose harness
        // appends /responses itself: slash-trim plus one segment gone. Only
        // one occurrence goes - a doubled user endpoint keeps one.
        await Assert.That(
            EndpointText.TrimTrailingResponsesSuffix(new Uri("https://host/v1/responses")))
            .IsEqualTo("https://host/v1");
        await Assert.That(
            EndpointText.TrimTrailingResponsesSuffix(new Uri("https://host/v1/responses/")))
            .IsEqualTo("https://host/v1");
        await Assert.That(
            EndpointText.TrimTrailingResponsesSuffix(new Uri("https://host/responses/responses")))
            .IsEqualTo("https://host/responses");
    }

    [Test]
    public async Task TrimTrailingResponsesSuffix_is_segment_exact_and_case_insensitive()
    {
        // A partial match (/responsesfoo) is not a segment; the casing of
        // the real segment does not matter on the wire.
        await Assert.That(
            EndpointText.TrimTrailingResponsesSuffix(new Uri("https://host/v1/responsesfoo")))
            .IsEqualTo("https://host/v1/responsesfoo");
        await Assert.That(
            EndpointText.TrimTrailingResponsesSuffix(new Uri("https://host/v1/Responses")))
            .IsEqualTo("https://host/v1");
    }

    [Test]
    public async Task TrimTrailingResponsesSuffix_keeps_the_query_and_fragment()
    {
        // Gated proxies carry their credential in the query; the segment
        // drop is a path concern only.
        await Assert.That(
            EndpointText.TrimTrailingResponsesSuffix(new Uri("https://host/v1/responses?key=abc")))
            .IsEqualTo("https://host/v1?key=abc");
        await Assert.That(
            EndpointText.TrimTrailingResponsesSuffix(new Uri("https://host/v1/responses#top")))
            .IsEqualTo("https://host/v1#top");
    }

    [Test]
    public async Task TrimTrailingResponsesSuffix_leaves_other_paths_unchanged()
    {
        await Assert.That(
            EndpointText.TrimTrailingResponsesSuffix(new Uri("https://host/v1")))
            .IsEqualTo("https://host/v1");
        await Assert.That(
            EndpointText.TrimTrailingResponsesSuffix(new Uri("https://host")))
            .IsEqualTo("https://host");
    }

    [Test]
    public async Task TrimTrailingWirePathSuffix_drops_each_copilot_wire_path()
    {
        // Copilot joins its own wire path onto the base URL; an endpoint that
        // already names one must not produce a doubled request path.
        await Assert.That(
            EndpointText.TrimTrailingWirePathSuffix(new Uri("https://host/v1/responses")))
            .IsEqualTo("https://host/v1");
        await Assert.That(
            EndpointText.TrimTrailingWirePathSuffix(new Uri("https://host/v1/chat/completions")))
            .IsEqualTo("https://host/v1");
        await Assert.That(
            EndpointText.TrimTrailingWirePathSuffix(new Uri("https://host/v1/messages")))
            .IsEqualTo("https://host/v1");
        await Assert.That(
            EndpointText.TrimTrailingWirePathSuffix(new Uri("https://host/v1/responses/")))
            .IsEqualTo("https://host/v1");
    }

    [Test]
    public async Task TrimTrailingWirePathSuffix_is_segment_exact_case_insensitive_and_single()
    {
        await Assert.That(
            EndpointText.TrimTrailingWirePathSuffix(new Uri("https://host/v1/responsesfoo")))
            .IsEqualTo("https://host/v1/responsesfoo");
        await Assert.That(
            EndpointText.TrimTrailingWirePathSuffix(new Uri("https://host/v1/Chat/Completions")))
            .IsEqualTo("https://host/v1");
        await Assert.That(
            EndpointText.TrimTrailingWirePathSuffix(new Uri("https://host/v1/responses/responses")))
            .IsEqualTo("https://host/v1/responses");
    }

    [Test]
    public async Task TrimTrailingWirePathSuffix_keeps_the_query_and_fragment()
    {
        await Assert.That(
            EndpointText.TrimTrailingWirePathSuffix(new Uri("https://host/v1/chat/completions?key=abc")))
            .IsEqualTo("https://host/v1?key=abc");
        await Assert.That(
            EndpointText.TrimTrailingWirePathSuffix(new Uri("https://host/v1/messages#top")))
            .IsEqualTo("https://host/v1#top");
    }

    [Test]
    public async Task TrimTrailingWirePathSuffix_leaves_other_paths_unchanged()
    {
        await Assert.That(
            EndpointText.TrimTrailingWirePathSuffix(new Uri("https://host/v1")))
            .IsEqualTo("https://host/v1");
        await Assert.That(
            EndpointText.TrimTrailingWirePathSuffix(new Uri("https://host")))
            .IsEqualTo("https://host");
    }

    [Test]
    public async Task TrimTrailingWirePathSuffix_keeps_authorities_that_look_like_segments()
    {
        // The suffix must come from the path only, never from the authority.
        await Assert.That(
            EndpointText.TrimTrailingWirePathSuffix(new Uri("http://messages")))
            .IsEqualTo("http://messages");
        await Assert.That(
            EndpointText.TrimTrailingWirePathSuffix(new Uri("http://responses")))
            .IsEqualTo("http://responses");
        await Assert.That(
            EndpointText.TrimTrailingWirePathSuffix(new Uri("http://messages/v1/messages")))
            .IsEqualTo("http://messages/v1");
    }

    [Test]
    public async Task TrimTrailingResponsesSegment_drops_a_single_trailing_segment()
    {
        // The path-only variant (model-catalogue requests): the caller hands
        // over a bare path, trailing slash included.
        await Assert.That(
            EndpointText.TrimTrailingResponsesSegment("/v1/responses"))
            .IsEqualTo("/v1");
        await Assert.That(
            EndpointText.TrimTrailingResponsesSegment("/v1/responses/"))
            .IsEqualTo("/v1");
        await Assert.That(
            EndpointText.TrimTrailingResponsesSegment("/v1/responsesfoo"))
            .IsEqualTo("/v1/responsesfoo");
        await Assert.That(
            EndpointText.TrimTrailingResponsesSegment("/v1"))
            .IsEqualTo("/v1");
    }

    [Test]
    public async Task TrimAnthropicAppendedPath_removes_the_suffixes_Claude_Code_adds()
    {
        await Assert.That(EndpointText.TrimAnthropicAppendedPath(
            "https://api.example.com/v1")).IsEqualTo("https://api.example.com");
        await Assert.That(EndpointText.TrimAnthropicAppendedPath(
            "https://api.example.com/v1/messages/")).IsEqualTo("https://api.example.com");
        await Assert.That(EndpointText.TrimAnthropicAppendedPath(
            "https://opencode.ai/inference/go/anthropic/v1/messages"))
            .IsEqualTo("https://opencode.ai/inference/go/anthropic");
        await Assert.That(EndpointText.TrimAnthropicAppendedPath(
            "https://api.example.com/v1/v1")).IsEqualTo("https://api.example.com");
        await Assert.That(EndpointText.TrimAnthropicAppendedPath(
            "https://api.example.com/v1?key=abc")).IsEqualTo("https://api.example.com?key=abc");
    }

    [Test]
    public async Task TrimAnthropicAppendedPath_leaves_an_uninferrable_path_alone()
    {
        // The segments are in the wrong order: removing /messages would leave
        // /v1/anthropic, which Claude Code would still double. The guard
        // refuses this shape instead of guessing a base.
        const string supplied = "https://opencode.ai/inference/go/v1/anthropic/messages";
        await Assert.That(EndpointText.TrimAnthropicAppendedPath(supplied)).IsEqualTo(supplied);
        await Assert.That(EndpointText.HasAppendedAnthropicPath(new Uri(supplied))).IsTrue();

        // Suffixes Claude Code adds are gone after the trim, so the guard's
        // second check passes for the shapes it can fix.
        await Assert.That(EndpointText.HasAppendedAnthropicPath(
            new Uri(EndpointText.TrimAnthropicAppendedPath("https://api.example.com/v1")))).IsFalse();
        await Assert.That(EndpointText.HasAppendedAnthropicPath(
            new Uri("https://opencode.ai/inference/go/anthropic"))).IsFalse();
    }

    [Test]
    public async Task HasAppendedCopilotMessagesPath_checks_only_the_messages_tail()
    {
        // Copilot appends /messages, not /v1/messages: a trailing /v1 is a
        // valid base for its Anthropic provider.
        await Assert.That(EndpointText.HasAppendedCopilotMessagesPath(
            new Uri("https://host/v1/messages"))).IsTrue();
        await Assert.That(EndpointText.HasAppendedCopilotMessagesPath(
            new Uri("https://host/messages?key=abc"))).IsTrue();
        await Assert.That(EndpointText.HasAppendedCopilotMessagesPath(
            new Uri("https://host/v1"))).IsFalse();
    }

    [Test]
    public async Task TrimTrailingMessagesSegment_drops_a_single_messages_tail()
    {
        await Assert.That(EndpointText.TrimTrailingMessagesSegment(
            new Uri("https://api.example.com/v1/messages")))
            .IsEqualTo("https://api.example.com/v1");
        await Assert.That(EndpointText.TrimTrailingMessagesSegment(
            new Uri("https://api.example.com/v1/messages/")))
            .IsEqualTo("https://api.example.com/v1");
        await Assert.That(EndpointText.TrimTrailingMessagesSegment(
            new Uri("https://api.example.com/v1/messages?key=abc")))
            .IsEqualTo("https://api.example.com/v1?key=abc");
        await Assert.That(EndpointText.TrimTrailingMessagesSegment(
            new Uri("https://api.example.com/v1")))
            .IsEqualTo("https://api.example.com/v1");
        // The authority is not a path suffix and stays intact.
        await Assert.That(EndpointText.TrimTrailingMessagesSegment(
            new Uri("http://messages/v1")))
            .IsEqualTo("http://messages/v1");
    }

    [Test]
    public async Task HasAppendedMessagesPath_checks_only_the_messages_tail()
    {
        await Assert.That(EndpointText.HasAppendedMessagesPath(
            new Uri("https://host/v1/messages"))).IsTrue();
        await Assert.That(EndpointText.HasAppendedMessagesPath(
            new Uri("https://host/v1"))).IsFalse();
    }
}
