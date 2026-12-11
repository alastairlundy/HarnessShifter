using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.SessionIdManager.Tests.Sessions;

/// <summary>
/// The tree keeps whole chains under a node cap. These tests cover shared
/// prefixes, multiple chains per session, oldest-first eviction, deletion, and
/// the activity timestamp the decision call records.
/// </summary>
public class PrefixTreeTests
{
    [Test]
    public async Task Registered_node_carries_hash_owner_and_decision_time()
    {
        DateTimeOffset decisionTime = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        PrefixTree tree = new();

        PrefixTreeNode terminal = tree.Register(["system", "user"], "ses_1", decisionTime);

        await Assert.That(terminal.MessageHash).IsEqualTo("user");
        await Assert.That(terminal.OwningSessionId).IsEqualTo("ses_1");
        await Assert.That(terminal.LastActivityUtc).IsEqualTo(decisionTime);
        await Assert.That(tree.NodeCount).IsEqualTo(2);
        await Assert.That(tree.NodeCap).IsEqualTo(ServiceSettings.DefaultNodeCap);
    }

    [Test]
    public async Task Chains_share_prefixes_and_diverge_where_histories_differ()
    {
        PrefixTree tree = new();
        tree.Register(["system", "user-a", "reply-a"], "ses_1");
        tree.Register(["system", "user-b", "reply-b"], "ses_2");

        PrefixTreeNode? shared = tree.FindLongestPrefix(["system"], out int sharedCount);
        PrefixTreeNode? firstBranch = tree.FindLongestPrefix(["system", "user-a"], out _);
        PrefixTreeNode? secondBranch = tree.FindLongestPrefix(["system", "user-b"], out _);

        await Assert.That(sharedCount).IsEqualTo(1);
        await Assert.That(shared).IsNotNull();
        await Assert.That(ReferenceEquals(firstBranch, secondBranch)).IsFalse();
        await Assert.That(shared!.Children.ContainsKey("user-a")).IsTrue();
        await Assert.That(shared.Children.ContainsKey("USER-A")).IsFalse();
        await Assert.That(tree.NodeCount).IsEqualTo(5);
    }

    [Test]
    public async Task A_session_may_own_multiple_chains()
    {
        PrefixTree tree = new();
        tree.Register(["a", "b"], "ses_1");
        tree.Register(["c", "d"], "ses_1");

        IReadOnlyList<PrefixTree.ChainEntry> entries = tree.List();

        await Assert.That(entries.Count).IsEqualTo(2);
        await Assert.That(entries.All(entry => string.Equals(entry.SessionId, "ses_1", StringComparison.Ordinal))).IsTrue();
        await Assert.That(entries[0].HistoryHash).IsEqualTo("b");
        await Assert.That(entries[1].HistoryHash).IsEqualTo("d");
        await Assert.That(tree.Contains("ses_1")).IsTrue();
    }

    [Test]
    public async Task Deletion_removes_every_chain_owned_by_a_session()
    {
        PrefixTree tree = new();
        tree.Register(["a", "b", "c"], "ses_1");
        tree.Register(["a", "b", "d"], "ses_1");
        tree.Register(["a", "e"], "ses_2");

        bool removed = tree.Delete("ses_1");

        await Assert.That(removed).IsTrue();
        await Assert.That(tree.Contains("ses_1")).IsFalse();
        await Assert.That(tree.List().Count).IsEqualTo(1);
        await Assert.That(tree.FindChain(["a", "b", "c"])).IsNull();
        await Assert.That(tree.FindChain(["a", "b", "d"])).IsNull();
        await Assert.That(tree.FindChain(["a", "e"])).IsNotNull();
        await Assert.That(tree.NodeCount).IsEqualTo(2);
        await Assert.That(tree.Delete("ses_1")).IsFalse();

        await Assert.That(tree.Delete("ses_2")).IsTrue();
        await Assert.That(tree.NodeCount).IsEqualTo(0);
        await Assert.That(tree.List().Count).IsEqualTo(0);
    }

