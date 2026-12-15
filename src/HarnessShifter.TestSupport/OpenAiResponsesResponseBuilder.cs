using System.Buffers;
using System.Text;
using System.Text.Json;

namespace HarnessShifter.TestSupport;

/// <summary>Builds OpenAI Responses API responses for the test server.</summary>
public static class OpenAiResponsesResponseBuilder
{
    private const string ItemId = "item-stub";
    private const string ResponseId = "resp-stub";

    /// <summary>Builds a completed response JSON body with one output text item.</summary>
    public static string BuildJson(string model, string content)
    {
        ArrayBufferWriter<byte> buffer = new ArrayBufferWriter<byte>();
        using (Utf8JsonWriter writer = new Utf8JsonWriter(buffer))
        {
            WriteResponse(writer, model, content, "completed");
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Builds a response SSE stream with created, output item added, content
    /// part added, text delta, text/part/item done, and completed events.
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

        Action<Utf8JsonWriter> writeResponse = writer => WriteResponse(writer, model, null, "in_progress");

        string created = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("type", "response.created");
            writer.WritePropertyName("response");
            writeResponse(writer);
            writer.WriteEndObject();
        });

        string outputItemAdded = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("type", "response.output_item.added");
            writer.WriteNumber("output_index", 0);
            writer.WritePropertyName("item");
            WriteOutputItem(writer, null, "in_progress");
            writer.WriteEndObject();
        });

        string contentPartAdded = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("type", "response.content_part.added");
            writer.WriteString("item_id", ItemId);
            writer.WriteNumber("output_index", 0);
            writer.WriteNumber("content_index", 0);
            writer.WriteStartObject("part");
            writer.WriteString("type", "output_text");
            writer.WriteString("text", string.Empty);
            writer.WriteStartArray("annotations");
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        });

        string delta = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("type", "response.output_text.delta");
            writer.WriteString("delta", content);
            writer.WriteString("item_id", ItemId);
            writer.WriteNumber("output_index", 0);
            writer.WriteNumber("content_index", 0);
            writer.WriteEndObject();
        });

        string outputTextDone = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("type", "response.output_text.done");
            writer.WriteString("text", content);
            writer.WriteString("item_id", ItemId);
            writer.WriteNumber("output_index", 0);
            writer.WriteNumber("content_index", 0);
            writer.WriteEndObject();
        });

        string contentPartDone = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("type", "response.content_part.done");
            writer.WriteString("item_id", ItemId);
            writer.WriteNumber("output_index", 0);
            writer.WriteNumber("content_index", 0);
            writer.WriteStartObject("part");
            writer.WriteString("type", "output_text");
            writer.WriteString("text", content);
            writer.WriteStartArray("annotations");
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        });

        string outputItemDone = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("type", "response.output_item.done");
            writer.WriteNumber("output_index", 0);
            writer.WritePropertyName("item");
            WriteOutputItem(writer, content, "completed");
            writer.WriteEndObject();
        });

        string completed = Render(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("type", "response.completed");
            writer.WritePropertyName("response");
            WriteResponse(writer, model, content, "completed");
            writer.WriteEndObject();
        });

        return $"event: response.created\ndata: {created}\n\n"
            + $"event: response.output_item.added\ndata: {outputItemAdded}\n\n"
            + $"event: response.content_part.added\ndata: {contentPartAdded}\n\n"
            + $"event: response.output_text.delta\ndata: {delta}\n\n"
            + $"event: response.output_text.done\ndata: {outputTextDone}\n\n"
            + $"event: response.content_part.done\ndata: {contentPartDone}\n\n"
            + $"event: response.output_item.done\ndata: {outputItemDone}\n\n"
            + $"event: response.completed\ndata: {completed}\n\n";
    }

    private static void WriteResponse(Utf8JsonWriter writer, string model, string? content, string status)
    {
        writer.WriteStartObject();
        writer.WriteString("id", ResponseId);
        writer.WriteString("object", "response");
        writer.WriteString("model", model);
        writer.WriteString("status", status);
        writer.WriteStartArray("output");
        if (content is not null)
        {
            WriteOutputItem(writer, content, status);
        }

        writer.WriteEndArray();
        writer.WriteStartObject("usage");
        writer.WriteNumber("input_tokens", 0);
        writer.WriteNumber("output_tokens", 0);
        writer.WriteNumber("total_tokens", 0);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteOutputItem(Utf8JsonWriter writer, string? content, string status)
    {
        writer.WriteStartObject();
        writer.WriteString("id", ItemId);
        writer.WriteString("type", "message");
        writer.WriteString("status", status);
        writer.WriteString("role", "assistant");
        writer.WriteStartArray("content");
        if (content is not null)
        {
            writer.WriteStartObject();
            writer.WriteString("type", "output_text");
            writer.WriteString("text", content);
            writer.WriteStartArray("annotations");
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
