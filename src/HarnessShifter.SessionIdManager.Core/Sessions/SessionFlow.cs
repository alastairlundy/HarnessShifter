using System.Text.Json;

namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>
/// Single decision entry point. An auxiliary request mints an identifier that
/// joins no session and leaves the tree untouched. A conversation request
/// matches the registered chains under the same system prompt, harness, and
/// agent. A decision inside the unwind window continues the session, and a
/// divergence under that context registers another chain under the same
/// identifier. Any other conversation request mints a new session. This type
/// holds no lock; the host locks around a complete decision.
/// </summary>
public sealed class SessionFlow
{
    private const char ChainSeparator = '\u001F';
    private readonly PrefixTree _tree;
    private readonly ServiceSettings _settings;
    private readonly List<SessionState> _sessions = [];

    /// <summary>Creates a decision entry point over <paramref name="tree"/>.</summary>
    public SessionFlow(PrefixTree tree, ServiceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(settings);
        _tree = tree;
        _settings = settings;
    }

    /// <summary>
    /// Decides a Chat Completions request of the given kind. Message hashes
    /// come from the canonical form of each history message; the first system
    /// and user messages supply the history's context. The optional
    /// <paramref name="timestamp"/> supplies decision time for tests, and
    /// callers normally omit it to use the current UTC time.
    /// </summary>
    public SessionDecision Decide(
        JsonElement request,
        RequestKind kind,
        SessionContext context,
        DateTimeOffset? timestamp = null)
    {
        ReadHistory(request, out string[] hashes, out string systemPromptHash, out string startingUserHash);
        return Decide(hashes, kind, context, timestamp, systemPromptHash, startingUserHash);
    }

    /// <summary>
    /// Decides a request whose hashes are already computed. Conversation and
    /// auxiliary requests both need the caller's declarations. An empty
    /// conversation history mints an identifier without registering a chain.
    /// A null system or starting-user hash leaves that history value
    /// unconstrained, for callers that supply only message hashes.
    /// </summary>
    public SessionDecision Decide(
        IReadOnlyList<string> messageHashes,
        RequestKind kind,
        SessionContext context,
        DateTimeOffset? timestamp = null,
        string? systemPromptHash = null,
        string? startingUserHash = null)
    {
        ArgumentNullException.ThrowIfNull(messageHashes);
        DateTimeOffset now = timestamp ?? DateTimeOffset.UtcNow;
        string freshId = SessionIdMinter.Mint();

        if (kind == RequestKind.Auxiliary)
        {
            return new SessionDecision(freshId, RequestKind.Auxiliary, false);
        }

        if (messageHashes.Count == 0)
        {
            return new SessionDecision(freshId, RequestKind.Conversation, true);
        }

        string[] hashes = [.. messageHashes];
        string chainKey = ChainKey(hashes);
        SessionContext declared = Normalize(context);

        SessionState? exact = FindExact(chainKey, declared, systemPromptHash, startingUserHash);
        if (exact is not null)
        {
            RecordDecision(exact, now);
            return new SessionDecision(exact.SessionId, RequestKind.Conversation, false);
        }

        SessionState? continued = FindDivergence(hashes, declared, systemPromptHash, now);
        if (continued is not null)
        {
            continued.AddChain(hashes);
            _tree.Register(hashes, continued.SessionId, now);
            RecordDecision(continued, now);
            return new SessionDecision(continued.SessionId, RequestKind.Conversation, false);
        }

        var created = new SessionState(freshId, declared, systemPromptHash, startingUserHash, now);
        created.AddChain(hashes);
        _tree.Register(hashes, freshId, now);
        _sessions.Add(created);
        return new SessionDecision(freshId, RequestKind.Conversation, true);
    }

    private SessionState? FindExact(
        string chainKey,
        SessionContext context,
        string? systemPromptHash,
        string? startingUserHash)
    {
        SessionState? best = null;
        foreach (SessionState state in _sessions)
        {
            if (!SameContext(state.Context, context)
                || !SameHistoryValue(state.SystemPromptHash, systemPromptHash)
                || !SameHistoryValue(state.StartingUserHash, startingUserHash)
                || !state.HasExactChain(chainKey, _tree))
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

    private SessionState? FindDivergence(
        string[] hashes,
        SessionContext context,
        string? systemPromptHash,
        DateTimeOffset now)
    {
        _tree.FindLongestPrefix(hashes, out int matchedCount);
        if (matchedCount == 0 || matchedCount == hashes.Length)
        {
            return null;
        }

        string prefixKey = ChainKey(hashes.Take(matchedCount));
        SessionState? best = null;
        foreach (SessionState state in _sessions)
        {
            if (!SameContext(state.Context, context)
                || !SameHistoryValue(state.SystemPromptHash, systemPromptHash)
                || now - state.LastActivityUtc > _settings.UnwindWindow
                || !state.HasChainWithPrefix(prefixKey, _tree))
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

    private void RecordDecision(SessionState state, DateTimeOffset now)
    {
        _tree.RecordActivity(state.SessionId, now);
        state.LastActivityUtc = now;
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

        var collected = new List<string>();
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

    private static string ChainKey(IEnumerable<string> hashes) => string.Join(ChainSeparator, hashes);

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
            LastActivityUtc = lastActivityUtc;
        }

        public string SessionId { get; }

        public SessionContext Context { get; }

        public string? SystemPromptHash { get; }

        public string? StartingUserHash { get; }

        public DateTimeOffset LastActivityUtc { get; set; }

        private List<ChainRecord> Chains { get; } = [];

        public void AddChain(string[] hashes) => Chains.Add(new ChainRecord(hashes, ChainKey(hashes)));

        public bool HasExactChain(string key, PrefixTree tree)
        {
            for (int index = Chains.Count - 1; index >= 0; index--)
            {
                ChainRecord chain = Chains[index];
                if (!string.Equals(chain.Key, key, StringComparison.Ordinal))
                {
                    continue;
                }

                if (tree.FindChain(chain.Hashes) is not null)
                {
                    return true;
                }

                Chains.RemoveAt(index);
            }

            return false;
        }

        public bool HasChainWithPrefix(string prefixKey, PrefixTree tree)
        {
            bool found = false;
            for (int index = Chains.Count - 1; index >= 0; index--)
            {
                ChainRecord chain = Chains[index];
                if (!chain.Key.StartsWith(prefixKey, StringComparison.Ordinal))
                {
                    continue;
                }

                if (tree.FindChain(chain.Hashes) is not null)
                {
                    found = true;
                }
                else
                {
                    Chains.RemoveAt(index);
                }
            }

            return found;
        }
    }

    private sealed record ChainRecord(string[] Hashes, string Key);
}
