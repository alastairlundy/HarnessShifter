using HarnessShifter.Core.Launch.Abstractions;

namespace HarnessShifter.Cli.Tests.Fakes;

/// <summary>
/// Scripted confirmation prompt for flow tests: returns a fixed answer,
/// records every question it was asked, and never touches the real console.
/// </summary>
public sealed class FakeConfirmationPrompt : IConfirmationPrompt
{
    private readonly bool _confirmed;
    private readonly List<string> _promptedMessages = [];

    /// <param name="confirmed">The answer to give every question.</param>
    public FakeConfirmationPrompt(bool confirmed = false)
    {
        _confirmed = confirmed;
    }

    /// <summary>Every question presented, in order.</summary>
    public IReadOnlyList<string> PromptedMessages => _promptedMessages;

    /// <inheritdoc />
    public Task<bool> ConfirmAsync(string message, CancellationToken cancellationToken = default)
    {
        _promptedMessages.Add(message);
        return Task.FromResult(_confirmed);
    }
}
