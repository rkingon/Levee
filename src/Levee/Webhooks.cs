namespace Levee;

/// <summary>
/// A tenant's webhooks: its endpoints, each subscribed to events the catalog publishes, sent each one a committed write of
/// its scope carries. Which endpoints get which event is fixed as the write commits, in its own transaction, so a write that
/// rolls back sends nothing and a subscription changed later doesn't change who gets it; Levee's job sends each after the
/// commit, signed as Standard Webhooks by the endpoint's secret, retried, logged and replayable. Levee.Webhooks' where the
/// app composes it.
/// </summary>
[Brief("Sending a tenant's endpoints the platform's events (outbound webhooks)",
    Shape = "IWebhooks in the scope's own operations: SubscribeAsync(operation.Endpoint, operation.Url, operation.Events) answering WebhookSubscribed once ([property: Secret] Url on the input), UnsubscribeAsync, RotateSecretAsync, TurnOnAsync, ListAsync, DeliveriesAsync, ReplayAsync; the delivery operation's handler calls SendAsync(operation.Delivery) alone, o.Webhooks(w => w.Deliver(d => new <YourDeliverWebhook>(d.Delivery, d.Scope))). Never an HTTP call to a tenant's URL of the app's own, or a drain that sends webhooks.",
    Index = "`IWebhooks` in the scope's operations, `o.Webhooks(w => w.Deliver(...))`",
    Doc = "docs/webhooks.md#Subscribing an endpoint")]
[ProvidedByModule("Levee.Webhooks")]
public interface IWebhooks
{
    /// <summary>
    /// Subscribes <paramref name="url"/> to <paramref name="events"/> (names the catalog publishes: a write operation's event,
    /// or a declared <c>[ProductEvent]</c>) in the operation's scope, as <paramref name="id"/>, answering its signing secret this
    /// once. From a scope's write; its input's URL marked <c>[property: Secret]</c>. Refused with
    /// <see cref="LeveeErrors.ProviderEndpointRefused"/> for a URL the platform doesn't send to,
    /// <see cref="LeveeErrors.WebhookEventUnknown"/> for a name the catalog doesn't publish to a tenant, and
    /// <see cref="LeveeErrors.Conflict"/> for an id the scope already has, so a repeat of the write never issues a second secret.
    /// </summary>
    Task<Result<WebhookSubscribed>> SubscribeAsync(Guid id, string url, IReadOnlyCollection<string> events, CancellationToken ct);

    /// <summary>
    /// Unsubscribes the scope's endpoint <paramref name="id"/>: no write from now on is delivered to it, and what was already
    /// recorded for it is still sent, and can be replayed. False when the scope has no such endpoint subscribed. From a scope's write.
    /// </summary>
    Task<bool> UnsubscribeAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// A new signing secret for the scope's endpoint <paramref name="id"/>, answered this once: every send is signed by it
    /// from now on, and by the one before it too for <c>Overlap</c>, while the tenant moves to it. Null when the scope has no
    /// such endpoint subscribed. From a scope's write.
    /// </summary>
    Task<WebhookSecretIssued?> RotateSecretAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// Turns the scope's endpoint <paramref name="id"/> back on after Levee turned it off for failing: what was recorded for it
    /// meanwhile is sent. False when the scope has no such endpoint off. From a scope's write.
    /// </summary>
    Task<bool> TurnOnAsync(Guid id, CancellationToken ct);

    /// <summary>The scope's endpoints, each with what it's subscribed to and whether it's off. From an operation in the scope, never a [Cached] one.</summary>
    Task<IReadOnlyList<WebhookEndpoint>> ListAsync(CancellationToken ct);

    /// <summary>
    /// What was recorded for the scope's endpoint <paramref name="id"/>, the latest first, each with its attempts and how the
    /// last ended. From an operation in the scope, never a [Cached] one.
    /// </summary>
    Task<IReadOnlyList<WebhookDelivery>> DeliveriesAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// Sends the scope's delivery <paramref name="delivery"/> again: what was recorded at its write, under the same
    /// <c>webhook-id</c>, with its attempts renewed. False when the scope has none by that id. From a scope's write.
    /// </summary>
    Task<bool> ReplayAsync(Guid delivery, CancellationToken ct);

