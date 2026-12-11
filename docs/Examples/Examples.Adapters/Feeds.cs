using Examples.Application;
using Examples.Contracts;
using Levee;
using Levee.EntityFrameworkCore;

namespace Examples.Adapters;

// begin-snippet: feed-read
internal sealed class EfNoteFeed(AppDbContext db) : INoteFeed
{
    // The set and its filters, paged, then mapped. Row-level security holds it to the tenant's notes.
    public async Task<FeedPage<NoteView>> AfterAsync(FeedCursor after, int take, CancellationToken ct)
    {
        var page = await db.Notes.AfterAsync(after, take, ct);
        return new FeedPage<NoteView>([.. page.Rows.Select(n => new NoteView(n.Id, n.Text, n.CreatedAt))], page.Next, page.Pending);
    }

    // Past every note committed in this read's snapshot, none of them read.
    public Task<FeedCursor> NowAsync(CancellationToken ct) => db.Notes.NowAsync(ct);
}
// end-snippet
