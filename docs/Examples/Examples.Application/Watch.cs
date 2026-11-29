using System.Runtime.CompilerServices;
using Examples.Contracts;
using Levee;

namespace Examples.Application;

internal sealed class ListNotesHandler(INoteViews views) : IOperationHandler<ListNotes, IReadOnlyList<NoteView>>
{
    public async Task<Result<IReadOnlyList<NoteView>>> HandleAsync(ListNotes operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<NoteView>>.Success(await views.ListAsync(operation.Tenant, ct));
}

internal sealed class GetNoteHandler(INoteViews views) : IOperationHandler<GetNote, NoteView>
{
    public async Task<Result<NoteView>> HandleAsync(GetNote operation, OperationContext context, CancellationToken ct) =>
        await views.FindAsync(operation.Id, ct) is { } note ? note : Error.NotFound("notes.not_found", "There's no such note.");
}

// begin-snippet: subscription-handler
internal sealed class WatchNotesHandler(IChangeSignals signals, Dispatcher dispatcher) : ISubscriptionHandler<WatchNotes, NoteView>
{
    public async IAsyncEnumerable<NoteView> SubscribeAsync(WatchNotes watch, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        // Watch first, then read, then follow: what commits between the read and the first signal isn't missed.
        var changes = await signals.WatchAsync("notes.changed", ct);
        foreach (var note in await ReadAllAsync(watch, context, ct))
        {
            yield return note;
        }
        await foreach (var change in changes.WithCancellation(ct))
        {
            // No key: what changed isn't known (signals were lost, or nothing listened for a while), so read it all again.
            var read = change.Key is null ? await ReadAllAsync(watch, context, ct) : await ReadOneAsync(watch, Guid.Parse(change.Key), context, ct);
            foreach (var note in read)
            {
                yield return note;
            }
        }
    }

    // As the subscription's caller, in its scope: a signal is a reason to read, never the data.
    private async Task<IReadOnlyList<NoteView>> ReadAllAsync(WatchNotes watch, SubscriptionContext context, CancellationToken ct)
    {
        var all = await dispatcher.SendAsync(new ListNotes(watch.Tenant), context.Principal, ct);
        return all.IsSuccess ? all.Value : throw Ended(all.Error);
    }

    private async Task<IReadOnlyList<NoteView>> ReadOneAsync(WatchNotes watch, Guid id, SubscriptionContext context, CancellationToken ct)
    {
        var one = await dispatcher.SendAsync(new GetNote(id, watch.Tenant), context.Principal, ct);
        return one.IsSuccess ? [one.Value] : one.Error.Kind == ErrorKind.NotFound ? [] : throw Ended(one.Error);
    }

    // A read that fails ends the stream rather than leave its reader with a screen that no longer follows the store: its
    // last event is an error, and the client opens it again.
    private static InvalidOperationException Ended(Error error) => new($"{error.Code}: {error.Message}");
}
// end-snippet
