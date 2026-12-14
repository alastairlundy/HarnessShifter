using System.Buffers;
using System.Text;
using System.Text.Json;

namespace HarnessShifter.TestSupport;

/// <summary>Builds Anthropic Messages responses for the test server.</summary>
public static class AnthropicResponseBuilder
{
    /// <summary>Builds a Messages JSON body with one text content block.</summary>
    public static string BuildJson(string model, string content)
    {
        ArrayBufferWriter<byte> buffer = new ArrayBufferWriter<byte>();
        using (Utf8JsonWriter writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("id", "msg-stub");
            writer.WriteString("type", "message");
            writer.WriteString("role", "assistant");
            writer.WriteString("model", model);
            writer.WriteStartArray("content");
            writer.WriteStartObject();
            writer.WriteString("type", "text");
            writer.WriteString("text", content);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteString("stop_reason", "end_turn");
            writer.WriteStartObject("usage");
            writer.WriteNumber("input_tokens", 0);
            writer.WriteNumber("output_tokens", 0);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Builds a Messages SSE stream with message start, content delta, and message stop events.</summary>
    public static string BuildStream(string model, string content)
    {
        static string Render(Action<Utf8JsonWriter> write)
        {
            ArrayBufferWriter<byte> buffer = new ArrayBufferWriter<byte>();
            using (Utf8JsonWriter writer = new Utf8JsonWriter(buffer))
            {
                write(writer);
            }

            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }

        Action<Utf8JsonWriter> writeMessage = writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("id", "msg-stub");
            writer.WriteString("type", "message");
            writer.WriteString("role", "assistant");
            writer.WriteString("model", model);
            writer.WriteStartArray("content");
            writer.WriteEndArray();
            writer.WriteStartObject("usage");
            writer.WriteNumber("input_tokens", 0);
            writer.WriteNumber("output_tokens", 0);
            writer.WriteEndObject();
            writer.WriteEndObject();
        };

        string messageStart = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("type", "message_start");
            writer.WritePropertyName("message");
            writeMessage(writer);
            writer.WriteEndObject();
        });

        string contentBlockDelta = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("type", "content_block_delta");
            writer.WriteNumber("index", 0);
            writer.WriteStartObject("delta");
            writer.WriteString("type", "text_delta");
            writer.WriteString("text", content);
            writer.WriteEndObject();
            writer.WriteEndObject();
        });

        string messageStop = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("type", "message_stop");
            writer.WriteEndObject();
        });

        return $"event: message_start\ndata: {messageStart}\n\n"
            + $"event: content_block_delta\ndata: {contentBlockDelta}\n\n"
            + $"event: message_stop\ndata: {messageStop}\n\n";
    }
}
