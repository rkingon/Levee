namespace Levee.Webhooks;

internal static class WebhookChecks
{
    private const string Area = "Webhooks";

    public static readonly RunTimeCheck AdminUninstalled = new(Area,
        "{0} administers tenants' webhooks, and the installed webhooks module is from before 0.18.0, which has no staff functions. Fix: as the owner, run "
        + "LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs, then the grants, before the Hosts start.");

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

    public static readonly StartupCheck WebhookDeliveryUndeclared = new(Area,
        "The app composes what takes IWebhooks ({0}), and declares no operation that delivers a webhook, so the first endpoint subscribed would be refused as it runs. "
        + "Fix: where the app composes, o.Webhooks(w => w.Deliver(d => new <YourDeliverWebhook>(d.Delivery, d.Scope))), "
        + "[Operation(\"<your.name>\", \"<your-access>\", Internal = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)] "
        + "public sealed record <YourDeliverWebhook>(Guid Delivery, string Scope) : IOperation<Unit>, IScopedOperation {{ string IScopedOperation.ScopeKey => Scope; }}, "
        + "its handler returning await <yourWebhooks>.SendAsync(operation.Delivery, ct).");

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
