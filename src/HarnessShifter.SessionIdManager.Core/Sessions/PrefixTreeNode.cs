namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>
/// One node in a registered message-history chain. A node holds the hash of
/// its message, the session identifier of the chain that created it, and child
/// links keyed by the next message hash. <see cref="LastActivityUtc"/> is set
/// when the node is created and updated when a chain ending at the node is
/// registered or when activity is recorded explicitly. Traversing the node or
/// reusing it as an intermediate node on a longer chain does not refresh it.
/// </summary>
public sealed class PrefixTreeNode
{
    private readonly Dictionary<string, PrefixTreeNode> _children = new(StringComparer.Ordinal);

    internal PrefixTreeNode(string messageHash, string owningSessionId, DateTimeOffset lastActivityUtc)
    {
        MessageHash = messageHash;
        OwningSessionId = owningSessionId;
        LastActivityUtc = lastActivityUtc;
    }

    /// <summary>Hash of the message this node represents.</summary>
    public string MessageHash { get; }

    /// <summary>Session identifier of the chain that first registered this node.</summary>
    public string OwningSessionId { get; }

    /// <summary>
    /// UTC time set at creation and updated on terminal registration or
    /// explicit activity recording. Lookup and reuse do not refresh it.
    /// </summary>
    public DateTimeOffset LastActivityUtc { get; internal set; }

    /// <summary>Child nodes keyed by the hash of the next message.</summary>
    public IReadOnlyDictionary<string, PrefixTreeNode> Children => _children;

    internal Dictionary<string, PrefixTreeNode> ChildNodes => _children;

    /// <summary>Number of registered chains that include this node.</summary>
    internal int UseCount { get; set; }

    /// <summary>Number of registered chains that end at this node.</summary>
    internal int TerminalCount { get; set; }
}
