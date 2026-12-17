using System.Runtime.CompilerServices;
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

// begin-snippet: resumable-handler
internal sealed class FollowNotesHandler(IChangeSignals signals, Dispatcher dispatcher) : IResumableSubscriptionHandler<FollowNotes, NoteView>
{
    public IAsyncEnumerable<Resumable<NoteView>> SubscribeAsync(FollowNotes follow, SubscriptionContext context, CancellationToken ct) =>
        FollowAsync(follow, FeedCursor.Start, context, ct);

    public Task<IAsyncEnumerable<Resumable<NoteView>>?> ResumeAsync(FollowNotes follow, string after, SubscriptionContext context, CancellationToken ct) =>
        Task.FromResult(after.StartsWith(Prefix, StringComparison.Ordinal) && FeedCursor.TryParse(after[Prefix.Length..], out var cursor)
            ? FollowAsync(follow, cursor, context, ct)
            : null);

    // A position is never empty, the feed's start included: an empty one is none.
    private const string Prefix = "notes:";

    // Every page past the cursor, each followed by the cursor past it; then again on each signal, and soon while a page says
    // rows are held back behind an older transaction, which commits with no signal of its own.
    private async IAsyncEnumerable<Resumable<NoteView>> FollowAsync(FollowNotes follow, FeedCursor at, SubscriptionContext context,
        [EnumeratorCancellation] CancellationToken ct)
    {
        // Its own token: a watch is held from when it's asked for, so it's let go as the reader stops, read or not, and a read
        // of it still waiting ends first. Watched before the feed is read, so a note committed between is still heard.
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var changes = await signals.WatchAsync("notes.changed", reading.Token);
        await using var signalled = changes.GetAsyncEnumerator(reading.Token);
        Task<bool>? next = null;
        try
        {
            while (true)
            {
                NotesPage page;
                do
                {
                    var read = await dispatcher.SendAsync(new NotesSince(follow.Tenant, at), context.Principal, ct);
                    page = read.IsSuccess ? read.Value : throw new InvalidOperationException($"{read.Error.Code}: {read.Error.Message}");
                    foreach (var note in page.Notes)
                    {
                        yield return note;
                    }
                    at = page.Next;
                    yield return Resumable.At(Prefix + at);
                }
                while (page.Notes.Count > 0);
                next ??= signalled.MoveNextAsync().AsTask();
                if (page.Pending)
                {
                    await Task.WhenAny(next, Task.Delay(TimeSpan.FromMilliseconds(200), ct));
                    if (!next.IsCompleted)
                    {
                        continue;
                    }
                }
                if (!await next)
                {
                    yield break;
                }
                next = null;
            }
        }
        finally
        {
            await reading.CancelAsync();
            if (next is not null)
            {
                await next.ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }
}
// end-snippet
