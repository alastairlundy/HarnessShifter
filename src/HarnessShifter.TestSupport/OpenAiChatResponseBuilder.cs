using System.Buffers;
using System.Text;
using System.Text.Json;

namespace HarnessShifter.TestSupport;

/// <summary>Builds OpenAI chat completions responses for the test server.</summary>
public static class OpenAiChatResponseBuilder
{
    /// <summary>Builds a chat completion JSON body with one assistant message.</summary>
    public static string BuildJson(string model, string content)
    {
        ArrayBufferWriter<byte> buffer = new ArrayBufferWriter<byte>();
        using (Utf8JsonWriter writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("id", "chatcmpl-stub");
            writer.WriteString("object", "chat.completion");
            writer.WriteString("model", model);
            writer.WriteStartArray("choices");
            writer.WriteStartObject();
            writer.WriteNumber("index", 0);
            writer.WriteStartObject("message");
            writer.WriteString("role", "assistant");
            writer.WriteString("content", content);
            writer.WriteEndObject();
            writer.WriteString("finish_reason", "stop");
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteStartObject("usage");
            writer.WriteNumber("prompt_tokens", 0);
            writer.WriteNumber("completion_tokens", 0);
            writer.WriteNumber("total_tokens", 0);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Builds a one-chunk chat completion SSE stream with a <c>stop</c> finish
    /// reason, ending with the [DONE] marker.
    /// </summary>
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

        string chunk = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("id", "chatcmpl-stub");
            writer.WriteString("object", "chat.completion.chunk");
            writer.WriteString("model", model);
            writer.WriteStartArray("choices");
            writer.WriteStartObject();
            writer.WriteNumber("index", 0);
            writer.WriteStartObject("delta");
            writer.WriteString("role", "assistant");
            writer.WriteString("content", content);
            writer.WriteEndObject();
            writer.WriteString("finish_reason", "stop");
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        });

        return $"data: {chunk}\n\ndata: [DONE]\n\n";
    }
}
