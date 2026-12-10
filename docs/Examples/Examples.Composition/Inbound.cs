using System.Text.Json.Serialization;
using Examples.Application;
using Examples.Domain;
using Examples.Projection;
using Levee;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Composition;

public static class InboundComposition
{
    // begin-snippet: inbound-registration
    // An organization's texts, read from its line: Levee binds each under the organization the line's row names, verifies it
    // with the line's sealed keys and the profile it is, and processes it as the line. A line moved to another organization is
    // another namespace, so what was accepted as the first's isn't processed as the second's.
    public static IServiceCollection AddTextsInbox(this IServiceCollection services) =>
        services.AddLeveeInbound<TextsInbound, VendorText>("texts", o => o.ConnectFrom<TextLine, TextsWebhookKey>(
            [l => l.WebhookKeyA, l => l.WebhookKeyB], k => k.Secret, where: l => l.Enabled, account: l => l.Profile));
    // end-snippet

    // begin-snippet: inbound-scope-registration
    // Acme's events for a tenant's account, read from its connection: bound in the tenant's scope, its keys a secret Acme
    // issues as Standard Webhooks do (whsec_), apart from the account's key. Polled too, for what the webhook drops.
    public static IServiceCollection AddAcmeEventsInbox(this IServiceCollection services) =>
        services.AddLeveeInbound<AcmeEventsInbound, AcmeEvent>("acme-events", o =>
        {
            o.ConnectFrom<TenantConnection, AcmeWebhookKey>([c => c.WebhookKeyA, c => c.WebhookKeyB], k => k.Secret, InboundKeyText.StandardWebhooks,
                where: c => c.Enabled);
            o.PolledBy<AcmeEventsPoll>(TimeSpan.FromMinutes(15));
        });
    // end-snippet

    // begin-snippet: inbound-poll-only-registration
    // Acme's statements, from each tenant's connection Acme still serves: no webhook, so no key; polled hourly.
    public static IServiceCollection AddAcmeStatementsInbox(this IServiceCollection services) =>
        services.AddLeveeInbound<AcmeStatementsInbound, AcmeEvent>("acme-statements", o =>
        {
            o.PollFrom<TenantConnection>(where: c => c.Enabled);
            o.PolledBy<AcmeStatementsInbound>(TimeSpan.FromHours(1));
        });
    // end-snippet

    // begin-snippet: inbound-children-registration
    // Acme's mail for each tenant's account, polled per mailbox: each its own cursor, lease and back-off, so a mailbox Acme
    // refuses holds back no other. What a mailbox's poll finds is kept in its account's connection.
    public static IServiceCollection AddAcmeMailInbox(this IServiceCollection services) =>
        services.AddLeveeInbound<AcmeEventsInbound, AcmeEvent>("acme-mail", o =>
        {
            o.PollFrom<TenantConnection>(where: c => c.Enabled);
            o.PolledPer<TenantConnection, AcmeMailbox>(m => m.Connection, m => m.Address, where: m => m.Enabled);
            o.PolledBy<AcmeMailboxPoll>(TimeSpan.FromMinutes(5));
        });
    // end-snippet

    // begin-snippet: inbound-status-registration
    // Each message a tenant's account sent, its status polled by its age: every minute for its first ten, every quarter-hour to
    // six hours, then not at all; and never once it's settled.
    public static IServiceCollection AddAcmeStatusInbox(this IServiceCollection services) =>
        services.AddLeveeInbound<AcmeStatusesInbound, AcmeStatus>("acme-statuses", o =>
        {
            o.PollFrom<TenantConnection>(where: c => c.Enabled);
            o.PolledPer<TenantConnection, SentMessage>(m => m.Connection, m => m.AcmeId, where: m => !m.Settled, age: m => m.SentAt);
            o.PolledBy<AcmeStatusesInbound>(InboundCadence.ByAge((TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(1)), (TimeSpan.FromHours(6), TimeSpan.FromMinutes(15))));
        });
    // end-snippet

