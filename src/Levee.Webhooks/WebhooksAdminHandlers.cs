using Levee.Admin;

namespace Levee.Webhooks;

internal sealed class ListWebhookDeliveriesHandler(WebhooksAdmin admin) : IOperationHandler<ListWebhookDeliveries, AdminWebhookDeliveriesPage>
{
    public async Task<Result<AdminWebhookDeliveriesPage>> HandleAsync(ListWebhookDeliveries operation, OperationContext context, CancellationToken ct)
    {
        var take = StaffAdmin.Taken(operation.Take);
        if (!take.IsSuccess)
        {
            return take.Error;
        }
        if (operation.State == WebhookDeliveryState.Unknown)
        {
            return Error.Validation(LeveeErrors.InvalidInput, "State is a state a delivery is in; Unknown is only what a state this release doesn't know reads as.");
        }
        var below = StaffAdmin.Below(operation.Before);
        if (!below.IsSuccess || (below.Value is { } b && !Guid.TryParse(b.Id, out _)))
        {
            return below.IsSuccess ? StaffAdmin.NotACursor : below.Error;
        }
        var rows = await admin.ListAsync(operation.Scope, operation.Endpoint, operation.State, below.Value?.At, below.Value is { } at ? Guid.Parse(at.Id) : null,
            take.Value, ct);
        return new AdminWebhookDeliveriesPage(rows, rows.Count == take.Value ? StaffAdmin.Cursor(rows[^1].RecordedAt, rows[^1].Id.ToString()) : null);
    }
}

internal sealed class ReplayWebhookDeliveryHandler(WebhooksAdmin admin) : IOperationHandler<ReplayWebhookDelivery, WebhookReplayOutcome>
{
    public async Task<Result<WebhookReplayOutcome>> HandleAsync(ReplayWebhookDelivery operation, OperationContext context, CancellationToken ct) =>
        await admin.ReplayAsync(operation.Scope, operation.Delivery, ct);
}
