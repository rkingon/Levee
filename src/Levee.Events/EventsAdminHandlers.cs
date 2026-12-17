using Levee.Admin;

namespace Levee.Events;

internal sealed class ListDrainsHandler(EventsAdmin admin) : IOperationHandler<ListDrains, IReadOnlyList<AdminDrain>>
{
    public async Task<Result<IReadOnlyList<AdminDrain>>> HandleAsync(ListDrains operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<AdminDrain>>.Success(await admin.DrainsAsync(ct));
}

internal sealed class ListRejectedEventsHandler(EventsAdmin admin) : IOperationHandler<ListRejectedEvents, AdminRejectedEventsPage>
{
    public async Task<Result<AdminRejectedEventsPage>> HandleAsync(ListRejectedEvents operation, OperationContext context, CancellationToken ct)
    {
        var take = StaffAdmin.Taken(operation.Take);
        if (!take.IsSuccess)
        {
            return take.Error;
        }
        var below = StaffAdmin.Below(operation.Before);
        var key = below.IsSuccess && below.Value is { } b ? Key(b.Id) : null;
        if (!below.IsSuccess || (below.Value is not null && key is null))
        {
            return below.IsSuccess ? StaffAdmin.NotACursor : below.Error;
        }
        var rows = await admin.RejectedAsync(operation.Drain, below.Value?.At, key?.Drain, key?.EventId, take.Value, ct);
        return new AdminRejectedEventsPage(rows,
            rows.Count == take.Value && rows[^1].EventId is { } last ? StaffAdmin.Cursor(rows[^1].RejectedAt, $"{rows[^1].Drain.Length}:{rows[^1].Drain}{last}") : null);
    }

    /// <summary>A rejection's key, as a page's cursor carries it: its drain's name, by its length, then the event's id.</summary>
    private static (string Drain, string EventId)? Key(string text)
    {
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && int.TryParse(text[..colon], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var length)
            && length > 0 && length < text.Length - colon - 1
            ? (text.Substring(colon + 1, length), text[(colon + 1 + length)..])
            : null;
    }
}

internal sealed class ReplayRejectedEventHandler(EventsAdmin admin) : IOperationHandler<ReplayRejectedEvent, EventReplayOutcome>
{
    public async Task<Result<EventReplayOutcome>> HandleAsync(ReplayRejectedEvent operation, OperationContext context, CancellationToken ct) =>
        await admin.ReplayAsync(operation.Drain, operation.EventId, ct);
}
