using HarnessShifter.SessionProxy.Core;

namespace HarnessShifter.SessionProxy.Tests.Host;

/// <summary>
/// Covers the proxy process's private argv contract: required options, value
/// validation, the manual default, and loopback normalization.
/// </summary>
public class ProxyArgumentsTests
{
    private static readonly string[] Valid =
    [
        "--endpoint", "https://api.example.com/v1",
        "--protocol", "openai-chat",
        "--header", "X-Session-Id",
        "--urls", "http://127.0.0.1:8421",
    ];

    [Test]
    public async Task Origin_defaults_to_manual()
    {
        ProxyArguments arguments = ProxyArguments.Parse(Valid);
        await Assert.That(arguments.Origin).IsEqualTo(ProxyOrigin.Manual);
    }

    [Test]
    public async Task Launcher_origin_is_accepted_without_case_sensitivity()
    {
        ProxyArguments arguments = ProxyArguments.Parse([.. Valid, "--origin", "LAUNCHER"]);
        await Assert.That(arguments.Origin).IsEqualTo(ProxyOrigin.Launcher);
    }

    [Test]
    public async Task Query_bearing_endpoints_are_accepted_verbatim()
    {
        const string endpoint = "https://api.example.com/v1?api-version=2024-01-01&next=/";

        ProxyArguments arguments = ProxyArguments.Parse(
            ["--endpoint", endpoint, "--protocol", "openai-chat", "--header", "X-Session-Id", "--urls", "http://127.0.0.1:1"]);

        await Assert.That(arguments.TargetEndpoint).IsEqualTo(endpoint);
    }

    [Test]
    public async Task Protocol_names_are_canonicalized()
    {
        ProxyArguments arguments = ProxyArguments.Parse(
            ["--endpoint", "https://api.example.com", "--protocol", "Anthropic", "--header", "session-id", "--urls", "http://127.0.0.1:1"]);
        await Assert.That(arguments.Protocol).IsEqualTo("anthropic");
    }

    [Test]
    public async Task Localhost_binds_normalize_to_a_loopback_address()
    {
        ProxyArguments arguments = ProxyArguments.Parse(
            ["--endpoint", "https://api.example.com", "--protocol", "openai-chat", "--header", "X-Session-Id", "--urls", "localhost:5000"]);
        await Assert.That(arguments.Urls[0]).IsEqualTo("http://127.0.0.1:5000/");
        await Assert.That(arguments.Port).IsEqualTo(5000);
    }

    [Test]
    public async Task Missing_required_options_are_rejected()
    {
        string[][] missing =
        [
            ["--protocol", "openai-chat", "--header", "X-Session-Id", "--urls", "http://127.0.0.1:1"],
            ["--endpoint", "https://api.example.com", "--header", "X-Session-Id", "--urls", "http://127.0.0.1:1"],
            ["--endpoint", "https://api.example.com", "--protocol", "openai-chat", "--urls", "http://127.0.0.1:1"],
            ["--endpoint", "https://api.example.com", "--protocol", "openai-chat", "--header", "X-Session-Id"],
        ];
        foreach (string[] args in missing)
        {
            await Assert.That(() => ProxyArguments.Parse(args))
                .Throws<ProxyArguments.ValidationException>();
        }
    }

    [Test]
    public async Task Unknown_repeated_and_valueless_options_are_rejected()
    {
        string[][] bad =
        [
            [.. Valid, "--unknown", "value"],
            [.. Valid, "--header", "X-Other-Id"],
            [.. Valid, "--urls"],
        ];
        foreach (string[] args in bad)
        {
            await Assert.That(() => ProxyArguments.Parse(args))
                .Throws<ProxyArguments.ValidationException>();
        }
    }

    [Test]
    public async Task Malformed_values_are_rejected()
    {
        string[][] bad =
        [
            ["--endpoint", "api.example.com", "--protocol", "openai-chat", "--header", "X-Session-Id", "--urls", "http://127.0.0.1:1"],
            ["--endpoint", "ftp://example.com", "--protocol", "openai-chat", "--header", "X-Session-Id", "--urls", "http://127.0.0.1:1"],
            ["--endpoint", "https://user@example.com", "--protocol", "openai-chat", "--header", "X-Session-Id", "--urls", "http://127.0.0.1:1"],
            ["--endpoint", "https://example.com/v1#frag", "--protocol", "openai-chat", "--header", "X-Session-Id", "--urls", "http://127.0.0.1:1"],
            ["--endpoint", "https://api.example.com", "--protocol", "bogus", "--header", "X-Session-Id", "--urls", "http://127.0.0.1:1"],
            ["--endpoint", "https://api.example.com", "--protocol", "openai-chat", "--header", "bad header", "--urls", "http://127.0.0.1:1"],
            ["--endpoint", "https://api.example.com", "--protocol", "openai-chat", "--header", "X-Session-Id", "--urls", "http://127.0.0.1:1", "--origin", "other"],
        ];
        foreach (string[] args in bad)
        {
            await Assert.That(() => ProxyArguments.Parse(args))
                .Throws<ProxyArguments.ValidationException>();
        }
    }

    [Test]
    public async Task Non_loopback_binds_are_rejected()
    {
        string[] urls = ["0.0.0.0:1", "http://*:1", "http://example.com:1", "http://127.0.0.1:1?debug=1"];
        foreach (string url in urls)
        {
            string bind = url;
            await Assert.That(() => ProxyArguments.Parse(
                ["--endpoint", "https://api.example.com", "--protocol", "openai-chat", "--header", "X-Session-Id", "--urls", bind]))
                .Throws<InvalidOperationException>();
        }
    }
}

