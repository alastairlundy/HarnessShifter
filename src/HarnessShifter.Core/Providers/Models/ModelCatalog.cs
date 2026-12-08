namespace HarnessShifter.Core.Providers.Models;

public sealed record ModelCatalog(IReadOnlyList<ModelCatalogEntry> Models, DateTimeOffset FetchedAt);
