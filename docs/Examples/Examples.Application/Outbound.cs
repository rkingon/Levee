using Examples.Contracts;
using Levee;

namespace Examples.Application;

// begin-snippet: webhooks-subscribe-handler
internal sealed class SubscribeEndpointHandler(IWebhooks webhooks) : IOperationHandler<SubscribeEndpoint, SubscribedEndpoint>
{
    public async Task<Result<SubscribedEndpoint>> HandleAsync(SubscribeEndpoint operation, OperationContext context, CancellationToken ct)
    {
        var subscribed = await webhooks.SubscribeAsync(operation.Endpoint, operation.Url, operation.Events, ct);
        return subscribed.IsSuccess ? new SubscribedEndpoint(subscribed.Value.Id, subscribed.Value.Secret) : subscribed.Error;
    }
}
// end-snippet

// begin-snippet: webhooks-deliver-handler
internal sealed class DeliverEventHandler(IWebhooks webhooks) : IOperationHandler<DeliverEvent, Unit>
{
    public Task<Result<Unit>> HandleAsync(DeliverEvent operation, OperationContext context, CancellationToken ct) =>
        webhooks.SendAsync(operation.Delivery, ct);
}
// end-snippet

internal sealed class ListEndpointsHandler(IWebhooks webhooks) : IOperationHandler<ListEndpoints, IReadOnlyList<EndpointView>>
{
    public async Task<Result<IReadOnlyList<EndpointView>>> HandleAsync(ListEndpoints operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<EndpointView>>.Success([.. (await webhooks.ListAsync(ct)).Select(e => new EndpointView(e.Id, e.Origin, e.Events, e.OffAt, e.OffReason))]);
}

internal sealed class TurnEndpointOnHandler(IWebhooks webhooks) : IOperationHandler<TurnEndpointOn, bool>
{
    public async Task<Result<bool>> HandleAsync(TurnEndpointOn operation, OperationContext context, CancellationToken ct) =>
        await webhooks.TurnOnAsync(operation.Endpoint, ct);
}

internal sealed class RotateEndpointSecretHandler(IWebhooks webhooks) : IOperationHandler<RotateEndpointSecret, RotatedSecret?>
{
    public async Task<Result<RotatedSecret?>> HandleAsync(RotateEndpointSecret operation, OperationContext context, CancellationToken ct) =>
        await webhooks.RotateSecretAsync(operation.Endpoint, ct) is { } issued ? new RotatedSecret(issued.Secret) : Result<RotatedSecret?>.Success(null);
}

internal sealed class ListDeliveriesHandler(IWebhooks webhooks) : IOperationHandler<ListDeliveries, IReadOnlyList<DeliveryView>>
{
    public async Task<Result<IReadOnlyList<DeliveryView>>> HandleAsync(ListDeliveries operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<DeliveryView>>.Success([.. (await webhooks.DeliveriesAsync(operation.Endpoint, ct))
            .Select(d => new DeliveryView(d.Id, d.Event, d.Message, d.RecordedAt, d.State.ToString(), d.Attempts, d.LastOutcome))]);
}

internal sealed class ReplayDeliveryHandler(IWebhooks webhooks) : IOperationHandler<ReplayDelivery, bool>
{
    public async Task<Result<bool>> HandleAsync(ReplayDelivery operation, OperationContext context, CancellationToken ct) =>
        await webhooks.ReplayAsync(operation.Delivery, ct);
}

internal sealed class UnsubscribeEndpointHandler(IWebhooks webhooks) : IOperationHandler<UnsubscribeEndpoint, bool>
{
    public async Task<Result<bool>> HandleAsync(UnsubscribeEndpoint operation, OperationContext context, CancellationToken ct) =>
        await webhooks.UnsubscribeAsync(operation.Endpoint, ct);
}