    // begin-snippet: inbound-roots-registration
    // A partner whose connections are kept in two tables, an organization's lines and a tenant's own accounts: one source over
    // both, each root named, so its webhook's route, its poll and its hook say which a connection is.
    public static IServiceCollection AddPartnerTextsInbox(this IServiceCollection services) =>
        services.AddLeveeInbound<PartnerTextsInbound, VendorText>("partner-texts", o =>
        {
            o.ConnectFrom<TextLine, TextsWebhookKey>("lines", [l => l.WebhookKeyA, l => l.WebhookKeyB], k => k.Secret, InboundKeyText.StandardWebhooks,
                where: l => l.Enabled);
            o.ConnectFrom<TenantConnection, AcmeWebhookKey>("tenants", [c => c.WebhookKeyA, c => c.WebhookKeyB], k => k.Secret, InboundKeyText.StandardWebhooks,
                where: c => c.Enabled);
        });
    // end-snippet

    // begin-snippet: held-socket-registration
    // Acme's chat for each tenant's account it's enabled on, pushed over a socket one node holds at a time: an hour each, then
    // another takes over. Its holders on a queue of their own, since each takes a worker for its term.
    public static IServiceCollection AddAcmeChatInbox(this IServiceCollection services) =>
        services.AddLeveeInbound<AcmeChatInbound, AcmeChatMessage>("acme-chat", o =>
        {
            o.HoldFrom<TenantConnection>(where: c => c.Enabled);
            o.HeldBy<IAcmeChatSocket>(TimeSpan.FromHours(1), "acme-chat-sockets");
            o.Naming = JsonKnownNamingPolicy.SnakeCaseLower;
        });
    // end-snippet

    // begin-snippet: inbound-cms-registration
    // The platform's CMS account, its row of the accounts every scope shares: its deliveries run as the system, bound to the
    // platform. The CMS signs with its secret as written, so the key is its UTF-8.
    public static IServiceCollection AddCmsInbox(this IServiceCollection services) =>
        services.AddLeveeInbound<CmsInbound, CmsDocument>("cms", o => o.ConnectFrom<PlatformAccount, PlatformWebhookKey>(
            [a => a.WebhookKeyA, a => a.WebhookKeyB], k => k.Secret, where: a => a.Vendor == "cms" && a.Enabled));
    // end-snippet

    // begin-snippet: inbound-platform-registration
    // The platform's scheduler account, one row of the accounts every scope shares: its ticks run as the system, bound to the
    // platform, and send only Platform or Unscoped operations. The CMS's account is another row, selected by its own `where`.
    public static IServiceCollection AddSchedulerInbox(this IServiceCollection services) =>
        services.AddLeveeInbound<SchedulerInbound, SchedulerTick>("scheduler", o => o.ConnectFrom<PlatformAccount, PlatformWebhookKey>(
            [a => a.WebhookKeyA, a => a.WebhookKeyB], k => k.Secret, InboundKeyText.StandardWebhooks, where: a => a.Vendor == "scheduler" && a.Enabled));
    // end-snippet

    // begin-snippet: inbound-handoff-registration
    // The platform's short code, another row of the accounts every scope shares: its texts run as the system, bound to the
    // platform until its hook hands each to a project.
    public static IServiceCollection AddShortCodeInbox(this IServiceCollection services) =>
        services.AddLeveeInbound<ShortCodeInbound, ShortCodeText>("short-code", o => o.ConnectFrom<PlatformAccount, PlatformWebhookKey>(
            [a => a.WebhookKeyA, a => a.WebhookKeyB], k => k.Secret, InboundKeyText.StandardWebhooks, where: a => a.Vendor == "short-code" && a.Enabled));
    // end-snippet

    // begin-snippet: inbound-ed25519-registration
    // The platform's Telnyx account, another row of the accounts every scope shares: its keys are Telnyx's public keys, issued
    // base64, sealed and opened as any webhook key is. Telnyx names members snake_case.
    public static IServiceCollection AddTelnyxInbox(this IServiceCollection services) =>
        services.AddLeveeInbound<TelnyxInbound, TelnyxMessage>("telnyx", o =>
        {
            o.ConnectFrom<PlatformAccount, PlatformWebhookKey>([a => a.WebhookKeyA, a => a.WebhookKeyB], k => k.Secret, InboundKeyText.Base64,
                where: a => a.Vendor == "telnyx" && a.Enabled);
            o.Naming = JsonKnownNamingPolicy.SnakeCaseLower;
        });
    // end-snippet
}
