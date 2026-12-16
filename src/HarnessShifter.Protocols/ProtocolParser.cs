namespace HarnessShifter.Protocols;

/// <summary>
/// The one mapping between protocol names and <see cref="ProtocolKind"/>.
/// Names match without regard to case, and <see cref="Names"/> lists them in
/// enum order.
/// </summary>
public static class ProtocolParser
{
    /// <summary>
    /// The accepted protocol names in enum order.
    /// </summary>
    public static IReadOnlyList<string> Names { get; } =
        ["openai-chat", "openai-responses", "anthropic"];

    /// <summary>
    /// Returns the kind with the given name, or null when the name is not one
    /// of <see cref="Names"/>. Casing does not affect the match.
    /// </summary>
    public static ProtocolKind? TryParse(string? value)
    {
        for (int index = 0; index < Names.Count; index++)
        {
            if (string.Equals(value, Names[index], StringComparison.OrdinalIgnoreCase))
            {
                return (ProtocolKind)index;
            }
        }

        return null;
    }

    /// <summary>
    /// Reports whether <paramref name="value"/> is one of <see cref="Names"/>.
    /// </summary>
    public static bool IsValid(string? value) => TryParse(value) is not null;

    /// <summary>
    /// Returns the lowercase name of <paramref name="protocol"/>.
    /// </summary>
    public static string Name(ProtocolKind protocol) => protocol switch
    {
        ProtocolKind.OpenAiChat => Names[0],
        ProtocolKind.OpenAiResponses => Names[1],
        ProtocolKind.Anthropic => Names[2],
        _ => protocol.ToString(),
    };
}
