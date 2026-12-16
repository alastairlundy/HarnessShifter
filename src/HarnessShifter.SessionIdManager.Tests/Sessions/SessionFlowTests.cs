using System.Collections;
using System.Reflection;
using System.Text.Json;
using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.SessionIdManager.Tests.Sessions;

/// <summary>
/// One test per continuation rule keeps the classify matrix readable:
/// auxiliary minting, exact matches, each new-session rule, divergence under
/// the unwind window, subagents, and missing declarations.
/// </summary>
public class SessionFlowTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly SessionContext Declared = new("opencode", "main");

    [Test]
    public async Task Classify_outcome_round_trips_identifier_kind_and_forked_flag()
    {
        JsonSerializerOptions options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        ClassifyOutcome original = new("ses_abc123abc123abc123", RequestKind.Conversation, true);

        string json = JsonSerializer.Serialize(original, options);
        ClassifyOutcome restored = JsonSerializer.Deserialize<ClassifyOutcome>(json, options);

        await Assert.That(restored).IsEqualTo(original);
        await Assert.That(restored.SessionId).IsEqualTo(original.SessionId);
        await Assert.That(restored.Kind).IsEqualTo(RequestKind.Conversation);
        await Assert.That(restored.Forked).IsTrue();
    }

    [Test]
    public async Task Auxiliary_request_mints_without_touching_the_tree()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());

        ClassifyOutcome decision = flow.Classify(Request(("user", "Make a title")), RequestKind.Auxiliary, Declared, Start);

        await Assert.That(decision.Kind).IsEqualTo(RequestKind.Auxiliary);
        await Assert.That(decision.Forked).IsFalse();
        await Assert.That(decision.SessionId.StartsWith("ses_", StringComparison.Ordinal)).IsTrue();
        await Assert.That(tree.NodeCount).IsEqualTo(0);
        await Assert.That(tree.List().Count).IsEqualTo(0);
        await Assert.That(tree.Contains(decision.SessionId)).IsFalse();
    }

    [Test]
    public async Task Repeating_a_registered_conversation_continues_and_timestamps_it()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());
        JsonElement request = Request(("system", "Be brief"), ("user", "Hello"));
        DateTimeOffset later = Start.AddMinutes(5);

        ClassifyOutcome first = flow.Classify(request, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome second = flow.Classify(request, RequestKind.Conversation, Declared, later);

        await Assert.That(first.Forked).IsTrue();
        await Assert.That(second.SessionId).IsEqualTo(first.SessionId);
        await Assert.That(second.Forked).IsFalse();
        await Assert.That(tree.List().Count).IsEqualTo(1);
        await Assert.That(tree.FindChain(Hashes(request))!.LastActivityUtc).IsEqualTo(later);
    }

    [Test]
    public async Task A_new_turn_extends_the_registered_chain_under_the_same_identifier()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());
        JsonElement firstRequest = Request(("system", "Be brief"), ("user", "Hello"));
        JsonElement nextRequest = Request(("system", "Be brief"), ("user", "Hello"), ("assistant", "Hi"));

        ClassifyOutcome first = flow.Classify(firstRequest, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome second = flow.Classify(nextRequest, RequestKind.Conversation, Declared, Start.AddSeconds(30));

        await Assert.That(second.SessionId).IsEqualTo(first.SessionId);
        await Assert.That(second.Forked).IsFalse();
        await Assert.That(tree.List().Count).IsEqualTo(2);
        await Assert.That(tree.FindChain(Hashes(nextRequest))).IsNotNull();
    }

    [Test]
    public async Task A_different_system_prompt_mints_a_new_session()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());
        JsonElement firstRequest = Request(("system", "Be brief"), ("user", "Hello"));
        JsonElement secondRequest = Request(("system", "Be verbose"), ("user", "Hello"));

        ClassifyOutcome first = flow.Classify(firstRequest, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome second = flow.Classify(secondRequest, RequestKind.Conversation, Declared, Start);

        await Assert.That(second.SessionId).IsNotEqualTo(first.SessionId);
        await Assert.That(second.Forked).IsTrue();
        await Assert.That(tree.List().Count).IsEqualTo(2);
    }

    [Test]
    public async Task A_different_starting_user_message_with_no_other_message_mints_a_new_session()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());

        ClassifyOutcome first = flow.Classify(Request(("user", "Alpha")), RequestKind.Conversation, Declared, Start);
        ClassifyOutcome second = flow.Classify(Request(("user", "Beta")), RequestKind.Conversation, Declared, Start);

        await Assert.That(second.SessionId).IsNotEqualTo(first.SessionId);
        await Assert.That(second.Forked).IsTrue();
        await Assert.That(tree.List().Count).IsEqualTo(2);
    }

    [Test]
    public async Task A_different_harness_with_the_same_history_mints_a_new_session()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());
        JsonElement request = Request(("system", "Be brief"), ("user", "Hello"));

        ClassifyOutcome first = flow.Classify(request, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome second = flow.Classify(
            request,
            RequestKind.Conversation,
            new SessionContext("kilo", "main"),
            Start);

        await Assert.That(second.SessionId).IsNotEqualTo(first.SessionId);
        await Assert.That(second.Forked).IsTrue();
        await Assert.That(tree.List().Count).IsEqualTo(2);
    }

    [Test]
    public async Task A_different_agent_with_no_shared_history_mints_a_new_session()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());
        JsonElement request = Request(("user", "Hello"));

        ClassifyOutcome first = flow.Classify(request, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome second = flow.Classify(
            request,
            RequestKind.Conversation,
            new SessionContext("opencode", "sub"),
            Start);

        await Assert.That(second.SessionId).IsNotEqualTo(first.SessionId);
        await Assert.That(second.Forked).IsTrue();
        await Assert.That(tree.List().Count).IsEqualTo(2);
    }

    [Test]
    public async Task Divergence_with_a_new_system_prompt_agent_or_harness_mints_a_new_session()
    {
        JsonElement registered = Request(("system", "Rules"), ("user", "Hello"), ("assistant", "Hi"));
        JsonElement sameSystem = Request(("system", "Rules"), ("user", "Hello again"));
        JsonElement newSystem = Request(("system", "New rules"), ("user", "Hello again"));
        SessionContext[] changedDeclarations =
        [
            new("opencode", "sub"),
            new("kilo", "main"),
        ];

        foreach (SessionContext changed in changedDeclarations)
        {
            PrefixTree tree = new();
            SessionFlow flow = new(tree, new ServiceSettings());
            ClassifyOutcome first = flow.Classify(registered, RequestKind.Conversation, Declared, Start);

            ClassifyOutcome second = flow.Classify(sameSystem, RequestKind.Conversation, changed, Start.AddSeconds(30));

            await Assert.That(second.SessionId).IsNotEqualTo(first.SessionId);
            await Assert.That(second.Forked).IsTrue();
        }

        PrefixTree systemTree = new();
        SessionFlow systemFlow = new(systemTree, new ServiceSettings());
        ClassifyOutcome systemFirst = systemFlow.Classify(registered, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome systemSecond = systemFlow.Classify(newSystem, RequestKind.Conversation, Declared, Start.AddSeconds(30));

        await Assert.That(systemSecond.SessionId).IsNotEqualTo(systemFirst.SessionId);
        await Assert.That(systemSecond.Forked).IsTrue();
    }

    [Test]
    public async Task A_divergence_inside_the_window_continues_and_one_outside_mints()
    {
        JsonElement registered = Request(("system", "Rules"), ("user", "Hello"), ("assistant", "Hi"));
        JsonElement diverged = Request(("system", "Rules"), ("user", "Edited"));

        PrefixTree insideTree = new();
        SessionFlow inside = new(insideTree, new ServiceSettings());
        ClassifyOutcome insideFirst = inside.Classify(registered, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome insideSecond = inside.Classify(diverged, RequestKind.Conversation, Declared, Start.AddMinutes(29).AddSeconds(59));

        await Assert.That(insideSecond.SessionId).IsEqualTo(insideFirst.SessionId);
        await Assert.That(insideSecond.Forked).IsFalse();
        await Assert.That(insideTree.List().Count).IsEqualTo(2);

        PrefixTree boundaryTree = new();
        SessionFlow boundary = new(boundaryTree, new ServiceSettings());
        ClassifyOutcome boundaryFirst = boundary.Classify(registered, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome boundarySecond = boundary.Classify(diverged, RequestKind.Conversation, Declared, Start.AddMinutes(30));

        await Assert.That(boundarySecond.SessionId).IsEqualTo(boundaryFirst.SessionId);

        PrefixTree outsideTree = new();
        SessionFlow outside = new(outsideTree, new ServiceSettings());
        ClassifyOutcome outsideFirst = outside.Classify(registered, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome outsideSecond = outside.Classify(diverged, RequestKind.Conversation, Declared, Start.AddMinutes(30).AddSeconds(1));

        await Assert.That(outsideSecond.SessionId).IsNotEqualTo(outsideFirst.SessionId);
        await Assert.That(outsideSecond.Forked).IsTrue();
        await Assert.That(outsideTree.List().Count).IsEqualTo(2);
    }

    [Test]
    public async Task The_configured_window_replaces_the_default()
    {
        ServiceSettings settings = new() { UnwindWindow = TimeSpan.FromMinutes(10) };
        JsonElement registered = Request(("system", "Rules"), ("user", "Hello"), ("assistant", "Hi"));
        JsonElement diverged = Request(("system", "Rules"), ("user", "Edited"));

        PrefixTree withinTree = new();
        SessionFlow within = new(withinTree, settings);
        ClassifyOutcome withinFirst = within.Classify(registered, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome withinSecond = within.Classify(diverged, RequestKind.Conversation, Declared, Start.AddMinutes(9));

        await Assert.That(withinSecond.SessionId).IsEqualTo(withinFirst.SessionId);

        PrefixTree beyondTree = new();
        SessionFlow beyond = new(beyondTree, settings);
        ClassifyOutcome beyondFirst = beyond.Classify(registered, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome beyondSecond = beyond.Classify(diverged, RequestKind.Conversation, Declared, Start.AddMinutes(11));

        await Assert.That(beyondSecond.SessionId).IsNotEqualTo(beyondFirst.SessionId);
    }

    [Test]
    public async Task Continued_divergence_registers_another_chain_under_the_same_identifier()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());
        JsonElement registered = Request(("system", "Rules"), ("user", "Hello"), ("assistant", "Hi"));
        JsonElement diverged = Request(("system", "Rules"), ("user", "Hello"), ("assistant", "Edited"));
        DateTimeOffset later = Start.AddMinutes(5);

        ClassifyOutcome first = flow.Classify(registered, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome second = flow.Classify(diverged, RequestKind.Conversation, Declared, later);

        IReadOnlyList<PrefixTree.ChainEntry> entries = tree.List();
        await Assert.That(second.SessionId).IsEqualTo(first.SessionId);
        await Assert.That(second.Forked).IsFalse();
        await Assert.That(entries.Count).IsEqualTo(2);
        await Assert.That(entries.All(entry => string.Equals(entry.SessionId, first.SessionId, StringComparison.Ordinal))).IsTrue();
        await Assert.That(entries[0].HistoryHash).IsNotEqualTo(entries[1].HistoryHash);
        await Assert.That(tree.FindChain(Hashes(registered))!.LastActivityUtc).IsEqualTo(later);
        await Assert.That(tree.FindChain(Hashes(diverged))!.LastActivityUtc).IsEqualTo(later);
    }

    [Test]
    public async Task A_subagent_gets_its_own_identifier_over_a_shared_prefix()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());
        JsonElement parent = Request(("system", "Rules"), ("user", "Hello"), ("assistant", "Hi"));
        JsonElement subagentRequest = Request(("system", "Rules"), ("user", "Hello"), ("assistant", "Different"));
        SessionContext subagent = new("opencode", "sub");

        ClassifyOutcome parentDecision = flow.Classify(parent, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome firstSubagent = flow.Classify(subagentRequest, RequestKind.Conversation, subagent, Start.AddSeconds(30));
        ClassifyOutcome secondSubagent = flow.Classify(subagentRequest, RequestKind.Conversation, subagent, Start.AddSeconds(60));

        await Assert.That(firstSubagent.SessionId).IsNotEqualTo(parentDecision.SessionId);
        await Assert.That(firstSubagent.Forked).IsTrue();
        await Assert.That(secondSubagent.SessionId).IsEqualTo(firstSubagent.SessionId);
        await Assert.That(secondSubagent.Forked).IsFalse();
        await Assert.That(tree.List().Count).IsEqualTo(2);
    }

    [Test]
    public async Task Missing_declarations_are_a_distinct_context()
    {
        JsonElement request = Request(("system", "Rules"), ("user", "Hello"));

        PrefixTree declaredFirstTree = new();
        SessionFlow declaredFirst = new(declaredFirstTree, new ServiceSettings());
        ClassifyOutcome declared = declaredFirst.Classify(request, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome omitted = declaredFirst.Classify(request, RequestKind.Conversation, SessionContext.Empty, Start);

        await Assert.That(omitted.SessionId).IsNotEqualTo(declared.SessionId);

        PrefixTree omittedFirstTree = new();
        SessionFlow omittedFirst = new(omittedFirstTree, new ServiceSettings());
        ClassifyOutcome noDeclarations = omittedFirst.Classify(request, RequestKind.Conversation, SessionContext.Empty, Start);
        ClassifyOutcome declaredLater = omittedFirst.Classify(request, RequestKind.Conversation, Declared, Start);

        await Assert.That(declaredLater.SessionId).IsNotEqualTo(noDeclarations.SessionId);

        PrefixTree bothOmittedTree = new();
        SessionFlow bothOmitted = new(bothOmittedTree, new ServiceSettings());
        ClassifyOutcome firstOmitted = bothOmitted.Classify(request, RequestKind.Conversation, SessionContext.Empty, Start);
        ClassifyOutcome secondOmitted = bothOmitted.Classify(request, RequestKind.Conversation, SessionContext.Empty, Start);

        await Assert.That(secondOmitted.SessionId).IsEqualTo(firstOmitted.SessionId);
        await Assert.That(secondOmitted.Forked).IsFalse();

        PrefixTree agentOmittedTree = new();
        SessionFlow agentOmitted = new(agentOmittedTree, new ServiceSettings());
        ClassifyOutcome withAgent = agentOmitted.Classify(request, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome withoutAgent = agentOmitted.Classify(
            request,
            RequestKind.Conversation,
            new SessionContext("opencode", null),
            Start);

        await Assert.That(withoutAgent.SessionId).IsNotEqualTo(withAgent.SessionId);
    }

    [Test]
    public async Task A_conversation_without_messages_mints_without_registering()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());

        ClassifyOutcome decision = flow.Classify(Parse("{}"), RequestKind.Conversation, Declared, Start);

        await Assert.That(decision.Kind).IsEqualTo(RequestKind.Conversation);
        await Assert.That(decision.Forked).IsTrue();
        await Assert.That(tree.List().Count).IsEqualTo(0);
    }

    [Test]
    public async Task Hashes_and_json_calls_follow_the_same_continuation_rules()
    {
        JsonElement request = Request(("system", "Rules"), ("user", "Hello"), ("assistant", "Hi"));
        DateTimeOffset later = Start.AddSeconds(30);

        PrefixTree jsonTree = new();
        SessionFlow jsonFlow = new(jsonTree, new ServiceSettings());
        ClassifyOutcome fromJson = jsonFlow.Classify(request, RequestKind.Conversation, Declared, Start);

        PrefixTree hashTree = new();
        SessionFlow hashFlow = new(hashTree, new ServiceSettings());
        ClassifyOutcome fromHashes = hashFlow.Classify(
            Hashes(request),
            RequestKind.Conversation,
            Declared,
            Start,
            systemPromptHash: CanonicalMessage.HashHistoryMessage(request.GetProperty("messages")[0]),
            startingUserHash: CanonicalMessage.HashHistoryMessage(request.GetProperty("messages")[1]));

        await Assert.That(fromHashes.Forked).IsTrue();
        await Assert.That(hashTree.List()[0].HistoryHash).IsEqualTo(jsonTree.List()[0].HistoryHash);

        ClassifyOutcome withoutRoleHashes = hashFlow.Classify(
            Hashes(request),
            RequestKind.Conversation,
            Declared,
            Start.AddSeconds(10));

        await Assert.That(withoutRoleHashes.SessionId).IsEqualTo(fromHashes.SessionId);
        await Assert.That(withoutRoleHashes.Forked).IsFalse();

        JsonElement nextRequest = Request(("system", "Rules"), ("user", "Hello"), ("assistant", "Hi"), ("user", "Again"));
        ClassifyOutcome fromJsonNext = jsonFlow.Classify(nextRequest, RequestKind.Conversation, Declared, later);

        ClassifyOutcome fromHashesNext = hashFlow.Classify(
            Hashes(nextRequest),
            RequestKind.Conversation,
            Declared,
            later,
            systemPromptHash: CanonicalMessage.HashHistoryMessage(nextRequest.GetProperty("messages")[0]),
            startingUserHash: CanonicalMessage.HashHistoryMessage(nextRequest.GetProperty("messages")[1]));

        await Assert.That(fromHashesNext.SessionId).IsEqualTo(fromHashes.SessionId);
        await Assert.That(fromHashesNext.Forked).IsFalse();
        await Assert.That(fromJsonNext.SessionId).IsEqualTo(fromJson.SessionId);
        await Assert.That(fromJsonNext.Forked).IsFalse();
        await Assert.That(hashTree.List()[1].HistoryHash).IsEqualTo(jsonTree.List()[1].HistoryHash);
        await Assert.That(hashTree.List().Count).IsEqualTo(2);
    }

    [Test]
    public async Task Divergence_prefix_matching_is_segment_wise_not_string_prefix()
    {
        // With variable-length hashes, "ab" string-starts-with "a" but is not
        // the same first message. The more recent unrelated session must not
        // win the divergence match over the session that truly shares the
        // incoming prefix ["a", ...].
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());

        ClassifyOutcome legit = flow.Classify(
            ["a", "b", "c"], RequestKind.Conversation, Declared, Start, systemPromptHash: "sys");
        ClassifyOutcome unrelated = flow.Classify(
            ["ab", "x"], RequestKind.Conversation, Declared, Start.AddMinutes(1), systemPromptHash: "sys");
        ClassifyOutcome diverged = flow.Classify(
            ["a", "z", "z2"], RequestKind.Conversation, Declared, Start.AddMinutes(2), systemPromptHash: "sys");

        await Assert.That(unrelated.SessionId).IsNotEqualTo(legit.SessionId);
        await Assert.That(diverged.SessionId).IsEqualTo(legit.SessionId);
        await Assert.That(diverged.Forked).IsFalse();
    }

    [Test]
    public async Task Removed_session_is_not_kept_alive_by_another_sessions_identical_chain()
    {
        // The second session owns a chain ending at the same terminal as the
        // first, so the terminal's OwningSessionId still names the first.
        // Removing the first from the tree must not let the second's chain
        // keep the first's retained state matching or continuing.
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());
        ClassifyOutcome first = flow.Classify(
            ["a", "b"], RequestKind.Conversation, Declared, Start);
        ClassifyOutcome second = flow.Classify(
            ["a", "b"], RequestKind.Conversation, new SessionContext("kilo", "main"), Start.AddMinutes(1));
        await Assert.That(second.SessionId).IsNotEqualTo(first.SessionId);

        tree.Delete(first.SessionId);

        ClassifyOutcome repeatedSecond = flow.Classify(
            ["a", "b"], RequestKind.Conversation, new SessionContext("kilo", "main"), Start.AddMinutes(2));
        await Assert.That(repeatedSecond.SessionId).IsEqualTo(second.SessionId);
        await Assert.That(repeatedSecond.Forked).IsFalse();

        ClassifyOutcome repeatedFirst = flow.Classify(
            ["a", "b"], RequestKind.Conversation, Declared, Start.AddMinutes(3));
        await Assert.That(repeatedFirst.SessionId).IsNotEqualTo(first.SessionId);
        await Assert.That(repeatedFirst.SessionId).IsNotEqualTo(second.SessionId);
        await Assert.That(repeatedFirst.Forked).IsTrue();
        await Assert.That(flow.TryGetMetadata(first.SessionId, out _)).IsFalse();

        FieldInfo? field = typeof(SessionFlow).GetField(
            "_sessions", BindingFlags.NonPublic | BindingFlags.Instance);
        IList retained = (IList)field!.GetValue(flow)!;
        await Assert.That(retained.Count).IsEqualTo(2);
    }

    [Test]
    public async Task Removed_session_does_not_continue_a_divergence_on_another_sessions_chain()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());
        ClassifyOutcome first = flow.Classify(
            ["a", "b", "c"], RequestKind.Conversation, Declared, Start, systemPromptHash: "sys");
        ClassifyOutcome second = flow.Classify(
            ["a", "b", "c"], RequestKind.Conversation, new SessionContext("kilo", "main"), Start.AddMinutes(1), systemPromptHash: "sys");
        await Assert.That(second.SessionId).IsNotEqualTo(first.SessionId);

        tree.Delete(first.SessionId);

        ClassifyOutcome diverged = flow.Classify(
            ["a", "z"], RequestKind.Conversation, Declared, Start.AddMinutes(2), systemPromptHash: "sys");

        await Assert.That(diverged.SessionId).IsNotEqualTo(first.SessionId);
        await Assert.That(diverged.SessionId).IsNotEqualTo(second.SessionId);
        await Assert.That(diverged.Forked).IsTrue();
    }

    [Test]
    public async Task Ineligible_full_length_chain_does_not_mask_an_eligible_divergence()
    {
        (SessionContext Context, string SystemPromptHash)[] ineligibleDeclarations =
        [
            (new SessionContext("kilo", "main"), "sys"),
            (Declared, "other"),
        ];

        foreach ((SessionContext context, string systemPromptHash) in ineligibleDeclarations)
        {
            PrefixTree tree = new();
            SessionFlow flow = new(tree, new ServiceSettings());
            ClassifyOutcome eligible = flow.Classify(
                ["a", "b", "e1"], RequestKind.Conversation, Declared, Start, systemPromptHash: "sys");
            ClassifyOutcome ineligible = flow.Classify(
                ["a", "b", "c", "new"], RequestKind.Conversation, context, Start.AddMinutes(1), systemPromptHash: systemPromptHash);

            await Assert.That(ineligible.SessionId).IsNotEqualTo(eligible.SessionId);

            ClassifyOutcome diverged = flow.Classify(
                ["a", "b", "c", "new"], RequestKind.Conversation, Declared, Start.AddMinutes(2), systemPromptHash: "sys");

            await Assert.That(diverged.SessionId).IsEqualTo(eligible.SessionId);
            await Assert.That(diverged.Forked).IsFalse();
        }
    }

    [Test]
    public async Task Stale_longer_prefix_does_not_mask_a_fresh_divergence()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());
        ClassifyOutcome stale = flow.Classify(
            ["a", "b", "c", "s1"], RequestKind.Conversation, Declared, Start, systemPromptHash: "sys");

        // At 31 minutes the first session falls outside the default unwind
        // window. The flow mints a new session for this request.
        ClassifyOutcome fresh = flow.Classify(
            ["a", "b", "f1"], RequestKind.Conversation, Declared, Start.AddMinutes(31), systemPromptHash: "sys");
        await Assert.That(fresh.SessionId).IsNotEqualTo(stale.SessionId);

        ClassifyOutcome diverged = flow.Classify(
            ["a", "b", "c", "new"], RequestKind.Conversation, Declared, Start.AddMinutes(32), systemPromptHash: "sys");

        await Assert.That(diverged.SessionId).IsEqualTo(fresh.SessionId);
        await Assert.That(diverged.Forked).IsFalse();
    }

    [Test]
    public async Task Evicted_sessions_are_pruned_from_retained_state()
    {
        PrefixTree tree = new(nodeCap: 3);
        SessionFlow flow = new(tree, new ServiceSettings());
        ClassifyOutcome first = flow.Classify(
            ["s0", "u0"], RequestKind.Conversation, Declared, Start);

        for (int index = 1; index < 5; index++)
        {
            flow.Classify(
                [$"s{index}", $"u{index}"],
                RequestKind.Conversation,
                Declared,
                Start.AddMinutes(index));
        }

        await Assert.That(tree.List().Count).IsEqualTo(1);
        await Assert.That(flow.TryGetMetadata(first.SessionId, out _)).IsFalse();

        FieldInfo? field = typeof(SessionFlow).GetField(
            "_sessions", BindingFlags.NonPublic | BindingFlags.Instance);
        IList retained = (IList)field!.GetValue(flow)!;
        await Assert.That(retained.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Retained_session_records_are_capped_even_when_a_chain_adds_no_nodes()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());
        ClassifyOutcome first = flow.Classify(
            ["a", "b"], RequestKind.Conversation, new SessionContext("opencode", "agent0"), Start);
        ClassifyOutcome last = first;
        for (int index = 1; index <= SessionFlow.MaxRetainedSessions + 2; index++)
        {
            last = flow.Classify(
                ["a", "b"],
                RequestKind.Conversation,
                new SessionContext("opencode", $"agent{index}"),
                Start.AddMinutes(index));
        }

        FieldInfo? field = typeof(SessionFlow).GetField(
            "_sessions", BindingFlags.NonPublic | BindingFlags.Instance);
        IList retained = (IList)field!.GetValue(flow)!;
        await Assert.That(retained.Count).IsEqualTo(SessionFlow.MaxRetainedSessions);
        await Assert.That(tree.Contains(first.SessionId)).IsFalse();
        await Assert.That(flow.TryGetMetadata(last.SessionId, out _)).IsTrue();
    }

    [Test]
    public async Task Retained_chains_per_session_are_capped()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());
        ClassifyOutcome session = flow.Classify(
            ["a", "x0"], RequestKind.Conversation, Declared, Start);
        for (int index = 1; index <= SessionFlow.MaxRetainedChainsPerSession + 2; index++)
        {
            ClassifyOutcome diverged = flow.Classify(
                ["a", $"x{index}"], RequestKind.Conversation, Declared, Start);
            await Assert.That(diverged.SessionId).IsEqualTo(session.SessionId);
        }

        FieldInfo? field = typeof(SessionFlow).GetField(
            "_sessions", BindingFlags.NonPublic | BindingFlags.Instance);
        IList retained = (IList)field!.GetValue(flow)!;
        object state = retained[0]!;
        IList chains = (IList)state.GetType()
            .GetProperty("Chains", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(state)!;
        await Assert.That(chains.Count).IsEqualTo(SessionFlow.MaxRetainedChainsPerSession);
        await Assert.That(tree.List().Count).IsEqualTo(SessionFlow.MaxRetainedChainsPerSession);
        await Assert.That(flow.TryGetMetadata(session.SessionId, out SessionMetadata? metadata)).IsTrue();
        await Assert.That(metadata!.ChainHashes.Count).IsEqualTo(SessionFlow.MaxRetainedChainsPerSession);
        await Assert.That(metadata.MessageCount).IsEqualTo(SessionFlow.MaxRetainedChainsPerSession * 2);

        // Replaying the first history, which fell out of retention, registers
        // it again under the same identifier and retires the then-oldest
        // retained chain, so the tree never grows beyond the cap.
        ClassifyOutcome replayed = flow.Classify(
            ["a", "x0"], RequestKind.Conversation, Declared, Start);
        await Assert.That(replayed.SessionId).IsEqualTo(session.SessionId);
        await Assert.That(tree.List().Count).IsEqualTo(SessionFlow.MaxRetainedChainsPerSession);
        await Assert.That(flow.TryGetMetadata(session.SessionId, out SessionMetadata? replayedMetadata)).IsTrue();
        await Assert.That(replayedMetadata!.ChainHashes.Count).IsEqualTo(SessionFlow.MaxRetainedChainsPerSession);
        await Assert.That(replayedMetadata.MessageCount).IsEqualTo(SessionFlow.MaxRetainedChainsPerSession * 2);
    }

    [Test]
    public async Task Replaying_an_accepted_unwind_and_the_original_keeps_the_session()
    {
        PrefixTree tree = new();
        SessionFlow flow = new(tree, new ServiceSettings());
        JsonElement original = Request(("system", "Rules"), ("user", "Hello"), ("assistant", "Hi"));
        JsonElement unwound = Request(("system", "Rules"), ("user", "Edited"));

        ClassifyOutcome first = flow.Classify(original, RequestKind.Conversation, Declared, Start);
        ClassifyOutcome accepted = flow.Classify(unwound, RequestKind.Conversation, Declared, Start.AddSeconds(30));
        ClassifyOutcome replayedUnwind = flow.Classify(unwound, RequestKind.Conversation, Declared, Start.AddSeconds(60));
        ClassifyOutcome replayedOriginal = flow.Classify(original, RequestKind.Conversation, Declared, Start.AddSeconds(90));

        await Assert.That(accepted.SessionId).IsEqualTo(first.SessionId);
        await Assert.That(replayedUnwind.SessionId).IsEqualTo(first.SessionId);
        await Assert.That(replayedOriginal.SessionId).IsEqualTo(first.SessionId);
        await Assert.That(tree.List().Count).IsEqualTo(2);
    }

    private static JsonElement Request(params (string Role, string Content)[] messages)
    {
        string json = JsonSerializer.Serialize(new
        {
            messages = messages.Select(message => new { role = message.Role, content = message.Content }).ToArray(),
        });
        return Parse(json);
    }

    private static JsonElement Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static string[] Hashes(JsonElement request) =>
        request.GetProperty("messages").EnumerateArray().Select(CanonicalMessage.HashHistoryMessage).ToArray();
}
