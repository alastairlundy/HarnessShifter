namespace HarnessShifter.Core.Configuration;

public sealed record CliArgumentAction(string Argument, string Value) : ConfigurationAction;
