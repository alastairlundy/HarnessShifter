/*
    HarnessShifter - Copyright (c) Alastair Lundy 2026
    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at https://mozilla.org/MPL/2.0/.
*/

using HarnessShifter.Cli.Wizard.Abstractions;
using HarnessShifter.Cli.Wizard.Models;
using HarnessShifter.Core.Launch.Abstractions;

namespace HarnessShifter.Cli.Input;

/// <summary>
/// An <see cref="IConfirmationPrompt"/> that collects the answer through the
/// wizard's Yes/No selection TUI instead of a line of typed text. The caller
/// decides whether a question can be asked at all (the terminal gate and the
/// <c>--yes</c> bypass); this seam only renders the two choices and maps the
/// selection back to the interface's boolean answer.
/// </summary>
public sealed class ChoiceConfirmationPrompt : IConfirmationPrompt
{
    private readonly IConsoleAbstraction _console;

    public ChoiceConfirmationPrompt(IConsoleAbstraction console)
    {
        _console = console;
    }

    /// <inheritdoc />
    public async Task<bool> ConfirmAsync(string message, CancellationToken cancellationToken = default)
    {
        List<ConsoleChoice> choices = [new("Yes"), new("No")];

        string answer = await _console.PromptChoiceAsync(message, choices, cancellationToken)
            .ConfigureAwait(true);

        return string.Equals(answer, "Yes", StringComparison.OrdinalIgnoreCase);
    }
}
