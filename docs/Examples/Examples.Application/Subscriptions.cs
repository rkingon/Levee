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
        // Watch first, then read, then follow: nothing that commits in between is missed.
        var changes = await signals.WatchAsync("notes.changed", ct);
        foreach (var note in await ReadAllAsync(watch, context, ct))
        {
            yield return note;
        }
        await foreach (var change in changes.WithCancellation(ct))
        {
            // No key: what changed while nothing listened isn't known, so read it all again.
            var read = change.Key is null
                ? await ReadAllAsync(watch, context, ct)
                : await dispatcher.SendAsync(new GetNote(Guid.Parse(change.Key), watch.Tenant), context.Principal, ct) is { IsSuccess: true } one
                    ? [one.Value]
                    : [];
            foreach (var note in read)
            {
                yield return note;
            }
        }
    }

    // As the subscription's caller, in its scope: a signal is a reason to read, never the data.
    private async Task<IReadOnlyList<NoteView>> ReadAllAsync(WatchNotes watch, SubscriptionContext context, CancellationToken ct) =>
        await dispatcher.SendAsync(new ListNotes(watch.Tenant), context.Principal, ct) is { IsSuccess: true } all ? all.Value : [];
}
// end-snippet