    [Test]
    public async Task Deleting_a_session_keeps_nodes_shared_with_another_session()
    {
        PrefixTree tree = new();
        tree.Register(["a", "b", "c"], "ses_1");
        tree.Register(["a", "b", "d"], "ses_2");

        tree.Delete("ses_1");

        await Assert.That(tree.FindChain(["a", "b", "d"])).IsNotNull();
        await Assert.That(tree.FindChain(["a", "b", "c"])).IsNull();
        await Assert.That(tree.NodeCount).IsEqualTo(3);
    }

    [Test]
    public async Task Session_scoped_chain_lookup_requires_ownership_of_the_full_history()
    {
        PrefixTree tree = new();
        tree.Register(["a", "b"], "ses_1");
        tree.Register(["a", "b"], "ses_2");
        tree.Register(["a", "b", "c"], "ses_1");

        // ses_2 owns the chain ending at the shared terminal even though
        // ses_1 created its node; ses_2 does not own ses_1's longer chain.
        await Assert.That(tree.FindChain(["a", "b"], "ses_2")).IsNotNull();
        await Assert.That(tree.FindChain(["a", "b"], "ses_1")).IsNotNull();
        await Assert.That(tree.FindChain(["a", "b"], "ses_2")!.OwningSessionId).IsEqualTo("ses_1");
        await Assert.That(tree.FindChain(["a", "b", "c"], "ses_2")).IsNull();

        tree.Delete("ses_1");

        await Assert.That(tree.FindChain(["a", "b"], "ses_1")).IsNull();
        await Assert.That(tree.FindChain(["a", "b"], "ses_2")).IsNotNull();
    }

    [Test]
    public async Task Longest_prefix_walk_reports_how_many_hashes_matched()
    {
        PrefixTree tree = new();
        tree.Register(["a", "b", "c"], "ses_1");

        PrefixTreeNode? partial = tree.FindLongestPrefix(["a", "b", "missing"], out int partialCount);
        PrefixTreeNode? none = tree.FindLongestPrefix(["missing"], out int noneCount);
        PrefixTreeNode? full = tree.FindLongestPrefix(["a", "b", "c"], out int fullCount);

        await Assert.That(partialCount).IsEqualTo(2);
        await Assert.That(partial!.MessageHash).IsEqualTo("b");
        await Assert.That(none).IsNull();
        await Assert.That(noneCount).IsEqualTo(0);
        await Assert.That(fullCount).IsEqualTo(3);
        await Assert.That(full).IsNotNull();
        await Assert.That(tree.FindChain(["a", "b"])).IsNull();
    }

    [Test]
    public async Task Eviction_removes_whole_oldest_chains_first()
    {
        PrefixTree tree = new(nodeCap: 4);
        tree.Register(["a1", "a2"], "ses_a");
        tree.Register(["b1", "b2"], "ses_b");
        tree.Register(["c1", "c2"], "ses_c");

        await Assert.That(tree.NodeCount).IsEqualTo(4);
        await Assert.That(tree.FindChain(["a1", "a2"])).IsNull();
        await Assert.That(tree.FindChain(["b1", "b2"])).IsNotNull();
        await Assert.That(tree.FindChain(["c1", "c2"])).IsNotNull();
        await Assert.That(tree.List().Count).IsEqualTo(2);

        tree.Register(["d1"], "ses_d");

        await Assert.That(tree.FindChain(["b1", "b2"])).IsNull();
        await Assert.That(tree.FindChain(["c1", "c2"])).IsNotNull();
        await Assert.That(tree.FindChain(["d1"])).IsNotNull();
        await Assert.That(tree.NodeCount).IsEqualTo(3);
    }

    [Test]
    public async Task Eviction_never_leaves_a_half_registered_chain()
    {
        PrefixTree tree = new(nodeCap: 3);
        tree.Register(["a", "b"], "ses_1");
        tree.Register(["a", "c"], "ses_2");

        tree.Register(["z"], "ses_3");

        await Assert.That(tree.NodeCount).IsEqualTo(1);
        await Assert.That(tree.List().Count).IsEqualTo(1);
        await Assert.That(tree.FindChain(["a", "b"])).IsNull();
        await Assert.That(tree.FindChain(["a", "c"])).IsNull();
        await Assert.That(tree.FindChain(["z"])).IsNotNull();
    }

