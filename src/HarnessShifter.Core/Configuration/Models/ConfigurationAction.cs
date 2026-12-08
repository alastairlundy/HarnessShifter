namespace HarnessShifter.Core.Configuration;

// The closed family is exactly the two variants in CliArgumentAction.cs and
// ConfigFileWriteAction.cs.
// Harness env-var configuration is declared on LaunchPlan.Process.EnvironmentVariables,
// not as an action: it goes on the spawned process and needs no undo.
public abstract record ConfigurationAction;
