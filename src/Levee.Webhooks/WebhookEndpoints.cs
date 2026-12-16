using System.Text.Json;
using Levee.Http;

namespace Levee.Webhooks;

/// <summary>
/// Tenants' endpoints, sent what was recorded for them: no address of its own, each send to the endpoint it's handed, signed by
/// the secrets held to it. Every action a delivery, so under <c>dotnet levee dev</c> each is captured into the inbox, never sent.
/// </summary>
[Provider("levee_webhooks", Dev = DevUses.StandIn)]
internal sealed class WebhookEndpoints(ProviderClient<WebhookEndpoints> endpoints)
{
    /// <summary>
    /// One delivery: <paramref name="message"/> its <c>webhook-id</c>, the product event's id, the same however often it's sent,
    /// which the tenant deduplicates on.
    /// </summary>
    [ProviderAction("deliver", Acts.ByKey, KeyHeader = "webhook-id"), Delivers(DeliveryChannel.Webhook)]
    public Task<Result<Unit>> DeliverAsync(TenantEndpoint endpoint, WebhookBody body, string message, ProviderCredential signature, CancellationToken ct) =>
        endpoints.SendAsync<Unit>(ProviderRequest.Post(endpoint, body).WithIdempotencyKey(message).WithCredential(signature), ct);
}

/// <summary>What a delivery sends, as Standard Webhooks shape a payload: its event's name, when its write committed, and its data.</summary>
internal sealed record WebhookBody(string Type, string Timestamp, JsonElement Data)
{
    /// <summary>The body as its write recorded it.</summary>
    public static WebhookBody Of(string recorded)
    {
        using var document = JsonDocument.Parse(recorded);
        var root = document.RootElement;
        return new(root.GetProperty("type").GetString()!, root.GetProperty("timestamp").GetString()!, root.GetProperty("data").Clone());
    }
}

/// <summary>An endpoint's signing secret, sealed on its row: <c>whsec_</c> and base64, as Standard Webhooks issue one.</summary>
[Credential]
internal sealed record WebhookSecret([property: Secret] string Secret)
{
    /// <summary>A new one: 32 random bytes.</summary>
    public static string Issue() => "whsec_" + Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    public override string ToString() => "WebhookSecret { Secret = [secret] }";
}
