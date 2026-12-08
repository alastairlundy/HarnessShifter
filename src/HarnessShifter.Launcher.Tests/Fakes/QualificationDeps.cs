using HarnessShifter.Core.Launch;
using HarnessShifter.Core.Providers.Models;
using ModelsDotDevSharp;

namespace HarnessShifter.Launcher.Tests.Fakes;

/// <summary>
/// The catalog and reasoning collaborators every <see cref="LaunchFlow"/>
/// construction needs. Flows whose adapters do not declare the own-catalog
/// capability never consult the cache, but the dependencies are still supplied
/// explicitly so a missing composition cannot be hidden by a default value.
/// The cache file lives under the caller's throwaway directory so a test run
/// never touches the real catalog cache on disk.
/// </summary>
public static class QualificationDeps
{
    public static CatalogCache Cache(string tempDir, AICatalog? catalog = null) =>
        new(
            new FakeCatalogRepository(catalog ?? FakeCatalogRepository.Empty),
            TimeProvider.System,
            Path.Combine(tempDir, "models-dev-catalog.json"));

    public static ModelQualifier Qualifier { get; } = new();

    // The flow calls the catalog-resolved lookup overload, so this instance's
    // own cache is never read; it still keeps the composition explicit.
    public static ReasoningOptionsLookup Lookup(string tempDir, AICatalog? catalog = null) =>
        new(Cache(tempDir, catalog));

    public static ReasoningLevelValidator Validator { get; } = new();
}
