using System.Buffers;
using System.Text;
using System.Text.Json;

namespace HarnessShifter.TestSupport;

/// <summary>Builds OpenAI Responses API responses for the test server.</summary>
public static class OpenAiResponsesResponseBuilder
{
    /// <summary>Builds a completed response JSON body with one output text item.</summary>
    public static string BuildJson(string model, string content)
    {
        ArrayBufferWriter<byte> buffer = new ArrayBufferWriter<byte>();
        using (Utf8JsonWriter writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("id", "resp-stub");
            writer.WriteString("object", "response");
            writer.WriteString("model", model);
            writer.WriteString("status", "completed");
            writer.WriteStartArray("output");
            writer.WriteStartObject();
            writer.WriteString("role", "assistant");
            writer.WriteStartArray("content");
            writer.WriteStartObject();
            writer.WriteString("type", "output_text");
            writer.WriteString("text", content);
            writer.WriteStartArray("annotations");
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteStartObject("usage");
            writer.WriteNumber("input_tokens", 0);
            writer.WriteNumber("output_tokens", 0);
            writer.WriteNumber("total_tokens", 0);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Builds a response SSE stream with created, delta, and completed events.</summary>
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

        Action<Utf8JsonWriter> writeResponse = writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("id", "resp-stub");
            writer.WriteString("object", "response");
            writer.WriteString("model", model);
            writer.WriteString("status", "completed");
            writer.WriteStartArray("output");
            writer.WriteEndArray();
            writer.WriteEndObject();
        };

        string created = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("type", "response.created");
            writer.WritePropertyName("response");
            writeResponse(writer);
            writer.WriteEndObject();
        });

        string delta = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("type", "output_text.delta");
            writer.WriteString("delta", content);
            writer.WriteString("item_id", "item-stub");
            writer.WriteNumber("output_index", 0);
            writer.WriteNumber("content_index", 0);
            writer.WriteEndObject();
        });

        string completed = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("type", "response.completed");
            writer.WritePropertyName("response");
            writeResponse(writer);
            writer.WriteEndObject();
        });

        return $"event: response.created\ndata: {created}\n\n"
            + $"event: output_text.delta\ndata: {delta}\n\n"
            + $"event: response.completed\ndata: {completed}\n\n";
    }
}
