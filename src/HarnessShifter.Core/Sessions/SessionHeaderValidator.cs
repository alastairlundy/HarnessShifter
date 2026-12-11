namespace HarnessShifter.Core.Sessions;

/// <summary>
/// The single definition of a usable session header name: an RFC 9110
/// <c>token</c> (field-name), which is what an HTTP header name must be.
/// Both the <c>config set</c> write path and the launch path check through
/// here, so a hand-edited settings file carrying an invalid name is treated
/// the same as one typed at the CLI.
/// </summary>
internal static class SessionHeaderValidator
{
    private const string TokenSpecials = "!#$%&'*+-.^_`|~";

    public static bool IsValid(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (char character in value)
        {
            bool isLetterOrDigit =
                character is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9');
            if (!isLetterOrDigit && !TokenSpecials.Contains(character))
            {
                return false;
            }
        }

        return true;
    }
}
