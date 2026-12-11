namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>
/// Mutable prefix tree that groups conversation requests by their observed
/// message-history hashes. Chains share their early nodes, and a session
/// identifier may own several chains. Eviction works by whole root child in
/// registration order. This type holds no lock; callers lock around a complete
/// operation.
/// </summary>
public sealed class PrefixTree
{
    private readonly int _nodeCap;
    private readonly EvidenceLog? _log;
    private readonly PrefixTreeNode _root = new(string.Empty, string.Empty, DateTimeOffset.MinValue);
    private Dictionary<string, PrefixTreeNode> RootChildren => _root.ChildNodes;
    private readonly LinkedList<PrefixTreeNode> _evictionQueue = new();
    private readonly Dictionary<PrefixTreeNode, LinkedListNode<PrefixTreeNode>> _queueNodes =
        new(ReferenceEqualityComparer.Instance);
    private readonly List<Chain> _chains = [];
    private readonly Dictionary<string, List<Chain>> _chainsBySession = new(StringComparer.Ordinal);
    private readonly Dictionary<PrefixTreeNode, List<Chain>> _chainsByRootChild =
        new(ReferenceEqualityComparer.Instance);
    private int _nodeCount;

    /// <summary>
    /// Creates a tree with an optional node cap, excluding the root sentinel.
    /// An evidence log adds eviction entries; without one the tree emits nothing.
    /// </summary>
    public PrefixTree(int nodeCap = ServiceSettings.DefaultNodeCap, EvidenceLog? log = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(nodeCap, 1);
        _nodeCap = nodeCap;
        _log = log;
    }

    /// <summary>The configured node cap, excluding the root sentinel.</summary>
    public int NodeCap => _nodeCap;

    /// <summary>The number of registered nodes, excluding the root sentinel.</summary>
    public int NodeCount => _nodeCount;

    /// <summary>
    /// One registered chain. <paramref name="HistoryHash"/> holds the hash of
    /// the chain's last message.
    /// </summary>
    /// <param name="SessionId">Session identifier owning the chain.</param>
    /// <param name="HistoryHash">Hash of the chain's last message.</param>
    public readonly record struct ChainEntry(string SessionId, string HistoryHash);

    /// <summary>
    /// Registers a chain of message hashes under a session identifier and
    /// returns its last node. Nodes shared with earlier chains are reused.
    /// Eviction runs before the chain is added when the cap would be exceeded.
    /// A chain is never half registered.
    /// </summary>
    public PrefixTreeNode Register(
        IReadOnlyList<string> messageHashes,
        string sessionId,
        DateTimeOffset? timestamp = null)
    {
        ArgumentNullException.ThrowIfNull(messageHashes);
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        if (messageHashes.Count == 0)
        {
            throw new ArgumentException("A chain needs at least one message hash.", nameof(messageHashes));
        }

        foreach (string hash in messageHashes)
        {
            if (string.IsNullOrEmpty(hash))
            {
                throw new ArgumentException("A message hash cannot be empty.", nameof(messageHashes));
            }
        }

        DateTimeOffset activity = timestamp ?? DateTimeOffset.UtcNow;
        WalkResult walk = Walk(messageHashes);
        while (true)
        {
            int capPressure = _nodeCount + walk.MissingNodes - _nodeCap;
            if (capPressure <= 0 || _evictionQueue.Count == 0)
            {
                return RegisterWalk(walk, messageHashes, sessionId, activity);
            }

            PrefixTreeNode evicted = EvictOldestRootChild(capPressure, activity);
            if (walk.Prefix.Count > 0 && ReferenceEquals(evicted, walk.Prefix[0]))
            {
                // The walk's root child is detached now. Recompute it before
                // RegisterWalk can touch those nodes. Evicting any other root
                // group leaves this walk's nodes attached, so it stays valid.
                walk = Walk(messageHashes);
            }
        }
    }

    /// <summary>
    /// Walks the longest registered prefix of <paramref name="messageHashes"/>
    /// from the root and returns its last node, or null when no first hash
    /// matches.
    /// </summary>
    public PrefixTreeNode? FindLongestPrefix(IReadOnlyList<string> messageHashes) =>
        FindLongestPrefix(messageHashes, out _);

    /// <summary>
    /// Walks the longest registered prefix and also reports how many hashes
    /// matched. The root sentinel is not counted.
    /// </summary>
    public PrefixTreeNode? FindLongestPrefix(IReadOnlyList<string> messageHashes, out int matchedCount)
    {
        ArgumentNullException.ThrowIfNull(messageHashes);
        matchedCount = 0;
        PrefixTreeNode? matched = null;
        Dictionary<string, PrefixTreeNode> children = RootChildren;

        foreach (string hash in messageHashes)
        {
            if (!children.TryGetValue(hash, out PrefixTreeNode? child))
            {
                break;
            }

            matched = child;
            matchedCount++;
            children = child.ChildNodes;
        }

        return matched;
    }

