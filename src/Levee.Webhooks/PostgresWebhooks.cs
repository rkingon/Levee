using System.Runtime.CompilerServices;
using Levee.EntityFrameworkCore;
using Levee.Http;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Levee.Webhooks;

/// <summary>
/// A scope's webhooks through the module's functions, in the operation's own transaction. Each endpoint's path and secrets
/// are sealed under its row as an entity's are, and opened only by the delivery operation that loads them, bound to its unit,
/// so a send to a tenant's endpoint is judged by Levee.Http exactly as one from an aggregate's row.
/// </summary>
internal sealed class PostgresWebhooks(DbContext db, CurrentOperation current, WebhookOptions options, WebhookEvents events, WebhookOutcomes outcomes,
    WebhookEndpoints endpoints) : IWebhooks
{
    private string Schema => db.LeveeSchemaName();

    public async Task<Result<WebhookSubscribed>> SubscribeAsync(Guid id, string url, IReadOnlyCollection<string> subscribed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(subscribed);
        var context = InScope("subscribe an endpoint", write: true);
        if (options.Delivery is null)
        {
            throw new InvalidOperationException(WebhookChecks.WebhookDeliveryUnset.Format(context.Descriptor.Name));
        }
        var names = subscribed.Distinct(StringComparer.Ordinal).ToArray();
        if (names.Length == 0)
        {
            return Error.Validation(LeveeErrors.WebhookEventUnknown, "An endpoint is subscribed to an event at least.");
        }
        if (names.FirstOrDefault(n => !events.Names.Contains(n)) is { } unknown)
        {
            return Error.Validation(LeveeErrors.WebhookEventUnknown, $"'{unknown}' isn't an event the platform publishes to a tenant.");
        }
        var made = TenantEndpoint.Of(url);
        if (!made.IsSuccess)
        {
            return made.Error;
        }
        var endpoint = made.Value;
        var sealing = Sealing();
        var at = Slot(sealing, "endpoint", id);
        var path = System.Text.Encoding.UTF8.GetBytes(endpoint.Pending!);
        var stored = endpoint.Sealed(sealing.Protection!.CreateProtector(endpoint.Purposes(at)).Protect(path), at, sealing.Work, typeof(WebhookEndpoint)).Store();
        SealedHere.Remember(sealing.Work, at);
        var secret = WebhookSecret.Issue();
        var sealedSecret = Seal(sealing, Slot(sealing, "secret_a", id), endpoint.Origin, secret);
        var taken = !await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select {Schema}.levee_webhook_subscribe({{0}}, {{1}}, {{2}}, {{3}}) as \"Value\"", id, stored, sealedSecret, names)).SingleAsync(ct);
        return taken
            ? Error.Conflict(LeveeErrors.Conflict, "An endpoint by that id is subscribed already; nothing was subscribed.")
            : new WebhookSubscribed(id, secret);
    }

    public async Task<bool> UnsubscribeAsync(Guid id, CancellationToken ct)
    {
        InScope("unsubscribe an endpoint", write: true);
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_webhook_unsubscribe({{0}}) as \"Value\"", id)).SingleAsync(ct);
    }

    public async Task<WebhookSecretIssued?> RotateSecretAsync(Guid id, CancellationToken ct)
    {
        InScope("rotate an endpoint's secret", write: true);
        var rotating = await db.Database.SqlQuery<RotatingRow>(FormattableStringFactory.Create(
            $"select o_slot as \"Slot\", o_endpoint as \"Endpoint\" from {Schema}.levee_webhook_rotating({{0}})", id)).SingleOrDefaultAsync(ct);
        if (rotating is null)
        {
            return null;
        }
        var sealing = Sealing();
        var secret = WebhookSecret.Issue();
        var sealedSecret = Seal(sealing, Slot(sealing, rotating.Slot, id), TenantEndpoint.Read(rotating.Endpoint).Origin, secret);
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
                $"select {Schema}.levee_webhook_rotate({{0}}, {{1}}, {{2}}, {{3}}) as \"Value\"", id, rotating.Slot, sealedSecret, options.Overlap)).SingleAsync(ct)
            ? new WebhookSecretIssued(secret)
            : null;
    }

    public async Task<bool> TurnOnAsync(Guid id, CancellationToken ct)
    {
        InScope("turn an endpoint on", write: true);
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_webhook_turn_on({{0}}) as \"Value\"", id)).SingleAsync(ct);
    }

    public async Task<IReadOnlyList<WebhookEndpoint>> ListAsync(CancellationToken ct)
    {
        Read("its endpoints");
        var rows = await db.Database.SqlQuery<EndpointRow>(FormattableStringFactory.Create(
            $"select id as \"Id\", endpoint as \"Endpoint\", names as \"Names\", subscribed_at as \"SubscribedAt\", off_at as \"OffAt\", off_reason as \"OffReason\" from {Schema}.levee_webhook_list()"))
            .ToListAsync(ct);
        return [.. rows.Select(r => new WebhookEndpoint(r.Id, TenantEndpoint.Read(r.Endpoint).Origin, r.Names, r.SubscribedAt, r.OffAt, r.OffReason))];
    }

    public async Task<IReadOnlyList<WebhookDelivery>> DeliveriesAsync(Guid id, CancellationToken ct)
    {
        Read("an endpoint's deliveries");
        var rows = await db.Database.SqlQuery<DeliveryRow>(FormattableStringFactory.Create(
            $$"""
            select id as "Id", event as "Event", message as "Message", recorded_at as "RecordedAt", state as "State", attempts as "Attempts",
              next_at as "NextAttemptAt", last_outcome as "LastOutcome", sent_at as "SentAt"
            from {{Schema}}.levee_webhook_deliveries({0})
            """, id)).ToListAsync(ct);
        return [.. rows.Select(r => new WebhookDelivery(r.Id, r.Event, r.Message, r.RecordedAt, StateOf(r.State), r.Attempts, r.NextAttemptAt, r.LastOutcome, r.SentAt))];
    }

    // A Host reads an install newer than itself while a rollout runs both, so a state added later is shown as unknown, never as one it isn't.
    internal static WebhookDeliveryState StateOf(string state) => state switch
    {
        "pending" => WebhookDeliveryState.Pending,
        "sent" => WebhookDeliveryState.Sent,
        "failed" => WebhookDeliveryState.Failed,
        _ => WebhookDeliveryState.Unknown,
    };

    public async Task<bool> ReplayAsync(Guid delivery, CancellationToken ct)
    {
        InScope("replay a delivery", write: true);
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_webhook_replay({{0}}) as \"Value\"", delivery)).SingleAsync(ct);
    }

    public async Task<Result<Unit>> SendAsync(Guid delivery, CancellationToken ct)
    {
        var context = Running("send a delivery");
        if (WebhookClaim.Current is not { } claim || claim.Delivery != delivery || context.Descriptor.InputType != options.Delivery?.Operation
            || context.Principal is not SystemPrincipal { Subject: WebhookSender.Subject })
        {
            throw new InvalidOperationException(WebhookChecks.WebhookSentElsewhere.Format(context.Descriptor.Name, options.Delivery?.Operation.Name ?? "the delivery operation o.Webhooks(w => w.Deliver(...)) declares"));
        }
        var row = await db.Database.SqlQuery<OpenRow>(FormattableStringFactory.Create(
            $$"""
            select endpoint_id as "EndpointId", endpoint as "Endpoint", newest_slot as "NewestSlot", newest as "Newest", older_slot as "OlderSlot", older as "Older",
              message as "Message", body as "Body"
            from {{Schema}}.levee_webhook_open({0}, {1})
            """, delivery, claim.Claim)).SingleOrDefaultAsync(ct);
        if (row is null)
        {
            // Its claim lapsed, or its endpoint was turned off since: given back for the next claim to decide.
            outcomes.Record(claim.Claim, WebhookOutcome.Unopened);
            return Error.Conflict(LeveeErrors.Conflict, "The delivery is no longer this send's to make.");
        }
        var sealing = Sealing();
        var at = Slot(sealing, "endpoint", row.EndpointId);
        var endpoint = TenantEndpoint.Read(row.Endpoint).Bind(at, sealing.Work, typeof(WebhookEndpoint));
        var signing = new List<Sealed<WebhookSecret>?> { Bound(sealing, row.NewestSlot, row.EndpointId, endpoint.Origin, row.Newest) };
        if (row.Older is not null)
        {
            signing.Add(Bound(sealing, row.OlderSlot, row.EndpointId, endpoint.Origin, row.Older));
        }
        var sent = await endpoints.DeliverAsync(endpoint, WebhookBody.Of(row.Body), row.Message, ProviderCredential.Signed(signing, s => s.Secret), ct);
        outcomes.Record(claim.Claim, WebhookOutcomes.Of(sent));
        return sent;
    }

    /// <summary>A sealed secret as the row holds it, bound to its slot and this unit, held to the endpoint's origin, as an entity's loads.</summary>
    private Sealed<WebhookSecret> Bound(SealedUnit sealing, string column, Guid id, string origin, byte[] ciphertext) =>
        (Sealed<WebhookSecret>)((ISealed)Sealed<WebhookSecret>.Read(ciphertext)).Bind(ciphertext, Slot(sealing, column, id), sealing.Work, typeof(WebhookEndpoint), origin,
            platform: false, withheld: false);

    /// <summary>A new secret sealed for its slot, held to the endpoint's origin; remembered as sealed by this unit, which never sends with it.</summary>
    private static byte[] Seal(SealedUnit sealing, SealedSlot slot, string origin, string secret)
    {
        var pending = ((ISealed)Sealed.Of(new WebhookSecret(secret))).Pending!;
        try
        {
            var sealedSecret = sealing.Protection!.CreateProtector(slot.PurposesHeldTo(origin)).Protect(pending);
            SealedHere.Remember(sealing.Work, slot);
            return sealedSecret;
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(pending);
        }
    }

    private SealedUnit Sealing() =>
        Aggregates.SealingOf(db) is { Protection: not null } sealing ? sealing : throw new InvalidOperationException(WebhookChecks.WebhookKeyRingMissing.Format());

    private SealedSlot Slot(SealedUnit sealing, string column, Guid id) => new(sealing.Database, Schema, WebhooksSchema.EndpointTable, column, id);

    private OperationContext InScope(string what, bool write)
    {
        var context = Running(what);
        var held = context.Scope.Holder is not null || context.Scope.EveryHolder;
        if (context.Scope.Key is null || context.Scope.Parent is not null || held || (write && !context.DeclaresWrite))
        {
            throw new InvalidOperationException(WebhookChecks.WebhooksOutsideScope.Format(context.Descriptor.Name, what,
                context.Scope.Key is null ? "in no tenant's scope" : context.Scope.Parent is not null ? "at a parent's level"
                    : held ? "held to a holder, or reaching every holder's rows, where a tenant's endpoints are the whole scope's" : "without declaring a write",
                held ? "manage them from an operation of the scope that no holder sends and that declares no Holders = Holders.Any"
                    : write ? "change them from the scope's own write (IScopedOperation, Effects.Write)" : "read them from an operation in the scope (IScopedOperation)"));
        }
        return context;
    }

    private void Read(string what)
    {
        var context = InScope($"list {what}", write: false);
        if (context.Descriptor.Cached is not null)
        {
            throw new InvalidOperationException(WebhookChecks.WebhooksCached.Format(context.Descriptor.Name, what));
        }
        // Levee's job changes what this answers with no write of the scope's, so no generation covers it.
        context.ReadsBeyondEveryPartition();
    }

    private OperationContext Running(string what) =>
        AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(WebhookChecks.WebhooksOutsideHandler.Format(what));

    private sealed class RotatingRow
    {
        public string Slot { get; init; } = "";
        public string Endpoint { get; init; } = "";
    }

    private sealed class EndpointRow
    {
        public Guid Id { get; init; }
        public string Endpoint { get; init; } = "";
        public string[] Names { get; init; } = [];
        public DateTimeOffset SubscribedAt { get; init; }
        public DateTimeOffset? OffAt { get; init; }
        public string? OffReason { get; init; }
    }

    private sealed class DeliveryRow
    {
        public Guid Id { get; init; }
        public string Event { get; init; } = "";
        public string Message { get; init; } = "";
        public DateTimeOffset RecordedAt { get; init; }
        public string State { get; init; } = "";
        public int Attempts { get; init; }
        public DateTimeOffset? NextAttemptAt { get; init; }
        public string? LastOutcome { get; init; }
        public DateTimeOffset? SentAt { get; init; }
    }

    private sealed class OpenRow
    {
        public Guid EndpointId { get; init; }
        public string Endpoint { get; init; } = "";
        public string NewestSlot { get; init; } = "";
        public byte[] Newest { get; init; } = [];
        public string OlderSlot { get; init; } = "";
        public byte[]? Older { get; init; }
        public string Message { get; init; } = "";
        public string Body { get; init; } = "";
    }
}
