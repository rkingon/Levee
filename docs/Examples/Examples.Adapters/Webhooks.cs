using Examples.Application;
using Examples.Domain;
using Levee;
using Levee.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

internal static class WebhookModel
{
    public const string WebhooksTable = "tenant_webhooks";

    // Keyed by the id the app picks, which the endpoint's sealed path and every secret on the row are bound to.
    public static void MapWebhooks(this ModelBuilder modelBuilder) =>
        modelBuilder.Entity<TenantWebhook>(e =>
        {
            e.ToTable(WebhooksTable);
            e.HasKey(w => w.Id);
            e.Property(w => w.Id).ValueGeneratedNever();
        });
}

internal sealed class EfTenantWebhooks(AppDbContext db) : ITenantWebhooks
{
    public void Add(TenantWebhook webhook) => db.Set<TenantWebhook>().Add(webhook);

    public Task<TenantWebhook?> FindAsync(Guid id, CancellationToken ct) => db.Set<TenantWebhook>().SingleOrDefaultAsync(w => w.Id == id, ct);
}

public sealed record WebhookEvent(string Kind);

// begin-snippet: endpoint-client
// Tenants' endpoints, sent the app's events: no address of its own, each send to the endpoint it's handed, signed by the secrets
// held to it, its webhook-id the send id the tenant deduplicates on.
[Provider("tenant_webhooks", Dev = DevUses.Drop)]
internal sealed class TenantWebhooksApi(ProviderClient<TenantWebhooksApi> webhooks)
{
    [ProviderAction("events.send", Acts.ByKey, KeyHeader = "webhook-id")]
    public Task<Result<Unit>> SendAsync(TenantEndpoint endpoint, WebhookEvent body, [SendId] string sendId, ProviderCredential signature, CancellationToken ct) =>
        webhooks.SendAsync<Unit>(ProviderRequest.Post(endpoint, body).WithIdempotencyKey(sendId).WithCredential(signature), ct);
}

internal sealed class WebhookDeliveries(TenantWebhooksApi webhooks) : IWebhookDeliveries
{
    public Task<Result<Unit>> SendAsync(TenantEndpoint endpoint, IReadOnlyList<Sealed<WebhookSecret>?> secrets, string sendId, string kind, CancellationToken ct) =>
        webhooks.SendAsync(endpoint, new WebhookEvent(kind), sendId, ProviderCredential.Signed(secrets, s => s.Secret), ct);
}

internal static class TenantWebhooksSetup
{
    [AdapterSetup]
    internal static void AddTenantWebhooks(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeEndpointProvider<TenantWebhooksApi>();
}
// end-snippet
