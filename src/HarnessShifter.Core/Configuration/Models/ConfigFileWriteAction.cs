namespace HarnessShifter.Core.Configuration;

public sealed record ConfigFileWriteAction(string TargetPath, string Content) : ConfigurationAction;
