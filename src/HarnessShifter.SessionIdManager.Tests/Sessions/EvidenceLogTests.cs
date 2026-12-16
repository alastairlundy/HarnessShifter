using System.Text.Json;
using System.Text.Json.Nodes;
using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.SessionIdManager.Tests.Sessions;

/// <summary>
/// The evidence log records decisions and tree events as metadata. These tests
/// cover the field shape, the event stream from a scripted sequence, the
/// opt-in gate, best-effort writes, and the absence of message content.
/// </summary>
public class EvidenceLogTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly SessionContext Declared = new("opencode", "main");

    private static readonly string[] DecisionFields =
    [
        "timestamp",
        "kind",
        "sessionId",
        "forked",
        "messageCount",
        "textLength",
        "limitValue",
        "historyHash",
    ];

    private static readonly string[] TreeEventFields =
    [
        "event",
        "timestamp",
        "sessionId",
        "nodeCount",
        "nodeCap",
        "capPressure",
    ];

    [Test]
    public async Task Enabled_log_writes_one_entry_per_event_with_the_specified_fields()
    {
        string directory = CreateTempDir();
        try
        {
            string path = Path.Combine(directory, "evidence.ndjson");
            EvidenceLog log = new(new ServiceSettings { LoggingEnabled = true, LogSinkPath = path });

            log.WriteClassify(Start, RequestKind.Conversation, "ses_123", true, 3, 42, 16, "abc123");
            log.WriteTreeEvent(EvidenceLog.TreeEvent.Eviction, Start, "ses_123", 4, 8, 2);

            JsonObject[] entries = ReadEntries(path);
            await Assert.That(entries.Length).IsEqualTo(2);
            JsonObject decision = entries[0];
            foreach (string field in DecisionFields)
            {
                await Assert.That(decision.ContainsKey(field)).IsTrue();
            }

            await Assert.That(decision.Count).IsEqualTo(DecisionFields.Length);
            await Assert.That(decision["timestamp"]!.GetValue<string>().StartsWith("2026-12-10T12:00:00", StringComparison.Ordinal)).IsTrue();
            await Assert.That(decision["kind"]!.GetValue<string>()).IsEqualTo("conversation");
            await Assert.That(decision["sessionId"]!.GetValue<string>()).IsEqualTo("ses_123");
            await Assert.That(decision["forked"]!.GetValue<bool>()).IsTrue();
            await Assert.That(decision["messageCount"]!.GetValue<int>()).IsEqualTo(3);
            await Assert.That(decision["textLength"]!.GetValue<int>()).IsEqualTo(42);
            await Assert.That(decision["limitValue"]!.GetValue<int>()).IsEqualTo(16);
            await Assert.That(decision["historyHash"]!.GetValue<string>()).IsEqualTo("abc123");

            JsonObject treeEvent = entries[1];
            foreach (string field in TreeEventFields)
            {
                await Assert.That(treeEvent.ContainsKey(field)).IsTrue();
            }

            await Assert.That(treeEvent.Count).IsEqualTo(TreeEventFields.Length);
            await Assert.That(treeEvent["event"]!.GetValue<string>()).IsEqualTo("eviction");
            await Assert.That(treeEvent["sessionId"]!.GetValue<string>()).IsEqualTo("ses_123");
            await Assert.That(treeEvent["nodeCount"]!.GetValue<int>()).IsEqualTo(4);
            await Assert.That(treeEvent["nodeCap"]!.GetValue<int>()).IsEqualTo(8);
            await Assert.That(treeEvent["capPressure"]!.GetValue<int>()).IsEqualTo(2);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Decision_metadata_comes_from_the_request_at_the_decision_time()
    {
        string directory = CreateTempDir();
        try
        {
            string path = Path.Combine(directory, "evidence.ndjson");
            ServiceSettings settings = new() { LoggingEnabled = true, LogSinkPath = path };
            EvidenceLog log = new(settings);
            SessionFlow flow = new(new PrefixTree(log: log), settings, log);
            JsonElement request = Request(("system", "Rules"), ("user", "Hello"));

            ClassifyOutcome decision = flow.Classify(request, RequestKind.Conversation, Declared, Start);

            JsonObject entry = ReadEntries(path).Single(item => item.ContainsKey("kind"));
            await Assert.That(entry["timestamp"]!.GetValue<string>().StartsWith("2026-12-10T12:00:00", StringComparison.Ordinal)).IsTrue();
            await Assert.That(entry["kind"]!.GetValue<string>()).IsEqualTo("conversation");
            await Assert.That(entry["sessionId"]!.GetValue<string>()).IsEqualTo(decision.SessionId);
            await Assert.That(entry["forked"]!.GetValue<bool>()).IsEqualTo(decision.Forked);
            await Assert.That(entry["messageCount"]!.GetValue<int>()).IsEqualTo(2);
            await Assert.That(entry["textLength"]!.GetValue<int>()).IsEqualTo("Rules".Length + "Hello".Length);
            await Assert.That(entry["limitValue"]!.GetValue<int>()).IsEqualTo(0);
            await Assert.That(entry["historyHash"]!.GetValue<string>()).IsEqualTo(
                CanonicalMessage.HashHistoryMessage(request.GetProperty("messages")[1]));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task A_scripted_sequence_emits_mint_extend_match_fork_and_eviction()
    {
        string directory = CreateTempDir();
        try
        {
            string path = Path.Combine(directory, "evidence.ndjson");
            ServiceSettings settings = new() { LoggingEnabled = true, LogSinkPath = path };
            EvidenceLog log = new(settings);
            PrefixTree tree = new(nodeCap: 3, log: log);
            SessionFlow flow = new(tree, settings, log);
            JsonElement first = Request(("system", "Rules"), ("user", "Hello"));
            JsonElement extended = Request(("system", "Rules"), ("user", "Hello"), ("assistant", "Hi"));
            JsonElement unrelated = Request(("user", "Other"));

            ClassifyOutcome minted = flow.Classify(first, RequestKind.Conversation, Declared, Start);
            ClassifyOutcome extendedDecision = flow.Classify(extended, RequestKind.Conversation, Declared, Start.AddSeconds(1));
            ClassifyOutcome matched = flow.Classify(first, RequestKind.Conversation, Declared, Start.AddSeconds(2));
            ClassifyOutcome forked = flow.Classify(first, RequestKind.Conversation, new SessionContext("kilo", "main"), Start.AddSeconds(3));
            ClassifyOutcome afterEviction = flow.Classify(unrelated, RequestKind.Conversation, Declared, Start.AddSeconds(4));

            await Assert.That(extendedDecision.SessionId).IsEqualTo(minted.SessionId);
            await Assert.That(matched.SessionId).IsEqualTo(minted.SessionId);
            await Assert.That(forked.SessionId).IsNotEqualTo(minted.SessionId);
            await Assert.That(afterEviction.SessionId).IsNotEqualTo(minted.SessionId);

            JsonObject[] entries = ReadEntries(path);
            string[] events = entries
                .Where(entry => entry.ContainsKey("event"))
                .Select(entry => entry["event"]!.GetValue<string>())
                .ToArray();
            await Assert.That(string.Join(',', events)).IsEqualTo("mint,extend,match,fork,eviction,eviction,eviction,mint");
            await Assert.That(entries.Count(entry => entry.ContainsKey("kind"))).IsEqualTo(5);
            await Assert.That(entries
                .Where(entry => string.Equals(entry["event"]?.GetValue<string>(), "eviction", StringComparison.Ordinal))
                .All(entry => entry["capPressure"]!.GetValue<int>() > 0)).IsTrue();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Logging_is_off_until_settings_enable_it()
    {
        string directory = CreateTempDir();
        try
        {
            string path = Path.Combine(directory, "evidence.ndjson");
            ServiceSettings settings = new() { LogSinkPath = path };
            EvidenceLog log = new(settings);
            SessionFlow flow = new(new PrefixTree(log: log), settings, log);

            ClassifyOutcome decision = flow.Classify(Request(("user", "Hello")), RequestKind.Conversation, Declared, Start);

            await Assert.That(decision.Forked).IsTrue();
            await Assert.That(File.Exists(path)).IsFalse();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task A_failing_sink_drops_entries_and_the_next_request_writes_again()
    {
        string directory = CreateTempDir();
        try
        {
            string path = Path.Combine(directory, "evidence.ndjson");
            int opens = 0;
            EvidenceLog log = new(true, path, sinkPath =>
            {
                opens++;
                if (opens <= 2)
                {
                    throw new IOException("sink unavailable");
                }

                return File.Open(sinkPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            });
            SessionFlow flow = new(new PrefixTree(log: log), new ServiceSettings(), log);
            JsonElement request = Request(("system", "Rules"), ("user", "Hello"));

            ClassifyOutcome first = flow.Classify(request, RequestKind.Conversation, Declared, Start);

            await Assert.That(first.Forked).IsTrue();
            await Assert.That(File.Exists(path)).IsFalse();

            ClassifyOutcome second = flow.Classify(request, RequestKind.Conversation, Declared, Start.AddSeconds(1));

            await Assert.That(second.SessionId).IsEqualTo(first.SessionId);
            await Assert.That(second.Forked).IsFalse();
            await Assert.That(opens).IsEqualTo(4);
            await Assert.That(ReadEntries(path).Length).IsEqualTo(2);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Each_entry_and_its_newline_are_written_in_one_operation()
    {
        RecordingStream stream = new();
        EvidenceLog log = new(true, "evidence.ndjson", _ => stream);

        log.WriteClassify(Start, RequestKind.Conversation, "ses_123", true, 3, 42, 16, "abc123");

        await Assert.That(stream.WriteCalls).IsEqualTo(1);
        string text = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        await Assert.That(text.EndsWith('\n')).IsTrue();
        await Assert.That(JsonNode.Parse(text.TrimEnd('\n'))!.AsObject()["sessionId"]!.GetValue<string>()).IsEqualTo("ses_123");
    }

    [Test]
    public async Task A_failed_write_leaves_no_fragment_for_the_next_entry()
    {
        RecordingStream stream = new() { FailFirstWrite = true };
        EvidenceLog log = new(true, "evidence.ndjson", _ => stream);

        log.WriteClassify(Start, RequestKind.Conversation, "ses_bad", true, 3, 42, 16, "abc123");
        log.WriteClassify(Start, RequestKind.Conversation, "ses_good", true, 3, 42, 16, "abc123");

        string[] lines = System.Text.Encoding.UTF8.GetString(stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        await Assert.That(lines.Length).IsEqualTo(1);
        await Assert.That(JsonNode.Parse(lines[0])!.AsObject()["sessionId"]!.GetValue<string>()).IsEqualTo("ses_good");
    }

    [Test]
    public async Task A_failed_flush_leaves_no_fragment_for_the_next_entry()
    {
        RecordingStream stream = new() { FailFirstFlush = true };
        EvidenceLog log = new(true, "evidence.ndjson", _ => stream);

        log.WriteClassify(Start, RequestKind.Conversation, "ses_bad", true, 3, 42, 16, "abc123");
        log.WriteClassify(Start, RequestKind.Conversation, "ses_good", true, 3, 42, 16, "abc123");

        string[] lines = System.Text.Encoding.UTF8.GetString(stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        await Assert.That(lines.Length).IsEqualTo(1);
        await Assert.That(JsonNode.Parse(lines[0])!.AsObject()["sessionId"]!.GetValue<string>()).IsEqualTo("ses_good");
    }

    [Test]
    public async Task A_failed_dispose_flush_leaves_no_fragment_for_the_next_entry()
    {
        RecordingStream stream = new() { FailFirstDispose = true };
        EvidenceLog log = new(true, "evidence.ndjson", _ => stream);

        log.WriteClassify(Start, RequestKind.Conversation, "ses_bad", true, 3, 42, 16, "abc123");
        log.WriteClassify(Start, RequestKind.Conversation, "ses_good", true, 3, 42, 16, "abc123");

        string[] lines = System.Text.Encoding.UTF8.GetString(stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        await Assert.That(lines.Length).IsEqualTo(1);
        await Assert.That(JsonNode.Parse(lines[0])!.AsObject()["sessionId"]!.GetValue<string>()).IsEqualTo("ses_good");
    }

    [Test]
    public async Task Relative_sink_path_resolves_against_the_config_directory_not_the_working_directory()
    {
        string directory = CreateTempDir();
        try
        {
            ServiceSettings settings = new() { LoggingEnabled = true, LogSinkPath = "evidence.ndjson" };
            EvidenceLog log = new(settings, directory);

            log.WriteClassify(Start, RequestKind.Conversation, "ses_123", true, 3, 42, 16, "abc123");

            string anchored = Path.Combine(directory, "evidence.ndjson");
            await Assert.That(File.Exists(anchored)).IsTrue();
            await Assert.That(ReadEntries(anchored).Length).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task No_message_content_or_raw_request_text_reaches_the_log()
    {
        const string SecretText = "TOP_SECRET_PROMPT_marker_4f21";
        const string SecretArgument = "TOP_SECRET_TOOL_ARGUMENT_marker_9b73";
        string directory = CreateTempDir();
        try
        {
            string path = Path.Combine(directory, "evidence.ndjson");
            ServiceSettings settings = new() { LoggingEnabled = true, LogSinkPath = path };
            EvidenceLog log = new(settings);
            SessionFlow flow = new(new PrefixTree(log: log), settings, log);
            JsonElement request = Parse(JsonSerializer.Serialize(new
            {
                messages = new object[]
                {
                    new { role = "system", content = SecretText },
                    new
                    {
                        role = "user",
                        content = SecretText,
                        tool_calls = new[]
                        {
                            new
                            {
                                id = "call-1",
                                type = "function",
                                function = new { name = "lookup", arguments = $"{{\"key\":\"{SecretArgument}\"}}" },
                            },
                        },
                    },
                },
                max_tokens = 16,
            }));

            ClassifyOutcome decision = flow.Classify(request, RequestKind.Conversation, Declared, Start);

            await Assert.That(decision.Forked).IsTrue();
            string output = File.ReadAllText(path);
            await Assert.That(output.Contains(SecretText, StringComparison.Ordinal)).IsFalse();
            await Assert.That(output.Contains(SecretArgument, StringComparison.Ordinal)).IsFalse();
            await Assert.That(output.Contains("\"content\"", StringComparison.Ordinal)).IsFalse();
            await Assert.That(output.Contains("tool_calls", StringComparison.Ordinal)).IsFalse();
            await Assert.That(output.Contains("lookup", StringComparison.Ordinal)).IsFalse();
            foreach (JsonObject entry in ReadEntries(path))
            {
                string[] allowed = entry.ContainsKey("kind") ? DecisionFields : TreeEventFields;
                foreach (string property in entry.Select(item => item.Key))
                {
                    await Assert.That(allowed.Contains(property, StringComparer.Ordinal)).IsTrue();
                }
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static JsonObject[] ReadEntries(string path) =>
        File.ReadAllLines(path).Select(line => JsonNode.Parse(line)!.AsObject()).ToArray();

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

    private sealed class RecordingStream : MemoryStream
    {
        public int WriteCalls { get; private set; }

        public int FlushCalls { get; private set; }

        public int DisposeCalls { get; private set; }

        public bool FailFirstWrite { get; init; }

        public bool FailFirstFlush { get; init; }

        public bool FailFirstDispose { get; init; }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            WriteCalls++;
            if (FailFirstWrite && WriteCalls == 1)
            {
                base.Write(buffer[..(buffer.Length / 2)]);
                throw new IOException("simulated partial write");
            }

            base.Write(buffer);
        }

        public override void Flush()
        {
            FlushCalls++;
            if (FailFirstFlush && FlushCalls == 1)
            {
                // Simulate part of the buffered record reaching the sink
                // before the flush fails.
                SetLength(Length / 2);
                throw new IOException("simulated flush failure");
            }

            base.Flush();
        }

        protected override void Dispose(bool disposing)
        {
            DisposeCalls++;
            if (FailFirstDispose && DisposeCalls == 1)
            {
                SetLength(Length / 2);
                throw new IOException("simulated dispose flush failure");
            }

            // The log disposes the sink after each entry. This double is
            // handed back for the next entry, so it stays open.
        }
    }

    private static string CreateTempDir()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"hshifter-sessionid-evidence-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
