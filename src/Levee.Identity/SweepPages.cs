namespace Levee.Identity;

/// <summary>
/// A sweep's visit of every row its query finds, page after page in the query's order, each once: a row its visit leaves as it
/// was (a send that failed, a promotion past its window) is passed, never read again ahead of the rest.
/// </summary>
internal static class SweepPages
{
    /// <param name="read">The page after <c>after</c> (null for the first), at most <c>page</c> rows, in an order that's total.</param>
    public static async Task VisitAsync<T>(Func<T?, int, CancellationToken, Task<IReadOnlyList<T>>> read, Func<T, CancellationToken, Task> visit, int page,
        CancellationToken ct) where T : class
    {
        T? after = null;
        while (true)
        {
            var rows = await read(after, page, ct);
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                await visit(row, ct);
            }
            if (rows.Count < page)
            {
                return;
            }
            after = rows[^1];
        }
    }
}
