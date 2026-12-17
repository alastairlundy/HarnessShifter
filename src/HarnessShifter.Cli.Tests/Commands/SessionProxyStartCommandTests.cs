using System.CommandLine;
using CliInvoke.Core;
using HarnessShifter.Cli.Commands;
using HarnessShifter.Cli.Models;
using HarnessShifter.Core.Sessions;

namespace HarnessShifter.Cli.Tests.Commands;

public class SessionProxyStartCommandTests
{
    private const string Target = "https://api.example.com/v1";

    [Test]
    public async Task Start_requires_all_three_options()
    {
        SessionProxyStartCommand command = new(
            processStarter: _ => 1,
            portAllocator: () => 43210,
            waitForExit: (_, _) => Task.CompletedTask);

        (int exitCode, string error) = await InvokeAsync(command).ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
        await Assert.That(error).Contains("--endpoint");
        await Assert.That(error).Contains("--protocol");
        await Assert.That(error).Contains("--header");
    }

    [Test]
    public async Task Start_rejects_an_unknown_protocol()
    {
        SessionProxyStartCommand command = new(
            processStarter: _ => 1,
            portAllocator: () => 43210,
            waitForExit: (_, _) => Task.CompletedTask);

        (int exitCode, string error) = await InvokeAsync(
            command, "--endpoint", Target, "--protocol", "nope", "--header", "X-Session-Id")
            .ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
        await Assert.That(error).Contains("Invalid protocol 'nope'");
    }

    [Test]
    public async Task Start_rejects_an_endpoint_the_proxy_would_refuse()
    {
        SessionProxyStartCommand command = new(
            processStarter: _ => 1,
            portAllocator: () => 43210,
            waitForExit: (_, _) => Task.CompletedTask);

        (int exitCode, string error) = await InvokeAsync(
            command, "--endpoint", "ftp://api.example.com/v1", "--protocol", "openai-chat",
            "--header", "X-Session-Id").ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
        await Assert.That(error).Contains("Invalid endpoint");
    }

    [Test]
    public async Task Start_accepts_an_endpoint_with_a_query_verbatim()
    {
        const string endpoint = "https://api.example.com/v1?api-version=2024-01-01";
        ProcessConfiguration? started = null;
        SessionProxyStartCommand command = new(
            processStarter: configuration =>
            {
                started = configuration;
                return 4242;
            },
            portAllocator: () => 43210,
            waitForExit: (_, _) => Task.CompletedTask);

        (int exitCode, string error) = await InvokeAsync(
            command, "--endpoint", endpoint, "--protocol", "openai-chat", "--header", "X-Session-Id")
            .ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.Ok);
        await Assert.That(error).DoesNotContain("Invalid endpoint", StringComparison.Ordinal);
        string commandLine = started!.Arguments + " " + string.Join(' ', started.ArgumentList);
        await Assert.That(commandLine).Contains(endpoint, StringComparison.Ordinal);
    }

    [Test]
    public async Task Start_rejects_a_header_that_is_not_a_token()
    {
        SessionProxyStartCommand command = new(
            processStarter: _ => 1,
            portAllocator: () => 43210,
            waitForExit: (_, _) => Task.CompletedTask);

        (int exitCode, string error) = await InvokeAsync(
            command, "--endpoint", Target, "--protocol", "openai-chat", "--header", "bad header")
            .ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
        await Assert.That(error).Contains("Invalid header");
    }

    [Test]
    public async Task Start_spawns_a_manual_detached_proxy_then_reports_and_waits()
    {
        ProcessConfiguration? started = null;
        int waitedFor = 0;
        SessionProxyStartCommand command = new(
            processStarter: configuration =>
            {
                started = configuration;
                return 4242;
            },
            portAllocator: () => 43210,
            waitForExit: (processId, _) =>
            {
                waitedFor = processId;
                return Task.CompletedTask;
            });

        (int exitCode, string error) = await InvokeAsync(
            command, "--endpoint", Target, "--protocol", "openai-chat", "--header", "X-Session-Id")
            .ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.Ok);
        await Assert.That(started).IsNotNull();
        string commandLine = started!.Arguments + " " + string.Join(' ', started.ArgumentList);
        await Assert.That(commandLine).Contains(SessionProxyLauncher.ProxyExecutableName, StringComparison.Ordinal);
        await Assert.That(commandLine).Contains(Target, StringComparison.Ordinal);
        await Assert.That(commandLine).Contains("openai-chat", StringComparison.Ordinal);
        await Assert.That(commandLine).Contains("X-Session-Id", StringComparison.Ordinal);
        await Assert.That(commandLine).Contains("http://127.0.0.1:43210", StringComparison.Ordinal);
        await Assert.That(commandLine).DoesNotContain("--origin");
        string nullDevice = OperatingSystem.IsWindows() ? ">NUL 2>&1 <NUL" : "</dev/null >/dev/null 2>&1";
        await Assert.That(commandLine).Contains(nullDevice, StringComparison.Ordinal);
        await Assert.That(error).Contains("Session proxy: http://127.0.0.1:43210/ -> " + Target, StringComparison.Ordinal);
        await Assert.That(waitedFor).IsEqualTo(4242);
    }

    [Test]
    public async Task Start_reports_a_spawn_failure_as_an_infrastructure_error()
    {
        SessionProxyStartCommand command = new(
            processStarter: _ => throw new IOException("spawn failed"),
            portAllocator: () => 43210,
            waitForExit: (_, _) => Task.CompletedTask);

        (int exitCode, string error) = await InvokeAsync(
            command, "--endpoint", Target, "--protocol", "openai-chat", "--header", "X-Session-Id")
            .ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.ConfigRestoreFailure);
        await Assert.That(error).Contains("Could not start the session proxy", StringComparison.Ordinal);
    }

    [Test]
    public async Task Start_rejects_an_unrecognized_argument()
    {
        SessionProxyStartCommand command = new(
            processStarter: _ => 1,
            portAllocator: () => 43210,
            waitForExit: (_, _) => Task.CompletedTask);

        (int exitCode, string error) = await InvokeAsync(
            command, "--endpoint", Target, "--protocol", "openai-chat", "--header", "X-Session-Id",
            "--unexpected").ConfigureAwait(true);

        await Assert.That(exitCode).IsEqualTo((int)LaunchExitCode.UsageError);
        await Assert.That(error).Contains("Unrecognized arguments", StringComparison.Ordinal);
    }

    private static Task<(int ExitCode, string Error)> InvokeAsync(
        SessionProxyStartCommand command, params string[] arguments)
    {
        string[] fullArguments = ["start", .. arguments];
        return ConsoleErrorCapture.RunAsync(
            () => new RootCommand { command }.Parse(fullArguments).InvokeAsync());
    }
}
