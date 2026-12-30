namespace Levee;

/// <summary>
/// A page of a record search: the first rows the query's filters keep, best first (rank, then the highest key). <see cref="Truncated"/>
/// says rows the filters keep may have been left out: the page is short of its take, on an empty page too, and candidates were
/// left past the most a search ranks; the reader narrows the search (another word, a longer one) rather than loosens it. A full
/// page is never truncated, and is the sign more may match.
/// </summary>
public sealed record SearchPage<T>(IReadOnlyList<T> Rows, bool Truncated);
