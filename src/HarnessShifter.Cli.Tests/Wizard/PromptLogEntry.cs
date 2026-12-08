using HarnessShifter.Cli.Wizard.Models;

namespace HarnessShifter.Cli.Tests.Wizard;

public sealed record PromptLogEntry(
    string Title,
    IReadOnlyList<ConsoleChoice> Choices);
