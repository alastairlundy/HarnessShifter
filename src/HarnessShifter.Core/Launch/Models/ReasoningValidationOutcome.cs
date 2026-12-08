namespace HarnessShifter.Core.Launch;

/// <summary>
/// The three results a reasoning-level check can produce: a closed family
/// of exactly <see cref="Accepted"/>, <see cref="Warned"/>, and
/// <see cref="Refused"/>, so the caller's pattern match is exhaustive and a
/// level that cannot be proven wrong can never silently become a refusal.
/// <see cref="Warned"/> and <see cref="Refused"/> carry only the text the
/// caller prints; the caller owns the warning prefix and the exit code.
/// </summary>
public abstract record ReasoningValidationOutcome
{
    /// <summary>The level is known-good for this harness and model; launch with it.</summary>
    public sealed record Accepted : ReasoningValidationOutcome;

    /// <summary>The level could not be proven valid; print the message and launch anyway.</summary>
    public sealed record Warned(string Message) : ReasoningValidationOutcome;

    /// <summary>The level was proven wrong; print the message and do not launch.</summary>
    public sealed record Refused(string Message) : ReasoningValidationOutcome;
}
