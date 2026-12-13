using HarnessShifter.Core.Providers;

namespace HarnessShifter.Cli.Tests.Providers;

public class EndpointValidatorTests
{
    [Test]
    [Arguments("https://api.example.com/v1")]
    [Arguments("https://api.example.com:8443/v1?version=2026-01-01")]
    public async Task Accepts_https_with_a_host_name(string value)
    {
        bool accepted = EndpointValidator.TryParse(value, out Uri? uri);

        await Assert.That(accepted).IsTrue();
        await Assert.That(uri).IsNotNull();
    }

    [Test]
    [Arguments("http://localhost:4096/v1")]
    [Arguments("http://127.0.0.1:4096/v1")]
    [Arguments("http://[::1]:4096/v1")]
    [Arguments("http://dev.localhost/v1")]
    public async Task Accepts_http_only_for_loopback_hosts(string value)
    {
        await Assert.That(EndpointValidator.TryParse(value, out _)).IsTrue();
    }

    [Test]
    [Arguments("http://api.example.com/v1")]
    [Arguments("http://192.168.1.10/v1")]
    [Arguments("http://169.254.169.254/latest/meta-data")]
    public async Task Refuses_http_to_non_loopback_hosts(string value)
    {
        await Assert.That(EndpointValidator.TryParse(value, out _)).IsFalse();
    }

    [Test]
    [Arguments("file:///C:/Windows/win.ini")]
    [Arguments("ftp://example.com/v1")]
    [Arguments("data:text/plain,hello")]
    [Arguments("api.example.com/v1")]
    [Arguments("http://")]
    public async Task Refuses_non_http_schemes_and_schemeless_values(string value)
    {
        await Assert.That(EndpointValidator.TryParse(value, out _)).IsFalse();
    }

    [Test]
    [Arguments("https://user:pass@api.example.com/v1")]
    [Arguments("http://user@localhost:4096/v1")]
    public async Task Refuses_credentials_embedded_in_the_url(string value)
    {
        await Assert.That(EndpointValidator.TryParse(value, out _)).IsFalse();
    }

    [Test]
    [Arguments("https://10.0.0.5/v1")]
    [Arguments("https://169.254.169.254/v1")]
    [Arguments("https://[fd00::1]/v1")]
    public async Task Refuses_non_loopback_ip_literals(string value)
    {
        await Assert.That(EndpointValidator.TryParse(value, out _)).IsFalse();
    }

    [Test]
    public async Task Refuses_a_value_over_the_length_cap()
    {
        string value = "https://api.example.com/" + new string('a', EndpointValidator.MaxLength);

        await Assert.That(EndpointValidator.TryParse(value, out _)).IsFalse();
    }

    [Test]
    public async Task Error_message_truncates_a_long_offending_value()
    {
        string value = new('x', 500);

        string message = EndpointValidator.ErrorMessage(value);

        await Assert.That(message).Contains("Invalid endpoint '");
        await Assert.That(message.Length).IsLessThan(400);
    }
}