    /// <summary>
    /// Sends <paramref name="delivery"/> to its endpoint: from the handler of the delivery operation <c>o.Webhooks(w =&gt;
    /// w.Deliver(...))</c> declares, run by Levee's webhooks job for that delivery, and nowhere else. Its answer is the
    /// endpoint's, which Levee records as the attempt's whatever the handler then returns.
    /// </summary>
    Task<Result<Unit>> SendAsync(Guid delivery, CancellationToken ct);
}

/// <summary>An endpoint as it's subscribed: <see cref="Secret"/> (<c>whsec_</c> and base64) is answered this once.</summary>
public sealed record WebhookSubscribed(Guid Id, [property: Secret] string Secret);

/// <summary>An endpoint's new signing secret, answered this once.</summary>
public sealed record WebhookSecretIssued([property: Secret] string Secret);

/// <summary>
/// One of the scope's endpoints: where it's sent (its origin, never its path), the events it's subscribed to, and, when Levee
/// turned it off for failing, when and why.
/// </summary>
public sealed record WebhookEndpoint(Guid Id, string Origin, IReadOnlyList<string> Events, DateTimeOffset SubscribedAt, DateTimeOffset? OffAt, string? OffReason);

/// <summary>
/// An event recorded for an endpoint: its name, its <see cref="Message"/> (the <c>webhook-id</c> it's sent under, the
/// product event's id), when its write committed, and how its sending stands.
/// </summary>
public sealed record WebhookDelivery(Guid Id, string Event, string Message, DateTimeOffset RecordedAt, WebhookDeliveryState State, int Attempts,
    DateTimeOffset? NextAttemptAt, string? LastOutcome, DateTimeOffset? SentAt);

/// <summary>
/// Where a delivery stands: to be sent (again), sent (its endpoint answered 2xx), failed after its attempts, or a state this
/// release doesn't know, written by a newer one sharing the database while both run.
/// </summary>
public enum WebhookDeliveryState
{
    Pending,
    Sent,
    Failed,
    Unknown,
}

/// <summary>Who each delivery is sent as: the platform, named so the access policy grants it the delivery operation alone.</summary>
public static class WebhookSender
{
    /// <summary>The subject of the <see cref="SystemPrincipal"/> each delivery operation is sent as.</summary>
    public const string Subject = "levee.webhooks";

    internal static SystemPrincipal Principal { get; } = new(Subject);
}

/// <summary>Levee.Webhooks' port where the app doesn't compose it: every call refused with the reference that composes it.</summary>
internal sealed class UncomposedWebhooks(CurrentOperation current) : IWebhooks
{
    public static readonly RunTimeCheck WebhooksUncomposed = new("Webhooks",
        "{0} {1}, and the app doesn't compose Levee's webhooks. Fix: reference Levee.Webhooks from the Adapter project that declares the app's context "
        + "(<PackageReference Include=\"Levee.Webhooks\" />), which the Tool installs with LeveeSchema.Modules(LeveeComposition.Modules), and declare its delivery, "
        + "o.Webhooks(w => w.Deliver(d => new <YourDeliverWebhook>(d.Delivery, d.Scope))).");

    private string Who => current.Context?.Descriptor.Name ?? "An operation";

    private InvalidOperationException Refused(string what) => new(UncomposedWebhooks.WebhooksUncomposed.Format(Who, $"asked IWebhooks to {what}"));

    public Task<Result<WebhookSubscribed>> SubscribeAsync(Guid id, string url, IReadOnlyCollection<string> events, CancellationToken ct) => throw Refused("subscribe an endpoint");

    public Task<bool> UnsubscribeAsync(Guid id, CancellationToken ct) => throw Refused("unsubscribe an endpoint");

    public Task<WebhookSecretIssued?> RotateSecretAsync(Guid id, CancellationToken ct) => throw Refused("rotate an endpoint's secret");

    public Task<bool> TurnOnAsync(Guid id, CancellationToken ct) => throw Refused("turn an endpoint on");

    public Task<IReadOnlyList<WebhookEndpoint>> ListAsync(CancellationToken ct) => throw Refused("list endpoints");

    public Task<IReadOnlyList<WebhookDelivery>> DeliveriesAsync(Guid id, CancellationToken ct) => throw Refused("list an endpoint's deliveries");

    public Task<bool> ReplayAsync(Guid delivery, CancellationToken ct) => throw Refused("replay a delivery");

    public Task<Result<Unit>> SendAsync(Guid delivery, CancellationToken ct) => throw Refused("send a delivery");
}
