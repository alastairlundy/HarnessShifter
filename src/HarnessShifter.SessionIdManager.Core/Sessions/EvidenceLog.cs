using System.Buffers;
using System.Text.Json;

namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>
/// Opt-in NDJSON sink for classify metadata and tree events. Every field is a
/// timestamp, a number, an identifier, a hash, or a fixed label, so message
/// content cannot reach the file. A failed write drops that entry and the next
/// call tries again. The sink owns its write lock, separate from the lock the
/// host holds over the tree.
/// </summary>
public sealed class EvidenceLog
{
    /// <summary>
    /// The tree events recorded in the log. Mint and fork both create a
    /// session identifier; fork is the case where a shared history prefix was
    /// seen before the new identifier was minted. Extend registers another
    /// chain under an existing identifier.
    /// </summary>
    public enum TreeEvent
    {
        /// <summary>The flow minted an identifier with no shared history prefix.</summary>
        Mint,

        /// <summary>An incoming history matched a registered chain exactly.</summary>
        Match,

        /// <summary>Registration added a chain under an existing session identifier.</summary>
        Extend,

        /// <summary>The flow minted an identifier over a shared history prefix.</summary>
        Fork,

        /// <summary>Registration removed chains when it would exceed the node cap.</summary>
        Eviction,

        /// <summary>A caller deleted every chain of a session identifier.</summary>
        Delete,
    }

    private readonly Lock _writeLock = new();
    private readonly bool _enabled;
    private readonly string _sinkPath;
    private readonly Func<string, Stream> _openSink;

    /// <summary>
    /// Creates a sink from the service settings. Logging defaults to off.
    /// A relative sink path is anchored to <paramref name="configDirectory"/>
    /// (or the per-OS config directory when omitted), never to the process
    /// working directory: the service is started detached by the launcher,
    /// so its cwd is wherever the invoking terminal happened to be.
    /// </summary>
    public EvidenceLog(ServiceSettings settings, string? configDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _enabled = settings.LoggingEnabled;
        _sinkPath = ResolveSinkPath(settings.LogSinkPath, configDirectory);
        // Buffer size 1 so a write reaches the file without waiting for a
        // flush at disposal: a dispose-time flush failure then cannot leave
        // a partial record behind after the rollback below has run.
        _openSink = static path => new FileStream(
            path,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite,
            bufferSize: 1);
    }

    private static string ResolveSinkPath(string sinkPath, string? configDirectory)
    {
        if (string.IsNullOrEmpty(sinkPath) || Path.IsPathRooted(sinkPath))
        {
            return sinkPath ?? string.Empty;
        }

        string directory = configDirectory ?? ServiceSettings.GetPlatformConfigDirectory();
        try
        {
            return Path.GetFullPath(Path.Combine(directory, sinkPath));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // An unusable path keeps its raw form; writes fail best-effort
            // in Append instead of taking the host down at construction.
            return sinkPath;
        }
    }

    internal EvidenceLog(bool enabled, string sinkPath, Func<string, Stream> openSink)
    {
        ArgumentNullException.ThrowIfNull(openSink);
        _enabled = enabled;
        _sinkPath = sinkPath;
        _openSink = openSink;
    }

    /// <summary>
    /// Writes one classify entry. Text length and limit value are numbers
    /// extracted from the request; the history hash is a one-way hash of its
    /// canonical form.
    /// </summary>
    public void WriteClassify(
        DateTimeOffset timestamp,
        RequestKind kind,
        string sessionId,
        bool forked,
        int messageCount,
        int textLength,
        int limitValue,
        string historyHash)
    {
        if (!_enabled)
        {
            return;
        }

        Append(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("timestamp", timestamp);
            writer.WriteString("kind", KindName(kind));
            writer.WriteString("sessionId", sessionId);
            writer.WriteBoolean("forked", forked);
            writer.WriteNumber("messageCount", messageCount);
            writer.WriteNumber("textLength", textLength);
            writer.WriteNumber("limitValue", limitValue);
            writer.WriteString("historyHash", historyHash);
            writer.WriteEndObject();
        });
    }

    /// <summary>
    /// Writes one tree event. Cap pressure is the number of nodes the
    /// registration would have added beyond the cap; it is zero unless an
    /// eviction ran.
    /// </summary>
    public void WriteTreeEvent(
        TreeEvent treeEvent,
        DateTimeOffset timestamp,
        string sessionId,
        int nodeCount,
        int nodeCap,
        int capPressure)
    {
        if (!_enabled)
        {
            return;
        }

        Append(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("event", TreeEventName(treeEvent));
            writer.WriteString("timestamp", timestamp);
            writer.WriteString("sessionId", sessionId);
            writer.WriteNumber("nodeCount", nodeCount);
            writer.WriteNumber("nodeCap", nodeCap);
            writer.WriteNumber("capPressure", capPressure);
            writer.WriteEndObject();
        });
    }

    private void Append(Action<Utf8JsonWriter> writeEntry)
    {
        lock (_writeLock)
        {
            try
            {
                ArrayBufferWriter<byte> buffer = new ArrayBufferWriter<byte>();
                using (Utf8JsonWriter writer = new Utf8JsonWriter(buffer))
                {
                    writeEntry(writer);
                }

                // The entry and its newline go out in one write.
                Span<byte> newline = buffer.GetSpan(1);
                newline[0] = (byte)'\n';
                buffer.Advance(1);

                WriteEntryToSink(buffer.WrittenSpan);
            }
            catch (Exception)
            {
                // A sink failure drops this entry only. No classify call depends on the write.
            }
        }
    }

    // Write, flush, and disposal sit in one try: for a buffered sink the
    // bytes may only reach the file at flush or dispose time, so a failure
    // at any step truncates a partial fragment back to the original length
    // before the caller drops the entry. A disposed stream cannot be
    // truncated through; the explicit flush means a real FileStream has no
    // buffered bytes left for disposal to strand.
    private void WriteEntryToSink(ReadOnlySpan<byte> entry)
    {
        Stream sink = _openSink(_sinkPath);
        long originalLength;
        try
        {
            originalLength = sink.CanSeek ? sink.Length : -1;
        }
        catch (Exception)
        {
            DisposeQuietly(sink);
            throw;
        }

        bool disposeAttempted = false;
        try
        {
            sink.Write(entry);
            sink.Flush();
            disposeAttempted = true;
            sink.Dispose();
        }
        catch
        {
            if (originalLength >= 0)
            {
                try
                {
                    sink.SetLength(originalLength);
                }
                catch (Exception)
                {
                    // The outer catch in Append drops this entry either way.
                }
            }

            if (!disposeAttempted)
            {
                DisposeQuietly(sink);
            }

            throw;
        }
    }

    private static void DisposeQuietly(Stream sink)
    {
        try
        {
            sink.Dispose();
        }
        catch (Exception)
        {
            // The caller drops this entry either way.
        }
    }

    private static string KindName(RequestKind kind) => kind switch
    {
        RequestKind.Auxiliary => "auxiliary",
        RequestKind.Conversation => "conversation",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string TreeEventName(TreeEvent treeEvent) => treeEvent switch
    {
        TreeEvent.Mint => "mint",
        TreeEvent.Match => "match",
        TreeEvent.Extend => "extend",
        TreeEvent.Fork => "fork",
        TreeEvent.Eviction => "eviction",
        TreeEvent.Delete => "delete",
        _ => throw new ArgumentOutOfRangeException(nameof(treeEvent)),
    };
}
