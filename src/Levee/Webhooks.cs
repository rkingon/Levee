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

internal static class WebhookChecks
{
    private const string Area = "Webhooks";

    public static readonly RunTimeCheck WebhooksUncomposed = new(Area,
        "{0} {1}, and the app doesn't compose Levee's webhooks. Fix: reference Levee.Webhooks from the Adapter project that declares the app's context "
        + "(<PackageReference Include=\"Levee.Webhooks\" />), which the Tool installs with LeveeSchema.Modules(LeveeComposition.Modules), and declare its delivery, "
        + "o.Webhooks(w => w.Deliver(d => new <YourDeliverWebhook>(d.Delivery, d.Scope))).");

    public static readonly RunTimeCheck WebhooksOutsideHandler = new(Area,
        "IWebhooks was asked to {0} outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to the scope. "
        + "Fix: ask it in the handler of the scope's operation, awaited before it returns.");

    public static readonly RunTimeCheck WebhooksOutsideScope = new(Area,
        "{0} asked IWebhooks to {1} {2}: a tenant's webhooks are its scope's. Fix: {3}.");

    public static readonly RunTimeCheck WebhooksCached = new(Area,
        "{0} asked IWebhooks for {1} from a [Cached] read, and Levee's job changes them with no write of the tenant's, so a kept answer would outlive them. "
        + "Fix: take [Cached] off the read.");

    public static readonly RunTimeCheck WebhookSentElsewhere = new(Area,
        "{0} asked IWebhooks to send a delivery, and only {1}, run by Levee's webhooks job for the delivery it was made for, sends one. "
        + "Fix: send nothing from {0}; a tenant resends a delivery with IWebhooks.ReplayAsync(<yourDelivery>) from a write of its scope.");

    public static readonly RunTimeCheck WebhookDeliveryUnset = new(Area,
        "{0} asked IWebhooks to subscribe an endpoint, and the app declares no operation that delivers to one, so nothing recorded for it would be sent. "
        + "Fix: o.Webhooks(w => w.Deliver(d => new <YourDeliverWebhook>(d.Delivery, d.Scope))), its handler returning await <yourWebhooks>.SendAsync(operation.Delivery, ct).");

    public static readonly StartupCheck WebhookDeliveryUnknown = new(Area,
        "{0}, named by LeveeOptions.Webhooks' Deliver, isn't an operation of the catalog with a handler, so no delivery is sent. "
        + "Fix: declare it in Contracts, [Operation(\"<your.name>\", \"<your-access>\", Internal = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)] "
        + "public sealed record {0}(Guid Delivery, string Scope) : IOperation<Unit>, IScopedOperation, and its handler in Application.");

    public static readonly StartupCheck WebhookDeliveryMisdeclared = new(Area,
        "{0}, named by LeveeOptions.Webhooks' Deliver, {1}. Fix: declare it [Operation(..., Internal = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)] with no Holders = Holders.Any, "
        + "an IOperation<Unit> and IScopedOperation whose ScopeKey is the delivery's scope, and grant its access in the access policy to the platform's sender, "
        + "(\"<your-access>\", {{ Subject: WebhookSender.Subject, Kind: SubjectKind.System }}) => null.");

    public static readonly StartupCheck WebhookDeliveryUnmade = new(Area,
        "{0}, named by LeveeOptions.Webhooks' Deliver, {1}. Fix: make it from the delivery alone, w.Deliver(d => new {0}(d.Delivery, d.Scope)), naming no holder.");

    public static readonly StartupCheck WebhookJobsMissing = new(Area,
        "{0} delivers each webhook, and no jobs are registered for Levee's job to send them with, so nothing recorded would be sent. "
        + "Fix: add Levee's jobs, builder.Services.AddLeveeOxbow(<YourJobsDataSource>).AddLeveeJobs(), in every process that composes the app, a process working a queue among them.");

    public static readonly StartupCheck WebhookKeyRingMissing = new(Area,
        "Levee's webhooks seal each endpoint's path and its signing secrets, and no Data Protection key ring is registered. "
        + "Fix: services.AddDataProtection().SetApplicationName(\"<your-app>\").PersistKeysTo<YourStore>(...), the key ring every process shares.");

    public static readonly StartupCheck WebhookKeyRingThatDoesntSeal = new(Area,
        "Levee's webhooks seal each endpoint's path and its signing secrets, and the Data Protection key ring doesn't seal: {0}. "
        + "Fix: configure the key ring every process shares so it protects and unprotects (its store reachable, its keys readable).");

    public static readonly StartupCheck WebhooksUntriggered = new(Area,
        "The audit doesn't record webhooks' deliveries in {0}: its trigger is missing, disabled, or not as the module makes it (a replica's alone, another function, another event, a condition, deferred), so committed writes would send nothing. "
        + "Fix: run LeveeSchema.Modules(LeveeComposition.Modules) as the owner, and never disable the trigger levee_webhook_record on levee_audit.");

    public static readonly StartupCheck WebhookTablesReached = new(Area,
        "The app's role holds {0} on {1}, which Levee's webhooks reach through their functions alone. Fix: revoke all on {1} from the app's role.");
}
