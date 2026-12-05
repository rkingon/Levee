using Levee;

namespace Examples.Domain;

/// <summary>The secret the texting vendor signs an account's webhooks with: one per vendor account, across every profile in it.</summary>
[Credential]
public sealed partial record TextsWebhookKey([property: Secret] string Secret);

// begin-snippet: text-line
// An organization's texting line: a messaging profile of the platform's vendor account, its webhook key sealed on this row
// and its texts routed into the organization's projects. The organization's own row, so only the platform writes it.
public sealed class TextLine : IAggregateRoot
{
    private TextLine(Guid id, string organization, string profile)
    {
        Id = id;
        Organization = organization;
        Profile = profile;
        Enabled = true;
    }

    public Guid Id { get; private set; }

    public string Organization { get; private set; }

    /// <summary>The vendor's profile the line is: the vendor signs every profile with its account's key, so a delivery names the profile it's for.</summary>
    public string Profile { get; private set; }

    public Sealed<TextsWebhookKey>? WebhookKeyA { get; private set; }

    public Sealed<TextsWebhookKey>? WebhookKeyB { get; private set; }

    public bool NewestWebhookKeyIsB { get; private set; }

    public bool Enabled { get; private set; }

    public uint Version { get; private set; }

    public static TextLine Connect(Guid id, string organization, string profile, TextsWebhookKey key)
    {
        var line = new TextLine(id, organization, profile);
        line.RotateWebhookKey(key);
        return line;
    }

    public void RotateWebhookKey(TextsWebhookKey next)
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

    public void Disable() => Enabled = false;
}
// end-snippet
