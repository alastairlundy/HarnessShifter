namespace HarnessShifter.SessionIdManager.Core.Sessions;

/// <summary>
/// Mints identifiers shaped as <c>ses_</c>, 12 lowercase hex characters, and
/// 14 base62 characters. Characters come from <see cref="Random.Shared"/>.
/// Identifiers resist collisions within one process and carry no cryptographic
/// guarantee.
/// </summary>
public static class SessionIdMinter
{
    private const string Prefix = "ses_";
    private const string HexAlphabet = "0123456789abcdef";
    private const string Base62Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    private const int HexLength = 12;
    private const int Base62Length = 14;
    private const int PrefixLength = 4;

    /// <summary>Mints one identifier.</summary>
    public static string Mint()
    {
        Span<char> identifier = stackalloc char[PrefixLength + HexLength + Base62Length];
        Prefix.AsSpan().CopyTo(identifier);

        Span<char> tail = identifier[PrefixLength..];
        for (int i = 0; i < HexLength; i++)
        {
            tail[i] = HexAlphabet[Random.Shared.Next(HexAlphabet.Length)];
        }

        for (int i = HexLength; i < tail.Length; i++)
        {
            tail[i] = Base62Alphabet[Random.Shared.Next(Base62Alphabet.Length)];
        }

        return new string(identifier);
    }
}
