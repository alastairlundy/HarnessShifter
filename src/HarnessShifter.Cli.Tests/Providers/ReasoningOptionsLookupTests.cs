using HarnessShifter.Cli.Tests.Fakes;
using HarnessShifter.Core.Providers.Models;
using ModelsDotDevSharp;

namespace HarnessShifter.Cli.Tests.Providers;

/// <summary>
/// The shared effort-values query reads through the catalog cache's one
/// authoritative read. A cold cache is fetched and saved, so the wizard and
/// the launch-side validator see the same catalog.
/// </summary>
public class ReasoningOptionsLookupTests
{
    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"HarnessShifter-effortlookup-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static AICatalog Catalog(string providerId, params AIModelInfo[] models)
    {
        AICatalog catalog = new();
        catalog.Providers[providerId] = new AIProviderInfo
        {
            Id = providerId,
            Name = providerId,
            Models = models,
        };
        return catalog;
    }

    private static AIModelReasoningOption Effort(params string[] values) =>
        new()
        {
            Type = AIModelReasoningOptionType.Effort,
            Values = values,
        };

    private static ReasoningOptionsLookup Lookup(string dir, AICatalog? fetchedCatalog = null) =>
        new(QualificationDeps.Cache(dir, fetchedCatalog));

    [Test]
    public async Task Authoritative_lookup_fetches_on_a_cold_cache_and_saves_the_snapshot()
    {
        string dir = CreateTempDir();
        try
        {
            AICatalog fetched = Catalog("anthropic", new AIModelInfo
            {
                Id = "claude-sonnet-4-5",
                ReasoningOptions = [Effort("low")],
            });

            ReasoningOptionsResult result = await Lookup(dir, fetched)
                .GetFromAuthoritativeCatalogAsync("anthropic/claude-sonnet-4-5").ConfigureAwait(true);

            await Assert.That(result.DegradedWarning).IsNull();
            await Assert.That(result.Catalog).IsNotNull();
            await Assert.That(result.Values.HasData).IsTrue();
            await Assert.That(result.Values.Values.Count).IsEqualTo(1);
            await Assert.That(result.Values.Values[0]).IsEqualTo("low");
            await Assert.That(
                File.Exists(Path.Combine(dir, "models-dev-catalog.json"))).IsTrue();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
