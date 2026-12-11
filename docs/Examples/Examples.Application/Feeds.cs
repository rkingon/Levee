using Examples.Contracts;
using Levee;

namespace Examples.Application;

[Port]
public interface INoteFeed
{
    Task<FeedPage<NoteView>> AfterAsync(FeedCursor after, int take, CancellationToken ct);

    Task<FeedCursor> NowAsync(CancellationToken ct);
}

internal sealed class NotesSinceHandler(INoteFeed feed) : IOperationHandler<NotesSince, NotesPage>
{
    public async Task<Result<NotesPage>> HandleAsync(NotesSince operation, OperationContext context, CancellationToken ct)
    {
        var page = await feed.AfterAsync(operation.After, 100, ct);
        return new NotesPage(page.Rows, page.Next, page.Pending);
    }
}

internal sealed class NotesNowHandler(INoteFeed feed) : IOperationHandler<NotesNow, FeedCursor>
{
    public async Task<Result<FeedCursor>> HandleAsync(NotesNow operation, OperationContext context, CancellationToken ct) =>
        await feed.NowAsync(ct);
}
