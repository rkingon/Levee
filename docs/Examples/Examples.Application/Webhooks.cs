using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

public interface ITenantWebhooks : IRepository<TenantWebhook>
{
    void Add(TenantWebhook webhook);

    Task<TenantWebhook?> FindAsync(Guid id, CancellationToken ct);
}

// begin-snippet: endpoint-port
// What's sent to the tenant's endpoint: the port takes the endpoint and the secrets as the webhook keeps them, which only the
// adapter opens.
[Port]
public interface IWebhookDeliveries
{
    Task<Result<Unit>> SendAsync(TenantEndpoint endpoint, IReadOnlyList<Sealed<WebhookSecret>?> secrets, [SendId] string sendId, string kind, CancellationToken ct);
}
// end-snippet

internal sealed class PointWebhookHandler(ITenantWebhooks webhooks) : IOperationHandler<PointWebhook, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PointWebhook operation, OperationContext context, CancellationToken ct)
    {
        var endpoint = TenantEndpoint.Of(operation.Url);
        if (!endpoint.IsSuccess)
        {
            return endpoint.Error;
        }
        var secret = new WebhookSecret(operation.Secret);
        if (await webhooks.FindAsync(operation.Webhook, ct) is { } pointed)
        {
            pointed.Repoint(endpoint.Value, secret);
        }
        else
        {
            webhooks.Add(TenantWebhook.Point(operation.Webhook, operation.Tenant, endpoint.Value, secret));
        }
        return Unit.Value;
    }
}

// begin-snippet: endpoint-send
// The webhook loaded in the operation that sends: its endpoint and secrets go down the port as they are, so the send goes only
// where this row points.
internal sealed class SendWebhookHandler(ITenantWebhooks webhooks, IWebhookDeliveries deliveries) : IOperationHandler<SendWebhook, Unit>
{
    public async Task<Result<Unit>> HandleAsync(SendWebhook operation, OperationContext context, CancellationToken ct) =>
        await webhooks.FindAsync(operation.Webhook, ct) is { } webhook
            ? await deliveries.SendAsync(webhook.Endpoint, [webhook.SecretA, webhook.SecretB], operation.SendId, operation.Kind, ct)
            : Error.NotFound("webhooks.unknown", "The tenant has no such webhook.");
}
// end-snippet
