/*
    HarnessShifter - Copyright (c) Alastair Lundy 2026
    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at https://mozilla.org/MPL/2.0/.
*/

using System.Diagnostics;
using System.Globalization;
using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.Cli.Commands;

/// <summary>
/// Stops running Session Proxy processes listed in the lifecycle registry.
/// The registry probes and prunes its entries on this read. With no argument
/// the verb stops every live proxy. With an argument it stops only the proxy
/// whose real endpoint matches the given text exactly.
/// </summary>
public sealed class SessionProxyStopCommand : Command
{
    public static readonly Argument<string?> TargetEndpointArgument = new("targetEndpoint")
    {
        Arity = ArgumentArity.ZeroOrOne,
        Description = "Exact real endpoint of the proxy to stop; omit to stop every running proxy",
    };

    private readonly ProxyRegistry _registry;
    private readonly Action<int> _processStopper;

    public SessionProxyStopCommand()
        : this(null, null, null)
    {
    }

    internal SessionProxyStopCommand(
        string? configDirectory = null,
        IProxyHealthProbe? probe = null,
        Action<int>? processStopper = null)
        : base("stop", "Stop running Session Proxy processes")
    {
        _registry = new ProxyRegistry(configDirectory, probe);
        _processStopper = processStopper ?? StopProcessById;

        Add(TargetEndpointArgument);

        // An extra token is a usage error returned from the action. A parser
        // error would use the framework's own exit code.
        TreatUnmatchedTokensAsErrors = false;

        SetAction(async (result, cancellationToken) =>
            await InvokeAsync(result, cancellationToken).ConfigureAwait(true));
    }

    private async Task<int> InvokeAsync(ParseResult result, CancellationToken cancellationToken)
    {
        if (result.UnmatchedTokens.Count > 0)
        {
            await Console.Error.WriteLineAsync(
                $"Unrecognized arguments: {string.Join(" ", result.UnmatchedTokens)}.").ConfigureAwait(true);
            return (int)LaunchExitCode.UsageError;
        }

        return await InvokeWithTargetAsync(result.GetValue(TargetEndpointArgument), cancellationToken)
            .ConfigureAwait(true);
    }

    private async Task<int> InvokeWithTargetAsync(string? target, CancellationToken cancellationToken)
    {
        IReadOnlyList<ProxyRegistryEntry> removed;
        try
        {
            removed = await _registry.RemoveAsync(
                entry => target is null
                    || string.Equals(entry.TargetEndpoint, target, StringComparison.Ordinal),
                cancellationToken).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync($"Could not read the session proxy registry: {exception.Message}")
                .ConfigureAwait(true);
            return (int)LaunchExitCode.ConfigRestoreFailure;
        }

        foreach (ProxyRegistryEntry entry in removed)
        {
            try
            {
                _processStopper(entry.Pid);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await Console.Error.WriteLineAsync($"Could not stop a session proxy: {exception.Message}")
                    .ConfigureAwait(true);
                return (int)LaunchExitCode.ConfigRestoreFailure;
            }
        }

        await ReportAsync(removed.Count).ConfigureAwait(true);
        return (int)LaunchExitCode.Ok;
    }

    private static async Task ReportAsync(int count)
    {
        if (count == 0)
        {
            await Console.Error.WriteLineAsync("No running session proxy to stop.").ConfigureAwait(true);
            return;
        }

        string noun = count == 1 ? "process" : "processes";
        await Console.Error.WriteLineAsync(
            $"Stopped {count.ToString(CultureInfo.InvariantCulture)} session proxy {noun}.").ConfigureAwait(true);
    }

    private static void StopProcessById(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            process.Kill();
        }
        catch (ArgumentException)
        {
            // A dead entry can survive until the registry probe prunes it.
        }
        catch (InvalidOperationException)
        {
            // Some platforms report an exited process this way.
        }
    }
}
