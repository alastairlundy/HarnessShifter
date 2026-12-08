namespace HarnessShifter.Core.Providers.Models;

/// <summary>
/// The catalog's reported effort values for one model. <see cref="HasData"/>
/// says whether the catalog carries an effort entry for the model at all;
/// that entry can still list no values, so <see cref="Values"/> may be empty
/// while <see cref="HasData"/> is true. A model the catalog does not know
/// carries no effort entry and reports <see cref="HasData"/> = false.
/// </summary>
public sealed record ModelEffortValues(bool HasData, IReadOnlyList<string> Values);
