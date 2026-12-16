using System.Text.Json.Serialization;

namespace HarnessShifter.Protocols;

/// <summary>
/// Wire protocol of a provider. Settings store the lowercase name on each
/// member through <see cref="ProtocolKindConverter"/>.
/// </summary>
[JsonConverter(typeof(ProtocolKindConverter))]
public enum ProtocolKind
{
    OpenAiChat,

    OpenAiResponses,

    Anthropic,
}
