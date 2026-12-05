using Levee;

namespace Examples.Domain;

/// <summary>The secret a vendor signs the platform's own account's webhooks with.</summary>
[Credential]
public sealed partial record PlatformWebhookKey([property: Secret] string Secret);

// begin-snippet: platform-account
// A vendor account the platform itself holds (its CMS, its scheduler): no tenant's, so its table is shared across scopes and
// only the platform writes it. Each vendor's is a row, its webhook key sealed on it.
public sealed class PlatformAccount : IAggregateRoot
{
    private PlatformAccount(Guid id, string vendor)
    {
        Id = id;
        Vendor = vendor;
        Enabled = true;
    }

    public Guid Id { get; private set; }

    public string Vendor { get; private set; }

    public Sealed<PlatformWebhookKey>? WebhookKeyA { get; private set; }

    public Sealed<PlatformWebhookKey>? WebhookKeyB { get; private set; }

    public bool NewestWebhookKeyIsB { get; private set; }

    public bool Enabled { get; private set; }

    public uint Version { get; private set; }

    public static PlatformAccount Connect(Guid id, string vendor, PlatformWebhookKey key)
    {
        var account = new PlatformAccount(id, vendor);
        account.RotateWebhookKey(key);
        return account;
    }

    public void RotateWebhookKey(PlatformWebhookKey next)
    {
        NewestWebhookKeyIsB = WebhookKeyA is not null && !NewestWebhookKeyIsB;
        if (NewestWebhookKeyIsB)
        {
            WebhookKeyB = Sealed.Of(next);
        }
        else
        {
            WebhookKeyA = Sealed.Of(next);
        }
    }

    public void EndWebhookKeyOverlap()
    {
        if (NewestWebhookKeyIsB)
        {
            WebhookKeyA = null;
        }
        else
        {
            WebhookKeyB = null;
        }
    }
}
// end-snippet
