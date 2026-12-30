namespace Levee;

/// <summary>
/// A page of a record search: the rows the query's filters keep, best first (rank, then key). <see cref="Truncated"/> says the
/// search's candidates were capped, so rows the filters would keep may have been left out past the cap, on an empty page too:
/// the reader narrows the search (another word, a longer one) rather than asks for more.
/// </summary>
public sealed record SearchPage<T>(IReadOnlyList<T> Rows, bool Truncated);
