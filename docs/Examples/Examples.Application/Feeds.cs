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
    // Opened anew: watch, then every note the feed holds, then the position past them, then each note posted since.
    public async IAsyncEnumerable<Resumable<NoteView>> SubscribeAsync(FollowNotes follow, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        var changes = await signals.WatchAsync("notes.changed", ct);
        await foreach (var each in FollowAsync(follow, changes, FeedCursor.Start, context, ct))
        {
            yield return each;
        }
    }

    // Resumed past a position it handed out; one it can't read is none, and the stream reads whole.
    public async Task<IAsyncEnumerable<Resumable<NoteView>>?> ResumeAsync(FollowNotes follow, string after, SubscriptionContext context, CancellationToken ct)
    {
        var changes = await signals.WatchAsync("notes.changed", ct);
        return after.StartsWith(Prefix, StringComparison.Ordinal) && FeedCursor.TryParse(after[Prefix.Length..], out var cursor)
            ? FollowAsync(follow, changes, cursor, context, ct)
            : null;
    }

    // A position is never empty, the feed's start included: an empty one is none.
    private const string Prefix = "notes:";

    // Every page past the cursor, each followed by the cursor past it; then again on each signal, and soon while a page says
    // rows are held back behind an older transaction, which commits with no signal of its own.
    private async IAsyncEnumerable<Resumable<NoteView>> FollowAsync(FollowNotes follow, IAsyncEnumerable<ChangeSignal> changes, FeedCursor at,
        SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var signalled = changes.GetAsyncEnumerator(ct);
        Task<bool>? next = null;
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
}
// end-snippet
