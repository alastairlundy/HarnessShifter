using HarnessShifter.Core.Launch;
using HarnessShifter.Core.Providers;
using HarnessShifter.Core.Providers.Abstractions;

namespace HarnessShifter.Cli.Tests.Adapters;

public class ResolvedLaunchTests
{
    [Test]
    public async Task ResolvedLaunch_carries_the_case_key_working_directory_and_planner()
    {
        Provider provider = new Provider
        {
            Name = "test",
            BaseUri = new Uri("https://api.example.com"),
            DefaultProtocol = ProtocolKind.OpenAiChat
        };
        LaunchResolution.ProviderCase launch = new(
            provider, "gpt-4", ProtocolKind.OpenAiChat);
        IProtocolEmissionPlanner planner = new ProtocolEmissionPlanner();

        ResolvedLaunch request = new ResolvedLaunch(
            launch, "sk-test", "/home/user/project", planner);

        // The family passes straight through - no synthesized stored-looking provider
        // between the resolution and the adapter.
        await Assert.That(request.Launch).IsSameReferenceAs(launch);
        // The launch-scoped secret, never the at-rest key reference.
        await Assert.That(request.ApiKey).IsEqualTo("sk-test");
        await Assert.That(request.WorkingDirectory).IsEqualTo("/home/user/project");
        // The planner arrives through the payload, wired at the composition
        // root - never reached through statics.
        await Assert.That(request.EmissionPlanner).IsSameReferenceAs(planner);
    }

    [Test]
    public async Task ResolvedLaunch_allows_a_keyless_ad_hoc_launch()
    {
        LaunchResolution.AdHocCase launch = new(
            new Uri("https://api.example.com"),
            ProtocolKind.OpenAiChat,
            model: null);

        ResolvedLaunch request = new ResolvedLaunch(
            launch, ApiKey: null, "/tmp", new ProtocolEmissionPlanner());

        await Assert.That(request.Launch).IsEqualTo(launch);
        await Assert.That(request.ApiKey).IsNull();
    }

    [Test]
    public async Task ResolvedLaunch_defaults_model_effort_values_to_null()
    {
        LaunchResolution.AdHocCase launch = new(
            new Uri("https://api.example.com"),
            ProtocolKind.OpenAiChat,
            model: "gpt-4");

        ResolvedLaunch request = new ResolvedLaunch(
            launch, "sk-test", "/home/user/project", new ProtocolEmissionPlanner());

        await Assert.That(request.ModelEffortValues).IsNull();
    }

    [Test]
    public async Task ResolvedLaunch_carries_model_effort_values()
    {
        LaunchResolution.AdHocCase launch = new(
            new Uri("https://api.example.com"),
            ProtocolKind.OpenAiChat,
            model: "gpt-4");
        IReadOnlyList<string> efforts = ["low", "medium", "high"];

        ResolvedLaunch request = new ResolvedLaunch(
            launch,
            "sk-test",
            "/home/user/project",
            new ProtocolEmissionPlanner(),
            ModelEffortValues: efforts);

        await Assert.That(request.ModelEffortValues).IsSameReferenceAs(efforts);
    }
}