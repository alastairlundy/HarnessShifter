using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>
/// Single classify entry point. An auxiliary request mints an identifier that
/// joins no session and leaves the tree untouched. A conversation request
/// matches the registered chains under the same system prompt, harness, and
/// agent. A request inside the unwind window continues the session, and a
/// divergence under that context registers another chain under the same
/// identifier. Any other conversation request mints a new session. This type
/// holds no lock; the host locks around a complete classify call.
/// </summary>
public sealed class SessionFlow
{
    /// <summary>
    /// Maximum number of session records retained. The oldest record and its
    /// tree chains are dropped when a new session would exceed this.
    /// </summary>
    internal const int MaxRetainedSessions = 1024;

    /// <summary>
    /// Maximum number of chain registrations retained for one session. The
    /// oldest retained chain is dropped when a new chain would exceed this.
    /// </summary>
    internal const int MaxRetainedChainsPerSession = 256;

    private static readonly string[] LimitFieldNames =
    [
        "max_tokens",
        "max_completion_tokens",
        "max_output_tokens",
    ];
    private readonly PrefixTree _tree;
    private readonly ServiceSettings _settings;
    private readonly EvidenceLog? _log;
    private readonly List<SessionState> _sessions = [];

    /// <summary>
    /// Creates a classify entry point over <paramref name="tree"/>. An evidence
    /// log adds classify and tree events; without one the flow emits nothing.
    /// </summary>
    public SessionFlow(PrefixTree tree, ServiceSettings settings, EvidenceLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(settings);
        _tree = tree;
        _settings = settings;
        _log = log;
    }

    /// <summary>
    /// Classifies a Chat Completions request of the given kind. Message hashes
    /// come from the canonical form of each history message; the first system
    /// and user messages supply the history's context. The optional
    /// <paramref name="timestamp"/> supplies the timestamp for tests, and
    /// callers normally omit it to use the current UTC time.
    /// </summary>
    public ClassifyOutcome Classify(
        JsonElement request,
        RequestKind kind,
        SessionContext context,
        DateTimeOffset? timestamp = null)
    {
        ReadHistory(request, out string[] hashes, out string systemPromptHash, out string startingUserHash);
        ClassifyMetadata metadata = ReadMetadata(request, hashes);
        return ClassifyCore(hashes, kind, context, timestamp, systemPromptHash, startingUserHash, metadata);
    }

    /// <summary>
    /// Classifies a request whose hashes are already computed. Conversation and
    /// auxiliary requests both need the caller's declarations. An empty
    /// conversation history mints an identifier without registering a chain.
    /// A null system or starting-user hash leaves that history value
    /// unconstrained, for callers that supply only message hashes.
    /// </summary>
    public ClassifyOutcome Classify(
        IReadOnlyList<string> messageHashes,
        RequestKind kind,
        SessionContext context,
        DateTimeOffset? timestamp = null,
        string? systemPromptHash = null,
        string? startingUserHash = null)
    {
        ArgumentNullException.ThrowIfNull(messageHashes);
        ClassifyMetadata metadata = new(
            messageHashes.Count,
            0,
            0,
            messageHashes.Count == 0 ? string.Empty : messageHashes[^1]);
        return ClassifyCore(messageHashes, kind, context, timestamp, systemPromptHash, startingUserHash, metadata);
    }

    /// <summary>
    /// Reads the metadata of a registered session. Returns false for an
    /// identifier the tree does not own, which covers unknown and auxiliary
    /// identifiers. Chain hashes come from the tree; the remaining fields come
    /// from the state this class keeps for the session.
    /// </summary>
    public bool TryGetMetadata(string sessionId, [NotNullWhen(true)] out SessionMetadata? metadata)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        metadata = null;
        SessionState? state = FindState(sessionId);
        if (state is null)
        {
            return false;
        }

