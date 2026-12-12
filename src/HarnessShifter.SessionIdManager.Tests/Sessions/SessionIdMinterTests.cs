using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.SessionIdManager.Tests.Sessions;

/// <summary>
/// Every minted identifier has the fixed prefix and section alphabets. The
/// sampled run also catches a minter that varies only part of the tail.
/// </summary>
public class SessionIdMinterTests
{
    private const string HexAlphabet = "0123456789abcdef";
    private const string Base62Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    [Test]
    public async Task Minted_identifiers_have_the_exact_section_layout()
    {
        const int sampleCount = 500;

        for (int i = 0; i < sampleCount; i++)
        {
            string identifier = SessionIdMinter.Mint();

            await Assert.That(identifier.Length).IsEqualTo(30);
            await Assert.That(identifier.StartsWith("ses_", StringComparison.Ordinal)).IsTrue();

            for (int position = 4; position < 16; position++)
            {
                await Assert.That(HexAlphabet.Contains(identifier[position])).IsTrue();
            }

            for (int position = 16; position < 30; position++)
            {
                await Assert.That(Base62Alphabet.Contains(identifier[position])).IsTrue();
            }
        }
    }

    [Test]
    public async Task Sampled_identifiers_do_not_repeat()
    {
        HashSet<string> identifiers = new(StringComparer.Ordinal);
        for (int i = 0; i < 200; i++)
        {
            identifiers.Add(SessionIdMinter.Mint());
        }

        await Assert.That(identifiers.Count).IsEqualTo(200);
    }
}