    [Test]
    public async Task Deletion_clears_the_eviction_queue()
    {
        PrefixTree tree = new(nodeCap: 4);
        tree.Register(["a1", "a2"], "ses_a");
        tree.Register(["b1", "b2"], "ses_b");
        tree.Delete("ses_a");
        tree.Register(["c1", "c2"], "ses_c");

        await Assert.That(tree.NodeCount).IsEqualTo(4);
        await Assert.That(tree.FindChain(["b1", "b2"])).IsNotNull();

        tree.Register(["d1"], "ses_d");

        await Assert.That(tree.FindChain(["b1", "b2"])).IsNull();
        await Assert.That(tree.FindChain(["c1", "c2"])).IsNotNull();
        await Assert.That(tree.FindChain(["d1"])).IsNotNull();
    }

    [Test]
    public async Task Eviction_depends_on_capacity_and_not_on_time()
    {
        PrefixTree tree = new(nodeCap: 2);
        DateTimeOffset longAgo = DateTimeOffset.UtcNow.AddDays(-30);
        tree.Register(["a"], "ses_a", longAgo);
        tree.Register(["b"], "ses_b", DateTimeOffset.UtcNow);

        await Assert.That(tree.FindChain(["a"])).IsNotNull();
        await Assert.That(tree.FindChain(["b"])).IsNotNull();
    }

    [Test]
    public async Task Decision_time_updates_node_and_session_timestamps()
    {
        DateTimeOffset first = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset second = first.AddMinutes(10);
        DateTimeOffset third = second.AddMinutes(5);
        PrefixTree tree = new();
        PrefixTreeNode terminal = tree.Register(["a", "b"], "ses_1", first);
        tree.Register(["a", "c"], "ses_1", first);

        tree.RecordActivity(terminal, second);
        await Assert.That(terminal.LastActivityUtc).IsEqualTo(second);

        tree.RecordActivity("ses_1", third);
        await Assert.That(tree.FindChain(["a", "b"])!.LastActivityUtc).IsEqualTo(third);
        await Assert.That(tree.FindChain(["a", "c"])!.LastActivityUtc).IsEqualTo(third);

        tree.RecordActivity("ses_missing", third);
        await Assert.That(tree.List().Count).IsEqualTo(2);
    }

    [Test]
    public async Task Node_cap_is_a_constructor_parameter()
    {
        PrefixTree tree = new(nodeCap: 2);
        tree.Register(["a", "b"], "ses_1");

        await Assert.That(tree.NodeCap).IsEqualTo(2);
        await Assert.That(tree.NodeCount).IsEqualTo(2);

        tree.Register(["c"], "ses_2");

        await Assert.That(tree.NodeCount).IsEqualTo(1);
        await Assert.That(tree.FindChain(["c"])).IsNotNull();
    }

    [Test]
    public async Task A_chain_longer_than_the_cap_is_registered_after_other_chains_are_evicted()
    {
        PrefixTree tree = new(nodeCap: 1);
        tree.Register(["a"], "ses_a");

        tree.Register(["b", "c", "d"], "ses_b");

        await Assert.That(tree.FindChain(["a"])).IsNull();
        await Assert.That(tree.FindChain(["b", "c", "d"])).IsNotNull();
        await Assert.That(tree.NodeCount).IsEqualTo(3);
    }

    [Test]
    public async Task Invalid_inputs_are_rejected()
    {
        await Assert.That(() => new PrefixTree(0)).Throws<ArgumentOutOfRangeException>();

        PrefixTree tree = new();
        await Assert.That(() => tree.Register([], "ses_1")).Throws<ArgumentException>();
        await Assert.That(() => tree.Register(["a"], string.Empty)).Throws<ArgumentException>();
        await Assert.That(() => tree.Register(["a", string.Empty], "ses_1")).Throws<ArgumentException>();
    }
}