    /// <summary>
    /// Returns the last node when the hashes match a whole registered chain,
    /// or null when they end in the middle of one.
    /// </summary>
    public PrefixTreeNode? FindChain(IReadOnlyList<string> messageHashes)
    {
        ArgumentNullException.ThrowIfNull(messageHashes);
        PrefixTreeNode? node = FindLongestPrefix(messageHashes, out int matchedCount);
        return matchedCount == messageHashes.Count && node is { TerminalCount: > 0 } ? node : null;
    }

    /// <summary>
    /// Returns the last node when <paramref name="sessionId"/> owns a registered
    /// chain whose full history equals <paramref name="messageHashes"/>, or null
    /// otherwise. Several sessions may own chains ending at the same node, so
    /// the terminal's <see cref="PrefixTreeNode.OwningSessionId"/> (the first
    /// registrant) cannot answer this; the session's own chains are checked.
    /// </summary>
    public PrefixTreeNode? FindChain(IReadOnlyList<string> messageHashes, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(messageHashes);
        ArgumentException.ThrowIfNullOrEmpty(sessionId);

        // Walk the hash path once to its terminal. In a trie the node reached
        // by a given hash sequence is unique, so any chain ending there has
        // exactly these hashes; ownership is then a reference check against
        // the session's chains instead of a full hash comparison per chain.
        PrefixTreeNode? terminal = null;
        Dictionary<string, PrefixTreeNode> children = RootChildren;
        int matchedCount = 0;
        foreach (string hash in messageHashes)
        {
            if (hash is null || !children.TryGetValue(hash, out PrefixTreeNode? child))
            {
                break;
            }

            terminal = child;
            matchedCount++;
            children = child.ChildNodes;
        }

        if (matchedCount != messageHashes.Count
            || terminal is not { TerminalCount: > 0 }
            || !_chainsBySession.TryGetValue(sessionId, out List<Chain>? chains))
        {
            return null;
        }

        foreach (Chain chain in chains)
        {
            if (ReferenceEquals(chain.Terminal, terminal))
            {
                return terminal;
            }
        }

        return null;
    }

    /// <summary>
    /// Removes one registered chain owned by <paramref name="sessionId"/> whose
    /// full history equals <paramref name="messageHashes"/>. Nodes still used
    /// by another chain stay in the tree. Returns true when a chain was removed.
    /// </summary>
    internal bool RemoveChain(IReadOnlyList<string> messageHashes, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(messageHashes);
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        PrefixTreeNode? terminal = FindChain(messageHashes, sessionId);
        if (terminal is null
            || !_chainsBySession.TryGetValue(sessionId, out List<Chain>? chains))
        {
            return false;
        }

        Chain? match = null;
        foreach (Chain chain in chains)
        {
            if (ReferenceEquals(chain.Terminal, terminal))
            {
                match = chain;
                break;
            }
        }

        if (match is null)
        {
            return false;
        }

        RemoveChain(match);
        return true;
    }

    /// <summary>
    /// Removes every chain owned by <paramref name="sessionId"/> and returns
    /// true when at least one chain was removed. Nodes still used by another
    /// chain stay in the tree.
    /// </summary>
    public bool Delete(string sessionId)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        if (!_chainsBySession.TryGetValue(sessionId, out List<Chain>? chains))
        {
            return false;
        }

        foreach (Chain chain in chains.ToArray())
        {
            RemoveChain(chain);
        }