        if (!_tree.Contains(sessionId) || !state.PruneDeadChains(_tree))
        {
            // The tree no longer owns this session (evicted or deleted
            // chains): drop the retained state instead of leaking it.
            _sessions.Remove(state);
            return false;
        }

        // Both fields derive from the same live retained chains (PruneDeadChains
        // above dropped every chain the tree no longer owns), so the hash list
        // and the message count cannot disagree about which chains remain.
        List<string> chainHashes = [];
        int messageCount = 0;
        foreach (ChainRecord chain in state.Chains)
        {
            if (chain.Hashes.Length == 0)
            {
                continue;
            }

            chainHashes.Add(chain.Hashes[^1]);
            messageCount += chain.Hashes.Length;
        }

        metadata = new SessionMetadata(
            sessionId,
            state.CreatedAtUtc,
            state.LastActivityUtc,
            messageCount,
            state.Context.Harness,
            state.Context.Agent,
            chainHashes);
        return true;
    }

    /// <summary>
    /// Deletes every tree chain of a session identifier and drops the state
    /// this class keeps for it. Returns false when no chain was registered.
    /// The caller holds the host lock across the delete.
    /// </summary>
    public bool Delete(string sessionId)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        SessionState? state = FindState(sessionId);
        bool deleted = _tree.Delete(sessionId);

        // Drop retained state even when the tree had nothing left to delete
        // (its chains were evicted): the state is dead either way.
        if (state is not null)
        {
            _sessions.Remove(state);
        }

        if (!deleted)
        {
            return false;
        }

        TreeEvent(EvidenceLog.TreeEvent.Delete, sessionId, DateTimeOffset.UtcNow);
        return true;
    }

    private SessionState? FindState(string sessionId)
    {
        foreach (SessionState state in _sessions)
        {
            if (string.Equals(state.SessionId, sessionId, StringComparison.Ordinal))
            {
                return state;
            }
        }

        return null;
    }

    private ClassifyOutcome ClassifyCore(
        IReadOnlyList<string> messageHashes,
        RequestKind kind,
        SessionContext context,
        DateTimeOffset? timestamp,
        string? systemPromptHash,
        string? startingUserHash,
        ClassifyMetadata metadata)
    {
        DateTimeOffset now = timestamp ?? DateTimeOffset.UtcNow;
        string freshId = SessionIdMinter.Mint();

        ClassifyOutcome outcome;
        if (kind == RequestKind.Auxiliary)
        {
            TreeEvent(EvidenceLog.TreeEvent.Mint, freshId, now);
            outcome = new ClassifyOutcome(freshId, RequestKind.Auxiliary, false);
        }
        else if (messageHashes.Count == 0)
        {
            TreeEvent(EvidenceLog.TreeEvent.Mint, freshId, now);
            outcome = new ClassifyOutcome(freshId, RequestKind.Conversation, true);
        }
        else
        {
            outcome = ClassifyConversation(messageHashes, context, systemPromptHash, startingUserHash, now, freshId);
        }

        _log?.WriteClassify(
            now,
            outcome.Kind,
            outcome.SessionId,
            outcome.Forked,
            metadata.MessageCount,
            metadata.TextLength,
            metadata.LimitValue,
            metadata.HistoryHash);
        return outcome;
    }

    private ClassifyOutcome ClassifyConversation(
        IReadOnlyList<string> messageHashes,
        SessionContext context,
        string? systemPromptHash,
        string? startingUserHash,
        DateTimeOffset now,
        string freshId)
    {
        string[] hashes = [.. messageHashes];
        SessionContext declared = Normalize(context);

        // Drop sessions whose chains the tree evicted since the last
        // classify call; without this the retained list grows without bound
        // for the life of the (never stopped) service.
        PruneDeadSessions();

        SessionState? exact = FindExact(hashes, declared, systemPromptHash, startingUserHash);
        if (exact is not null)
        {
            RecordClassify(exact, now);
            TreeEvent(EvidenceLog.TreeEvent.Match, exact.SessionId, now);
            return new ClassifyOutcome(exact.SessionId, RequestKind.Conversation, false);
        }

        int eligibleMatchedCount = FindEligiblePrefixLength(hashes, declared, systemPromptHash, startingUserHash, now);
        SessionState? continued = FindDivergence(hashes, declared, systemPromptHash, startingUserHash, now, eligibleMatchedCount);
        if (continued is not null)
        {
            // Registration completes before the retained chain is committed:
            // a rejected registration leaves every retained chain unchanged,
            // and AddChain then prunes records the registration evicted
            // before enforcing the retained-chain cap.
            _tree.Register(hashes, continued.SessionId, now);
            continued.AddChain(hashes, systemPromptHash, startingUserHash, _tree);
            RecordClassify(continued, now);

            // Registration may have evicted other sessions' root children.
            PruneDeadSessions();

            TreeEvent(EvidenceLog.TreeEvent.Extend, continued.SessionId, now);
            return new ClassifyOutcome(continued.SessionId, RequestKind.Conversation, false);
        }

        // The log uses fork when any chain in the tree shares a prefix with
        // this request. It uses mint otherwise. Divergence selection uses
        // only sessions that pass the divergence checks.
        _tree.FindLongestPrefix(hashes, out int matchedCount);

        SessionState created = new SessionState(freshId, declared, systemPromptHash, startingUserHash, now);
        _tree.Register(hashes, freshId, now);
        created.AddChain(hashes, systemPromptHash, startingUserHash, _tree);
        _sessions.Add(created);

        // Registration may have evicted other sessions' root children.
        // TrimRetainedSessions prunes those dead records before enforcing
        // the session cap, so a live session is only dropped when the live
        // count still exceeds the cap.
        TrimRetainedSessions();

        TreeEvent(matchedCount > 0 ? EvidenceLog.TreeEvent.Fork : EvidenceLog.TreeEvent.Mint, freshId, now);
        return new ClassifyOutcome(freshId, RequestKind.Conversation, true);
    }

    private void TreeEvent(EvidenceLog.TreeEvent treeEvent, string sessionId, DateTimeOffset timestamp) =>
        _log?.WriteTreeEvent(treeEvent, timestamp, sessionId, _tree.NodeCount, _tree.NodeCap, 0);

    // Retained session records are not bounded by the tree node cap. A chain
    // that adds no new nodes (the same hashes under a new context) still adds
    // a record here, so drop the oldest records and their tree chains once
    // the limit is passed.
    private void TrimRetainedSessions()
    {
        // Drop records whose sessions the tree evicted first. The cap then
        // applies to the live count only, and still applies when the latest
        // registration added no nodes (same hashes under a new context).
        PruneDeadSessions();
        while (_sessions.Count > MaxRetainedSessions)
        {
            SessionState oldest = _sessions[0];
            _sessions.RemoveAt(0);
            _tree.Delete(oldest.SessionId);
        }
    }

    private void PruneDeadSessions()
    {
        for (int index = _sessions.Count - 1; index >= 0; index--)
        {
            if (!_sessions[index].PruneDeadChains(_tree))
            {
                _sessions.RemoveAt(index);
            }
        }
    }

    private SessionState? FindExact(
        IReadOnlyList<string> hashes,
        SessionContext context,
        string? systemPromptHash,
        string? startingUserHash)
    {
        SessionState? best = null;
        foreach (SessionState state in _sessions)
        {
            // System-prompt and starting-user checks run per chain inside
            // HasExactChain: an accepted divergence registers a chain whose
            // starting user (the edited message) differs from the first
            // chain's, and replaying that divergence must still exact-match
            // it without overwriting the first chain's identity. Checking
            // only the session-level values would mint a fresh identifier
            // on every such replay.
            if (!SameContext(state.Context, context)
                || !state.HasExactChain(hashes, _tree, systemPromptHash, startingUserHash))
            {
                continue;
            }

            if (best is null || state.LastActivityUtc > best.LastActivityUtc)
            {
                best = state;
            }
        }

        return best;
    }

    // This method returns the longest prefix that the incoming hashes share
    // with a live chain of a session that passes the divergence checks. A
    // longer prefix from a session that fails those checks must not mask a
    // shorter eligible prefix.
    private int FindEligiblePrefixLength(
        string[] hashes,
        SessionContext context,
        string? systemPromptHash,
        string? startingUserHash,
        DateTimeOffset now)
    {
        // A chain whose starting user matches the incoming one is preferred:
        // an accepted divergence registers such a chain, and a further
        // divergence from it should measure its prefix against that chain,
        // not only against the session's first chain. Chains whose starting
        // user differs remain eligible as a fallback, because editing the
        // first user message is itself a divergence.
        int matchedCount = 0;
        int startingMatchedCount = 0;
        foreach (SessionState state in _sessions)
        {
            if (!IsDivergenceEligible(state, context, systemPromptHash, now))
            {
                continue;
            }

            int longest = state.LongestLivePrefixLength(hashes, _tree, startingUserHash, out int startingMatchedLongest);
            if (longest > matchedCount)
            {
                matchedCount = longest;
            }

            if (startingMatchedLongest > startingMatchedCount)
            {
                startingMatchedCount = startingMatchedLongest;
            }
        }

        return startingMatchedCount > 0 ? startingMatchedCount : matchedCount;
    }

    private bool IsDivergenceEligible(
        SessionState state,
        SessionContext context,
        string? systemPromptHash,
        DateTimeOffset now) =>
        SameContext(state.Context, context)
        && SameHistoryValue(state.SystemPromptHash, systemPromptHash)
        && now - state.LastActivityUtc <= _settings.UnwindWindow;

    private SessionState? FindDivergence(
        string[] hashes,
        SessionContext context,
        string? systemPromptHash,
        string? startingUserHash,
        DateTimeOffset now,
        int matchedCount)
    {
        if (matchedCount == 0 || matchedCount == hashes.Length)
        {
            return null;
        }

        string[] prefix = hashes.Take(matchedCount).ToArray();
        SessionState? best = null;
        SessionState? bestStartingMatched = null;
        foreach (SessionState state in _sessions)
        {
            if (!IsDivergenceEligible(state, context, systemPromptHash, now)
                || !state.HasChainWithPrefix(prefix, _tree, startingUserHash, out bool startingMatches))
            {
                continue;
            }

            // Prefer a session whose chain carrying this prefix also carries
            // the incoming starting user (an accepted divergence registers
            // such a chain); fall back to any prefix-carrying session so
            // editing the starting user message still unwinds.
            if (startingMatches)
            {
                if (bestStartingMatched is null || state.LastActivityUtc > bestStartingMatched.LastActivityUtc)
                {
                    bestStartingMatched = state;
                }
            }
            else if (best is null || state.LastActivityUtc > best.LastActivityUtc)
            {
                best = state;
            }
        }

        return bestStartingMatched ?? best;
    }

    private void RecordClassify(SessionState state, DateTimeOffset now)
    {
        _tree.RecordActivity(state.SessionId, now);
        state.LastActivityUtc = now;
    }

    private static ClassifyMetadata ReadMetadata(JsonElement request, IReadOnlyList<string> hashes)
    {
        int textLength = 0;
        if (request.ValueKind == JsonValueKind.Object
            && request.TryGetProperty("messages", out JsonElement messages)
            && messages.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement message in messages.EnumerateArray())
            {
                textLength += CanonicalMessage.ContentText(message).Length;
            }
        }

        return new ClassifyMetadata(
            hashes.Count,
            textLength,
            ReadLimitValue(request),
            hashes.Count == 0 ? string.Empty : hashes[^1]);
    }

    private static int ReadLimitValue(JsonElement request)
    {
        if (request.ValueKind != JsonValueKind.Object)
        {
            return 0;
        }

        foreach (string fieldName in LimitFieldNames)
        {
            if (request.TryGetProperty(fieldName, out JsonElement value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetInt32(out int limit)
                && limit > 0)
            {
                return limit;
            }
        }

        return 0;
    }

    private static void ReadHistory(
        JsonElement request,
        out string[] hashes,
        out string systemPromptHash,
        out string startingUserHash)
    {
        systemPromptHash = string.Empty;
        startingUserHash = string.Empty;
        if (request.ValueKind != JsonValueKind.Object
            || !request.TryGetProperty("messages", out JsonElement messages)
            || messages.ValueKind != JsonValueKind.Array)
        {
            hashes = [];
            return;
        }

        List<string> collected = new List<string>();
        foreach (JsonElement message in messages.EnumerateArray())
        {
            string hash = CanonicalMessage.HashHistoryMessage(message);
            collected.Add(hash);
            string role = ReadRole(message);
            if (string.Equals(role, "system", StringComparison.Ordinal) && systemPromptHash.Length == 0)
            {
                systemPromptHash = hash;
            }

            if (string.Equals(role, "user", StringComparison.Ordinal) && startingUserHash.Length == 0)
            {
                startingUserHash = hash;
            }
        }

        hashes = [.. collected];
    }

    private static string ReadRole(JsonElement message)
    {
        if (message.ValueKind == JsonValueKind.Object
            && message.TryGetProperty("role", out JsonElement role)
            && role.ValueKind == JsonValueKind.String)
        {
            return role.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    private static SessionContext Normalize(SessionContext context) => new(
        NormalizeName(context.Harness),
        NormalizeName(context.Agent));

    private static string? NormalizeName(string? name) => string.IsNullOrEmpty(name) ? null : name;

    private static bool SameContext(SessionContext left, SessionContext right) =>
        string.Equals(NormalizeName(left.Harness), NormalizeName(right.Harness), StringComparison.Ordinal)
        && string.Equals(NormalizeName(left.Agent), NormalizeName(right.Agent), StringComparison.Ordinal);

    private static bool SameHistoryValue(string? stored, string? incoming) =>
        stored is null || incoming is null || string.Equals(stored, incoming, StringComparison.Ordinal);

    private sealed class SessionState
    {
        public SessionState(
            string sessionId,
            SessionContext context,
            string? systemPromptHash,
            string? startingUserHash,
            DateTimeOffset lastActivityUtc)
        {
            SessionId = sessionId;
            Context = context;
            SystemPromptHash = systemPromptHash;
            StartingUserHash = startingUserHash;
            CreatedAtUtc = lastActivityUtc;
            LastActivityUtc = lastActivityUtc;
        }

        public string SessionId { get; }

        public DateTimeOffset CreatedAtUtc { get; }

        public SessionContext Context { get; }

        public string? SystemPromptHash { get; }

        public string? StartingUserHash { get; }

        public DateTimeOffset LastActivityUtc { get; set; }

        internal List<ChainRecord> Chains { get; } = [];

        // Callers register the chain in the tree before calling this, so a
        // rejected registration never reaches the retained list. Records the
        // registration evicted are pruned first; only then is the cap
        // enforced, and retiring the oldest record also removes its tree
        // registration (shared nodes stay while another chain uses them),
        // keeping the retained records and the tree's chains the same set.
        public void AddChain(string[] hashes, string? systemPromptHash, string? startingUserHash, PrefixTree tree)
        {
            ArgumentNullException.ThrowIfNull(tree);
            Chains.Add(new ChainRecord(hashes, systemPromptHash, startingUserHash));
            PruneDeadChains(tree);
            while (Chains.Count > MaxRetainedChainsPerSession)
            {
                ChainRecord oldest = Chains[0];
                Chains.RemoveAt(0);
                tree.RemoveChain(oldest.Hashes, SessionId);
            }
        }

        // Drops every chain this session no longer owns in the tree (evicted
        // root children, deletions) and reports whether any live chain
        // remains. Another session's chain over the same hashes does not keep
        // this one alive. Segment-wise hash comparison only: joining hashes
        // into one string key would let a hash that is a string-prefix of
        // another (or contains the separator) forge a prefix/exact match.
        public bool PruneDeadChains(PrefixTree tree)
        {
            for (int index = Chains.Count - 1; index >= 0; index--)
            {
                if (tree.FindChain(Chains[index].Hashes, SessionId) is null)
                {
                    Chains.RemoveAt(index);
                }
            }

            return Chains.Count > 0;
        }

        public bool HasExactChain(
            IReadOnlyList<string> hashes,
            PrefixTree tree,
            string? systemPromptHash,
            string? startingUserHash)
        {
            for (int index = Chains.Count - 1; index >= 0; index--)
            {
                ChainRecord chain = Chains[index];
                if (!chain.Hashes.SequenceEqual(hashes, StringComparer.Ordinal)
                    || !SameHistoryValue(chain.SystemPromptHash, systemPromptHash)
                    || !SameHistoryValue(chain.StartingUserHash, startingUserHash))
                {
                    continue;
                }

                if (tree.FindChain(chain.Hashes, SessionId) is not null)
                {
                    return true;
                }

                Chains.RemoveAt(index);
            }

            return false;
        }

        public bool HasChainWithPrefix(
            IReadOnlyList<string> prefix,
            PrefixTree tree,
            string? startingUserHash,
            out bool startingMatches)
        {
            bool found = false;
            startingMatches = false;
            for (int index = Chains.Count - 1; index >= 0; index--)
            {
                ChainRecord chain = Chains[index];
                if (chain.Hashes.Length < prefix.Count
                    || !chain.Hashes.Take(prefix.Count).SequenceEqual(prefix, StringComparer.Ordinal))
                {
                    continue;
                }

                if (tree.FindChain(chain.Hashes, SessionId) is not null)
                {
                    found = true;
                    if (SameHistoryValue(chain.StartingUserHash, startingUserHash))
                    {
                        startingMatches = true;
                    }
                }
                else
                {
                    Chains.RemoveAt(index);
                }
            }

            return found;
        }

        // This method returns the longest segment-wise prefix that this
        // session's live chains share with the incoming hashes. It removes
        // a chain from Chains when the tree no longer owns that chain for
        // this session.
        public int LongestLivePrefixLength(
            IReadOnlyList<string> hashes,
            PrefixTree tree,
            string? startingUserHash,
            out int startingMatchedLongest)
        {
            int longest = 0;
            startingMatchedLongest = 0;
            for (int index = Chains.Count - 1; index >= 0; index--)
            {
                ChainRecord chain = Chains[index];
                if (tree.FindChain(chain.Hashes, SessionId) is null)
                {
                    Chains.RemoveAt(index);
                    continue;
                }

                int matched = 0;
                while (matched < chain.Hashes.Length
                    && matched < hashes.Count
                    && string.Equals(chain.Hashes[matched], hashes[matched], StringComparison.Ordinal))
                {
                    matched++;
                }

                if (matched > longest)
                {
                    longest = matched;
                }

                if (matched > startingMatchedLongest
                    && SameHistoryValue(chain.StartingUserHash, startingUserHash))
                {
                    startingMatchedLongest = matched;
                }
            }

            return longest;
        }
    }

    private readonly record struct ClassifyMetadata(
        int MessageCount,
        int TextLength,
        int LimitValue,
        string HistoryHash);

    private sealed record ChainRecord(string[] Hashes, string? SystemPromptHash, string? StartingUserHash);
}
