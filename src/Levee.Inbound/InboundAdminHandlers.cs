using Levee.Admin;

namespace Levee.Inbound;

internal sealed class ListInboundDeliveriesHandler(InboundAdmin admin) : IOperationHandler<ListInboundDeliveries, AdminInboundDeliveriesPage>
{
    public async Task<Result<AdminInboundDeliveriesPage>> HandleAsync(ListInboundDeliveries operation, OperationContext context, CancellationToken ct)
    {
        var take = StaffAdmin.Taken(operation.Take);
        if (!take.IsSuccess)
        {
            return take.Error;
        }
        var below = StaffAdmin.Below(operation.Before);
        if (!below.IsSuccess || (below.Value is { } b && !Guid.TryParse(b.Id, out _)))
        {
            return below.IsSuccess ? StaffAdmin.NotACursor : below.Error;
        }
        var rows = await admin.ListAsync(operation.Source, operation.Scope, operation.State, below.Value?.At, below.Value is { } at ? Guid.Parse(at.Id) : null,
            take.Value, context.Descriptor.Name, ct);
        return new AdminInboundDeliveriesPage(rows, rows.Count == take.Value ? StaffAdmin.Cursor(rows[^1].ReceivedAt, rows[^1].Id.ToString()) : null);
    }
}

internal sealed class ReplayInboundDeliveryHandler(InboundAdmin admin) : IOperationHandler<ReplayInboundDelivery, InboundReplayOutcome>
{
    public async Task<Result<InboundReplayOutcome>> HandleAsync(ReplayInboundDelivery operation, OperationContext context, CancellationToken ct) =>
        await admin.ReplayAsync(operation.Delivery, operation.Source, context.Descriptor.Name, ct);
}