        return true;
    }

    /// <summary>Reports whether a session identifier owns at least one chain.</summary>
    public bool Contains(string sessionId)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        return _chainsBySession.ContainsKey(sessionId);
    }

    /// <summary>Lists one entry per registered chain in registration order.</summary>
    public IReadOnlyList<ChainEntry> List()
    {
        List<ChainEntry> entries = new List<ChainEntry>(_chains.Count);
        foreach (Chain chain in _chains)
        {
            entries.Add(new ChainEntry(chain.SessionId, chain.Terminal.MessageHash));
        }

        return entries;
    }

    /// <summary>Records decision time on one node.</summary>
    public void RecordActivity(PrefixTreeNode node, DateTimeOffset? timestamp = null)
    {
        ArgumentNullException.ThrowIfNull(node);
        node.LastActivityUtc = timestamp ?? DateTimeOffset.UtcNow;
    }

    /// <summary>Records decision time on the last node of every chain a session owns.</summary>
    public void RecordActivity(string sessionId, DateTimeOffset? timestamp = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        if (!_chainsBySession.TryGetValue(sessionId, out List<Chain>? chains))
        {
            return;
        }

        DateTimeOffset activity = timestamp ?? DateTimeOffset.UtcNow;
        foreach (Chain chain in chains)
        {
            chain.Terminal.LastActivityUtc = activity;
        }
    }

    private WalkResult Walk(IReadOnlyList<string> messageHashes)
    {
        List<PrefixTreeNode> prefix = new List<PrefixTreeNode>(messageHashes.Count);
        Dictionary<string, PrefixTreeNode> children = RootChildren;
        int missing = 0;

        foreach (string hash in messageHashes)
        {
            if (!children.TryGetValue(hash, out PrefixTreeNode? child))
            {
                missing = messageHashes.Count - prefix.Count;
                break;
            }

            prefix.Add(child);
            children = child.ChildNodes;
        }

        return new WalkResult(prefix, missing);
    }

    private PrefixTreeNode RegisterWalk(
        WalkResult walk,
        IReadOnlyList<string> messageHashes,
        string sessionId,
        DateTimeOffset activity)
    {
        List<PrefixTreeNode> nodes = new List<PrefixTreeNode>(messageHashes.Count);
        Dictionary<string, PrefixTreeNode> children = RootChildren;
        int index = 0;

        foreach (PrefixTreeNode existing in walk.Prefix)
        {
            existing.UseCount++;
            nodes.Add(existing);
            children = existing.ChildNodes;
            index++;
        }

        for (; index < messageHashes.Count; index++)
        {
            string hash = messageHashes[index];
            PrefixTreeNode node = new PrefixTreeNode(hash, sessionId, activity) { UseCount = 1 };
            children.Add(hash, node);
            nodes.Add(node);
            _nodeCount++;
            children = node.ChildNodes;
        }

        nodes[^1].LastActivityUtc = activity;
        nodes[^1].TerminalCount++;
        List<Chain> rootChains = RegisterRootChild(nodes[0]);
        Chain chain = new Chain(sessionId, nodes[^1], nodes);
        rootChains.Add(chain);
        _chains.Add(chain);

        if (!_chainsBySession.TryGetValue(sessionId, out List<Chain>? sessionChains))
        {
            sessionChains = [];
            _chainsBySession.Add(sessionId, sessionChains);
        }

        sessionChains.Add(chain);
        return chain.Terminal;
    }

    private List<Chain> RegisterRootChild(PrefixTreeNode rootChild)
    {
        if (_chainsByRootChild.TryGetValue(rootChild, out List<Chain>? chains))
        {
            return chains;
        }

        chains = [];
        _chainsByRootChild.Add(rootChild, chains);
        LinkedListNode<PrefixTreeNode> queueNode = _evictionQueue.AddLast(rootChild);
        _queueNodes.Add(rootChild, queueNode);
        return chains;
    }

    private PrefixTreeNode EvictOldestRootChild(int capPressure, DateTimeOffset timestamp)
    {
        LinkedListNode<PrefixTreeNode> oldest = _evictionQueue.First
            ?? throw new InvalidOperationException("No chain is registered to evict.");
        foreach (Chain chain in _chainsByRootChild[oldest.Value].ToArray())
        {
            string sessionId = chain.SessionId;
            RemoveChain(chain);
            _log?.WriteTreeEvent(
                EvidenceLog.TreeEvent.Eviction,
                timestamp,
                sessionId,
                _nodeCount,
                _nodeCap,
                capPressure);
        }

        return oldest.Value;
    }

    private void RemoveChain(Chain chain)
    {
        _chains.Remove(chain);
        chain.Terminal.TerminalCount--;

        List<Chain> sessionChains = _chainsBySession[chain.SessionId];
        sessionChains.Remove(chain);
        if (sessionChains.Count == 0)
        {
            _chainsBySession.Remove(chain.SessionId);
        }

        PrefixTreeNode rootChild = chain.Nodes[0];
        List<Chain> rootChains = _chainsByRootChild[rootChild];
        rootChains.Remove(chain);
        if (rootChains.Count == 0)
        {
            _chainsByRootChild.Remove(rootChild);
            if (_queueNodes.Remove(rootChild, out LinkedListNode<PrefixTreeNode>? queueNode))
            {
                _evictionQueue.Remove(queueNode);
            }
        }

        for (int index = 0; index < chain.Nodes.Count; index++)
        {
            PrefixTreeNode node = chain.Nodes[index];
            node.UseCount--;
            if (node.UseCount != 0)
            {
                continue;
            }

            PrefixTreeNode? parent = index == 0 ? null : chain.Nodes[index - 1];
            Detach(node, parent);
            _nodeCount--;
        }
    }

    private void Detach(PrefixTreeNode node, PrefixTreeNode? parent)
    {
        if (parent is null)
        {
            RootChildren.Remove(node.MessageHash);
            return;
        }

        parent.ChildNodes.Remove(node.MessageHash);
    }

    private readonly record struct WalkResult(List<PrefixTreeNode> Prefix, int MissingNodes);

    private sealed class Chain
    {
        public Chain(string sessionId, PrefixTreeNode terminal, List<PrefixTreeNode> nodes)
        {
            SessionId = sessionId;
            Terminal = terminal;
            Nodes = nodes;
        }

        public string SessionId { get; }

        public PrefixTreeNode Terminal { get; }

        public List<PrefixTreeNode> Nodes { get; }
    }
}
