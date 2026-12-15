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
    [Arguments("https://10.0.0.5/v1")]
    [Arguments("https://169.254.169.254/v1")]
    [Arguments("https://[fd00::1]/v1")]
    public async Task Accepts_https_to_ip_literal_hosts(string value)
    {
        await Assert.That(EndpointValidator.TryParse(value, out _)).IsTrue();
    }

    [Test]
    [Arguments("http://localhost:4096/v1")]
    [Arguments("http://127.0.0.1:4096/v1")]
    [Arguments("http://[::1]:4096/v1")]
    [Arguments("http://dev.localhost/v1")]
    [Arguments("http://192.168.1.10:11434/v1")]
    [Arguments("http://10.0.0.5/v1")]
    public async Task Accepts_http_for_loopback_and_ip_address_hosts(string value)
    {
        await Assert.That(EndpointValidator.TryParse(value, out _)).IsTrue();
    }

    [Test]
    [Arguments("http://api.example.com/v1")]
    [Arguments("http://gateway.example.net/v1")]
    public async Task Refuses_http_to_a_dns_host_name(string value)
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
    [Arguments("https://user@10.0.0.5/v1")]
    public async Task Refuses_credentials_embedded_in_the_url(string value)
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
    public async Task IsAllowed_refuses_a_stored_uri_over_the_length_cap()
    {
        // A stored Uri never passes through TryParse's raw-value check, so
        // the gate caps what the emission writes.
        Uri stored = new("https://api.example.com/" + new string('a', EndpointValidator.MaxLength));

        await Assert.That(EndpointValidator.IsAllowed(stored)).IsFalse();
    }

    [Test]
    public async Task IsAllowed_accepts_a_stored_uri_within_the_length_cap()
    {
        Uri stored = new("http://192.168.1.10:11434/v1");

        await Assert.That(EndpointValidator.IsAllowed(stored)).IsTrue();
    }

    [Test]
    public async Task Error_message_truncates_a_long_offending_value()
    {
        string value = new('x', 500);

        string message = EndpointValidator.ErrorMessage(value);

        await Assert.That(message).Contains("Invalid endpoint '");
        await Assert.That(message).Contains("Credentials embedded in the URL");
        await Assert.That(message.Length).IsLessThan(400);
    }

    [Test]
    public async Task Error_message_redacts_credentials_in_an_offending_url()
    {
        string message = EndpointValidator.ErrorMessage("https://user:secret@api.example.com/v1");

        await Assert.That(message).Contains("Invalid endpoint 'https://<redacted>@api.example.com/v1'");
        await Assert.That(message).DoesNotContain("secret");
    }

    [Test]
    [Arguments("user:secret@example.com/v1", "<redacted>@example.com/v1")]
    [Arguments("user:secret@example.com", "<redacted>@example.com")]
    [Arguments("https:///user:secret@example.com/v1", "https://<redacted>@example.com/v1")]
    public async Task Error_message_redacts_credentials_without_a_locatable_authority(
        string value, string expectedDisplay)
    {
        string message = EndpointValidator.ErrorMessage(value);

        await Assert.That(message).Contains($"Invalid endpoint '{expectedDisplay}'");
        await Assert.That(message).DoesNotContain("secret");
    }

    [Test]
    [Arguments("user:secret@https://example.com", "<redacted>@https://example.com")]
    [Arguments("user:secret@https://user2:secret2@example.com", "<redacted>@https://<redacted>@example.com")]
    public async Task Error_message_redacts_credentials_before_the_scheme(string value, string expectedDisplay)
    {
        string message = EndpointValidator.ErrorMessage(value);

        await Assert.That(message).Contains($"Invalid endpoint '{expectedDisplay}'");
        await Assert.That(message).DoesNotContain("secret");
    }
}
