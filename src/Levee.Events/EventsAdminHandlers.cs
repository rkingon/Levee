using Levee.Admin;

namespace Levee.Events;

internal sealed class ListDrainsHandler(EventsAdmin admin) : IOperationHandler<ListDrains, IReadOnlyList<AdminDrain>>
{
    public async Task<Result<IReadOnlyList<AdminDrain>>> HandleAsync(ListDrains operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<AdminDrain>>.Success(await admin.DrainsAsync(context.Descriptor.Name, ct));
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
        if (!below.IsSuccess)
        {
            return below.Error;
        }
        var rows = await admin.RejectedAsync(operation.Drain, below.Value?.At, below.Value?.Id, take.Value, context.Descriptor.Name, ct);
        return new AdminRejectedEventsPage(rows,
            rows.Count == take.Value && rows[^1].EventId is { } last ? StaffAdmin.Cursor(rows[^1].RejectedAt, last) : null);
    }
}

internal sealed class ReplayRejectedEventHandler(EventsAdmin admin) : IOperationHandler<ReplayRejectedEvent, EventReplayOutcome>
{
    public async Task<Result<EventReplayOutcome>> HandleAsync(ReplayRejectedEvent operation, OperationContext context, CancellationToken ct) =>
        await admin.ReplayAsync(operation.Drain, operation.EventId, context.Descriptor.Name, ct);
}
