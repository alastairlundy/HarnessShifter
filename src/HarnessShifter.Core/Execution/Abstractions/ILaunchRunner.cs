namespace HarnessShifter.Core.Execution.Abstractions;

public interface ILaunchRunner
{
    /// <summary>
    /// Runs the plan's process to exit with no timeout. The wait's upper bound
    /// is the application exiting on its own or the caller cancelling, never a
    /// clock. Output is buffered and echoed when the child exits, so this
    /// member works without a terminal. Start failures and wait faults throw;
    /// the flow folds them into a launch outcome.
    /// </summary>
    Task<int> RunWithoutTimeoutAsync(Launch.LaunchPlan plan, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs the plan's process as an interactive terminal session: the child
    /// inherits this process's own standard handles (no output redirection)
    /// and the wait carries no timeout - the session lasts as long as the
    /// user works in it. Unlike <see cref="RunWithoutTimeoutAsync"/>, output is never
    /// captured to echo later; it flows straight to the terminal this
    /// process was started from, which is exactly why the flow only
    /// dispatches here after its terminal gate has confirmed there is a
    /// terminal on the other end. Start failures and wait faults throw; the
    /// flow folds them into a launch outcome.
    /// </summary>
    Task<int> RunInteractiveAsync(Launch.LaunchPlan plan, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts the plan's process detached and returns its process id without
    /// waiting for it to exit - the counterpart to <see cref="RunWithoutTimeoutAsync"/>,
    /// which blocks on the child and returns its exit code. There is deliberately
    /// no cancellation token. A detached start is not cancelable, and the
    /// synchronous library call it wraps takes none. Start failures throw; the
    /// flow folds them into a launch outcome.
    /// </summary>
    int Handoff(Launch.LaunchPlan plan);
}
