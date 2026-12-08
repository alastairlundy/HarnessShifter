namespace HarnessShifter.Core.Update.Abstractions;

public interface IUpdateChecker
{
    /// <summary>This build's version, for the CLI's report lines.</summary>
    string CurrentVersion { get; }

    /// <summary>
    /// Runs one check. <paramref name="force"/> skips the cooldown window;
    /// without it a check inside the window returns
    /// <see cref="UpdateCheckOutcome.CooldownActive"/> with the time left and
    /// never touches the network.
    /// </summary>
    Task<UpdateCheckResult> CheckAsync(bool force, CancellationToken cancellationToken = default);
}