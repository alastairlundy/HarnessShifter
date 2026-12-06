using System.Text.Json.Serialization;

namespace HarnessShifter.Launcher.Core.Providers;

/// <summary>
/// Wire protocol of a provider. Settings store the lowercase name on each
/// member through <see cref="ProtocolKindConverter"/>, which also reads the
/// old numeric ordinals and accepts any casing.
/// </summary>
[JsonConverter(typeof(ProtocolKindConverter))]
public enum ProtocolKind
{
    OpenAiChat,

    OpenAiResponses,

    Anthropic,
}
