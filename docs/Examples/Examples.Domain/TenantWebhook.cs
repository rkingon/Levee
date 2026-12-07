using Levee;

namespace Examples.Domain;

// begin-snippet: endpoint-secret-record
// The secret a tenant's webhook is signed by, issued by the platform as Standard Webhooks issue one (whsec_ and base64).
[Credential]
public sealed partial record WebhookSecret([property: Secret] string Secret);
// end-snippet

// begin-snippet: endpoint-root
// Where a tenant has the platform send its events: the endpoint, its path and query sealed on this row, and the secret each send
// is signed by, held to the endpoint's origin. Pointed elsewhere, the old secret no longer opens: the tenant is issued a new one.
public sealed class TenantWebhook : IAggregateRoot
{
    private TenantWebhook(Guid id, string tenant, TenantEndpoint endpoint)
    {
        Id = id;
        Tenant = tenant;
        Endpoint = endpoint;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public TenantEndpoint Endpoint { get; private set; }

    public Sealed<WebhookSecret>? SecretA { get; private set; }

    public Sealed<WebhookSecret>? SecretB { get; private set; }

    public bool NewestSecretIsB { get; private set; }

    public uint Version { get; private set; }

    public static TenantWebhook Point(Guid id, string tenant, TenantEndpoint endpoint, WebhookSecret secret)
    {
        var webhook = new TenantWebhook(id, tenant, endpoint);
        webhook.Rotate(secret);
        return webhook;
    }

    // Pointed elsewhere with a secret of its own: one held to the old origin wouldn't open there.
    public void Repoint(TenantEndpoint endpoint, WebhookSecret secret)
    {
        Endpoint = endpoint;
        (SecretA, SecretB, NewestSecretIsB) = (Sealed.Of(secret), null, false);
    }

    // Both slots sign while the tenant moves to the newer: a rotation writes the one that isn't the newest.
    public void Rotate(WebhookSecret next)
    {
        NewestSecretIsB = SecretA is not null && !NewestSecretIsB;
        if (NewestSecretIsB)
        {
            SecretB = Sealed.Of(next);
        }
        else
        {
            SecretA = Sealed.Of(next);
        }
    }
}
// end-snippet
