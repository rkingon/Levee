namespace Levee.EntityFrameworkCore;

/// <summary>Levee.Webhooks' port where the app doesn't compose it: every call refused with the reference that composes it.</summary>
internal sealed class UncomposedWebhooks(CurrentOperation current) : IWebhooks
{
    private string Who => current.Context?.Descriptor.Name ?? "An operation";

    private InvalidOperationException Refused(string what) => new(WebhookChecks.WebhooksUncomposed.Format(Who, $"asked IWebhooks to {what}"));

    public Task<Result<WebhookSubscribed>> SubscribeAsync(Guid id, string url, IReadOnlyCollection<string> events, CancellationToken ct) => throw Refused("subscribe an endpoint");

    public Task<bool> UnsubscribeAsync(Guid id, CancellationToken ct) => throw Refused("unsubscribe an endpoint");

    public Task<WebhookSecretIssued?> RotateSecretAsync(Guid id, CancellationToken ct) => throw Refused("rotate an endpoint's secret");

    public Task<bool> TurnOnAsync(Guid id, CancellationToken ct) => throw Refused("turn an endpoint on");

    public Task<IReadOnlyList<WebhookEndpoint>> ListAsync(CancellationToken ct) => throw Refused("list endpoints");

    public Task<IReadOnlyList<WebhookDelivery>> DeliveriesAsync(Guid id, CancellationToken ct) => throw Refused("list an endpoint's deliveries");

    public Task<bool> ReplayAsync(Guid delivery, CancellationToken ct) => throw Refused("replay a delivery");

    public Task<Result<Unit>> SendAsync(Guid delivery, CancellationToken ct) => throw Refused("send a delivery");
}
