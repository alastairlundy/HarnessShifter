/*
    HarnessShifter - Copyright (c) Alastair Lundy 2026
    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at https://mozilla.org/MPL/2.0/.
*/

using System.Diagnostics;
using CliInvoke;
using CliInvoke.Core;
using HarnessShifter.Core.Sessions;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.Cli.Commands;

/// <summary>
/// Starts a standalone Session Proxy and waits for it to exit. The child gets
/// no --origin, so the binary uses Manual origin and has no idle window. The
/// proxy keeps running after this command is cancelled; use the stop verb to
/// shut it down.
/// </summary>
public sealed class SessionProxyStartCommand : Command
{
    public static readonly Option<string?> EndpointOption = new("--endpoint")
    {
        Arity = ArgumentArity.ZeroOrOne,
        Description = "Absolute HTTP or HTTPS URL the proxy forwards requests to",
    };

    public static readonly Option<string?> ProtocolOption = new("--protocol")
    {
        Arity = ArgumentArity.ZeroOrOne,
        Description = $"Protocol the proxy advertises ({string.Join(", ", ProtocolParser.Names)})",
    };

    public static readonly Option<string?> HeaderOption = new("--header")
    {
        Arity = ArgumentArity.ZeroOrOne,
        Description = "Session header name, an RFC 9110 token",
    };

    private readonly Func<ProcessConfiguration, int> _processStarter;
    private readonly Func<int> _portAllocator;
    private readonly Func<int, CancellationToken, Task> _waitForExit;

    public SessionProxyStartCommand()
        : this(null, null, null)
    {
    }

    internal SessionProxyStartCommand(
        Func<ProcessConfiguration, int>? processStarter = null,
        Func<int>? portAllocator = null,
        Func<int, CancellationToken, Task>? waitForExit = null)
        : base("start", "Start a Session Proxy on a free loopback port")
    {
        _processStarter = processStarter ?? CliRun.FireAndForget;
        _portAllocator = portAllocator ?? SessionProxyLauncher.AllocateFreePort;
        _waitForExit = waitForExit ?? WaitForProxyExitAsync;

        Add(EndpointOption);
        Add(ProtocolOption);
        Add(HeaderOption);

        // Validation returns exit 2 from the action. Parser-level errors would
        // skip the action and return the framework's own exit 1.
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

        string? endpoint = result.GetValue(EndpointOption);
        string? protocol = result.GetValue(ProtocolOption);
        string? header = result.GetValue(HeaderOption);

        (int? exitCode, string? canonicalProtocol) = await ValidateAsync(endpoint, protocol, header)
            .ConfigureAwait(true);
        if (exitCode is not null)
        {
            return exitCode.Value;
        }

        return await StartAndWaitAsync(endpoint!, canonicalProtocol!, header!, cancellationToken)
            .ConfigureAwait(true);
    }

    private static async Task<(int? ExitCode, string? CanonicalProtocol)> ValidateAsync(
        string? endpoint, string? protocol, string? header)
    {
        List<string> missing = [];
        if (string.IsNullOrEmpty(endpoint))
        {
            missing.Add("--endpoint");
        }

        if (string.IsNullOrEmpty(protocol))
        {
            missing.Add("--protocol");
        }

        if (string.IsNullOrEmpty(header))
        {
            missing.Add("--header");
        }

        if (missing.Count > 0)
        {
            await Console.Error.WriteLineAsync(
                $"Missing required option(s): {string.Join(", ", missing)}.").ConfigureAwait(true);
            return ((int)LaunchExitCode.UsageError, null);
        }

        // The proxy binary applies the same rule to --endpoint at startup, so
        // an invalid value never reaches a process spawn.
        if (!IsHttpEndpoint(endpoint))
        {
            await Console.Error.WriteLineAsync(
                "Invalid endpoint: use an absolute HTTP or HTTPS URL without credentials, a query, or a fragment.")
                .ConfigureAwait(true);
            return ((int)LaunchExitCode.UsageError, null);
        }

        ProtocolKind? kind = ProtocolParser.TryParse(protocol);
        if (kind is null)
        {
            await Console.Error.WriteLineAsync(
                $"Invalid protocol '{protocol}'. Must be one of: {string.Join(", ", ProtocolParser.Names)}.")
                .ConfigureAwait(true);
            return ((int)LaunchExitCode.UsageError, null);
        }

        if (!SessionHeaderValidator.IsValid(header))
        {
            await Console.Error.WriteLineAsync(
                "Invalid header: use an RFC 9110 token made of letters, digits, and !#$%&'*+-.^_`|~ characters.")
                .ConfigureAwait(true);
            return ((int)LaunchExitCode.UsageError, null);
        }

        return (null, ProtocolParser.Name(kind.Value));
    }

    private async Task<int> StartAndWaitAsync(
        string endpoint, string protocol, string header, CancellationToken cancellationToken)
    {
        int processId;
        int port;
        try
        {
            port = _portAllocator();
            ProcessConfiguration configuration = SessionProxyLauncher.BuildProxyConfiguration(
                port, endpoint, protocol, header, ProxyOrigin.Manual);
            processId = _processStarter(configuration);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (int)LaunchExitCode.Ok;
        }
        catch (Exception exception)
        {
            await Console.Error.WriteLineAsync($"Could not start the session proxy: {exception.Message}")
                .ConfigureAwait(true);
            return (int)LaunchExitCode.ConfigRestoreFailure;
        }

        Uri baseUri = SessionProxyLauncher.BaseUri(port);
        await Console.Error.WriteLineAsync($"Session proxy: {baseUri} -> {endpoint}").ConfigureAwait(true);

        try
        {
            await _waitForExit(processId, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (int)LaunchExitCode.Ok;
        }
        catch (Exception exception)
        {
            await Console.Error.WriteLineAsync($"Session proxy process failed: {exception.Message}")
                .ConfigureAwait(true);
            return (int)LaunchExitCode.ConfigRestoreFailure;
        }

        return (int)LaunchExitCode.Ok;
    }

    private static bool IsHttpEndpoint(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out Uri? parsed)
        && (string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        && !string.IsNullOrEmpty(parsed.Host)
        && string.IsNullOrEmpty(parsed.UserInfo)
        && string.IsNullOrEmpty(parsed.Query)
        && string.IsNullOrEmpty(parsed.Fragment)
        && value!.IndexOf('?') < 0
        && value.IndexOf('#') < 0;

    private static async Task WaitForProxyExitAsync(int processId, CancellationToken cancellationToken)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            // The proxy exited before the wait began, so the command is done.
        }
        catch (InvalidOperationException)
        {
            // Some platforms report an exited process this way.
        }
    }
}
