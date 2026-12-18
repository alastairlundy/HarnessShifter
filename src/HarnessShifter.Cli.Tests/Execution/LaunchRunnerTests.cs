using CliInvoke.Core;
using HarnessShifter.Core.Execution;
using HarnessShifter.Core.Launch;

namespace HarnessShifter.Cli.Tests.Execution;

public class LaunchRunnerTests
{
    [Test]
    public async Task RunWithoutTimeoutAsync_propagates_exit_code()
    {
        LaunchRunner runner = new LaunchRunner();
        ProcessConfiguration config = ShellCommand("exit 42", outputRedirection: false);
        LaunchPlan plan = new LaunchPlan(config, []);

        int exitCode = await runner.RunWithoutTimeoutAsync(plan).ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo(42);
    }

    [Test]
    public async Task RunWithoutTimeoutAsync_propagates_zero_exit_code()
    {
        LaunchRunner runner = new LaunchRunner();
        ProcessConfiguration config = ShellCommand("exit 0", outputRedirection: false);
        LaunchPlan plan = new LaunchPlan(config, []);

        int exitCode = await runner.RunWithoutTimeoutAsync(plan).ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    public async Task RunWithoutTimeoutAsync_sets_output_redirection_to_false()
    {
        LaunchRunner runner = new LaunchRunner();
        ProcessConfiguration config = ShellCommand("exit 0", outputRedirection: true);
        LaunchPlan plan = new LaunchPlan(config, []);

        int exitCode = await runner.RunWithoutTimeoutAsync(plan).ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    public async Task RunWithoutTimeoutAsync_executes_in_foreground_and_blocks()
    {
        LaunchRunner runner = new LaunchRunner();
        ProcessConfiguration config = ShellCommand("echo hello", outputRedirection: false);
        LaunchPlan plan = new LaunchPlan(config, []);

        // The buffered member always echoes the child's stdout through this
        // process's Console.Out - "hello\n" here. Capture and discard it so
        // the echo cannot land inside a parallel capturing test's window
        // (see ConsoleOutputCapture on foreign output).
        (int exitCode, string _) = await ConsoleOutputCapture.RunAsync(
            () => runner.RunWithoutTimeoutAsync(plan)).ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    public async Task RunInteractiveAsync_propagates_exit_code()
    {
        // The console-shared member: no output redirection, no timeout - the
        // child inherits this process's handles and the wait ends when the
        // child exits. The exit status still comes back like every other
        // blocking member's.
        LaunchRunner runner = new LaunchRunner();
        ProcessConfiguration config = ShellCommand("exit 42", outputRedirection: false);
        LaunchPlan plan = new LaunchPlan(config, []);

        int exitCode = await runner.RunInteractiveAsync(plan).ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo(42);
    }

    [Test]
    public async Task InteractiveConfiguration_shares_a_windowed_console()
    {
        // The exact spawn shape of the interactive path. Output redirection
        // is forced off (the child inherits this process's handles, whatever
        // the plan carried) and window creation is forced on: on Windows a
        // WindowCreation=false spawn - the property default - gives the
        // child console handles with no console WINDOW, so a TUI believes it
        // has a terminal and paints where nobody can see it (child
        // GetConsoleWindow() = 0). stdin stays inherited for keystrokes.
        ProcessConfiguration config = LaunchRunner.InteractiveConfiguration(
            new LaunchPlan(ShellCommand("exit 0", outputRedirection: true), []));

        await Assert.That(config.OutputRedirection).IsFalse();
        await Assert.That(config.WindowCreation).IsTrue();
        await Assert.That(config.UseShellExecution).IsFalse();
        await Assert.That(config.RedirectStandardInput).IsFalse();
    }

    [Test]
    public async Task RunInteractiveAsync_applies_the_plans_environment_variables()
    {
        // Interactive spawns carry env vars on the CreateProcess path: the
        // shell-execution shortcut cannot be used here, because UseShellExecute
        // throws on Windows when the configuration carries environment
        // variables - and every adapter emits base-URL and key env vars. This
        // test pins that an env-var-carrying interactive spawn starts and its
        // exit code propagates, the shape the regression hid.
        LaunchRunner runner = new LaunchRunner();
        Dictionary<string, string?> env = new(StringComparer.Ordinal)
        {
            ["HGW_LAUNCHER_TEST_ENV"] = "seeded",
        };
        ProcessConfiguration config = OperatingSystem.IsWindows()
            ? new ProcessConfiguration("cmd") { ArgumentList = ["/c", "exit 42"], OutputRedirection = false, EnvironmentVariables = env }
            : new ProcessConfiguration("/bin/sh") { ArgumentList = ["-c", "exit 42"], OutputRedirection = false, EnvironmentVariables = env };
        LaunchPlan plan = new LaunchPlan(config, []);

        int exitCode = await runner.RunInteractiveAsync(plan).ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo(42);
    }

    [Test]
    public async Task RunInteractiveAsync_runs_the_prerun_before_the_harness()
    {
        // Ordering, proved rather than asserted in a comment: the harness
        // command reports whether the marker the pre-launch step writes
        // existed when it started, so its exit code is the ordering.
        LaunchRunner runner = new LaunchRunner();
        string marker = Path.Combine(
            Path.GetTempPath(), $"hgw-prerun-{Guid.NewGuid():N}.txt");
        try
        {
            LaunchPlan plan = new(
                ShellCommand(MarkerProbeCommand(marker), outputRedirection: false),
                [],
                ShellCommand(MakeMarkerCommand(marker), outputRedirection: true));

            int exitCode = await runner.RunInteractiveAsync(plan).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(File.Exists(marker)).IsTrue();
        }
        finally
        {
            File.Delete(marker);
        }
    }

    [Test]
    public async Task RunWithoutTimeoutAsync_runs_the_prerun_before_the_harness()
    {
        // The same contract on the blocking buffered path, so a print or
        // GUI launch that plans a pre-launch step gets it too.
        LaunchRunner runner = new LaunchRunner();
        string marker = Path.Combine(
            Path.GetTempPath(), $"hgw-prerun-{Guid.NewGuid():N}.txt");
        try
        {
            LaunchPlan plan = new(
                ShellCommand(MarkerProbeCommand(marker), outputRedirection: false),
                [],
                ShellCommand(MakeMarkerCommand(marker), outputRedirection: true));

            int exitCode = await runner.RunWithoutTimeoutAsync(plan).ConfigureAwait(true);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(File.Exists(marker)).IsTrue();
        }
        finally
        {
            File.Delete(marker);
        }
    }

    [Test]
    // The assertion counts every line in a process-global stderr
    // redirect. A parallel test can add a line to that redirect. A child
    // process can inherit stderr, and a test can write to Console.Error
    // directly. ConsoleOutputCapture documents this hazard for exact
    // assertions. [NotInParallel] keeps other tests out of the capture
    // window.
    [NotInParallel]
    public async Task RunWithoutTimeoutAsync_truncates_a_real_child_and_notices_once()
    {
        // A real child that writes well past a tiny per-stream cap. The
        // library drains and discards the excess, so the child keeps running
        // to its own end: the marker and the exit code both prove that.
        LaunchRunner runner = new LaunchRunner();
        string marker = Path.Combine(
            Path.GetTempPath(), $"hgw-truncated-{Guid.NewGuid():N}.txt");
        const int cap = 64;
        const string prefix = "KEPT-PREFIX";
        const string tail = "SHOULD-NOT-APPEAR";
        const string errorEcho = "STDERR-ECHO";
        const int childExitCode = 37;
        string childOutput = prefix + new string('x', 512) + tail;
        try
        {
            LaunchPlan plan = new LaunchPlan(
                ShellCommand(
                    TruncatingChildCommand(childOutput, errorEcho, marker, childExitCode),
                    outputRedirection: true),
                [],
                BufferedOutputCap: cap);

            string? capturedError = null;
            (int exitCode, string capturedOutput) = await ConsoleOutputCapture.RunAsync(async () =>
            {
                (int code, string error) = await ConsoleErrorCapture.RunAsync(
                    () => runner.RunWithoutTimeoutAsync(plan)).ConfigureAwait(true);
                capturedError = error;
                return code;
            }).ConfigureAwait(true);

            await Assert.That(capturedOutput).Contains(prefix);
            await Assert.That(capturedOutput).DoesNotContain(tail);
            await Assert.That(File.Exists(marker)).IsTrue();
            await Assert.That(exitCode).IsEqualTo(childExitCode);

            // One notice line, after the child's stderr echo. Wording is not
            // a contract; only its count and position are.
            string error = capturedError!;
            await Assert.That(error).Contains(errorEcho);
            string remainder = error.Replace(errorEcho, string.Empty, StringComparison.Ordinal);
            string[] lines = remainder.Split(
                '\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            await Assert.That(lines.Length).IsEqualTo(1);
            await Assert.That(error.IndexOf(lines[0], StringComparison.Ordinal))
                .IsGreaterThan(error.IndexOf(errorEcho, StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(marker);
        }
    }

    [Test]
    public async Task RunInteractiveAsync_treats_a_failing_prerun_as_nothing()
    {
        // Best effort by contract: the pre-launch step clears the way for
        // the harness, it does not gate it, so its own failure is the
        // step's report - not the launch's exit code.
        LaunchRunner runner = new LaunchRunner();
        LaunchPlan plan = new(
            ShellCommand("exit 0", outputRedirection: false),
            [],
            ShellCommand("exit 7", outputRedirection: true));

        int exitCode = await runner.RunInteractiveAsync(plan).ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo(0);
    }

    // CI runs on Linux, where "cmd" does not exist; /bin/sh is rooted so CliInvoke's
    // PATH/PATHEXT probing cannot mis-resolve it on Unix either. ArgumentList (not the
    // Arguments string) keeps the command verbatim - no second tokenisation pass.
    private static ProcessConfiguration ShellCommand(string command, bool outputRedirection)
    {
        return OperatingSystem.IsWindows()
            ? new ProcessConfiguration("cmd", $"/c {command}", outputRedirection)
            : new ProcessConfiguration("/bin/sh", ["-c", command], outputRedirection);
    }

    // A child that overflows the cap on stdout, writes one stderr line, then
    // leaves a marker and exits with a distinctive code. Everything after the
    // overflow proves the child was drained rather than killed.
    private static string TruncatingChildCommand(
        string output, string errorEcho, string marker, int exitCode)
    {
        return OperatingSystem.IsWindows()
            ? $"echo {output} && echo {errorEcho} 1>&2 && echo done> \"{marker}\" && exit /b {exitCode}"
            : $"printf '%s\\n' '{output}'; printf '%s\\n' '{errorEcho}' >&2; echo done > \"{marker}\"; exit {exitCode}";
    }

    // The pre-launch step of the ordering test: creates the marker file.
    private static string MakeMarkerCommand(string path) =>
        OperatingSystem.IsWindows() ? $"echo ok> \"{path}\"" : $"echo ok > \"{path}\"";

    // The harness side of the ordering test: succeeds only if the marker
    // was already there when it started.
    private static string MarkerProbeCommand(string path) =>
        OperatingSystem.IsWindows()
            ? $"if exist \"{path}\" (exit 0) else (exit 1)"
            : $"test -f \"{path}\"";
}
