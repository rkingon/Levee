using System.Reflection;
using System.Runtime.CompilerServices;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Webhooks;

/// <summary>
/// What webhooks hold the Host to as it starts, beside the module's schema: the app's delivery operation declared as a
/// delivery is sent, a key ring that seals, and the audit's trigger in place; and, with the isolation check, their tables
/// reached by no role but through their functions.
/// </summary>
internal sealed class WebhooksCheck(WebhookOptions webhooks, OperationCatalog catalog, IServiceProviderIsService known, IServiceProvider services,
    WebhookTakers takers) : IModuleCheck
{
    private static readonly byte[] Probe = "levee:webhooks-at-start"u8.ToArray();

    public async Task<IReadOnlyList<string>> AtStartAsync(DbContext db, CancellationToken ct)
    {
        List<string> problems = [.. Delivery(webhooks, catalog, known)];
        if (Undeclared(webhooks, takers) is { } undeclared)
        {
            problems.Add(undeclared);
        }
        // An app that declares no delivery subscribes nothing, so it seals and sends nothing.
        if (webhooks.Delivery is { } delivery)
        {
            if (KeyRing(services.GetService<IDataProtectionProvider>()) is { } ring)
            {
                problems.Add(ring);
            }
            if (Jobs(delivery, services) is { } jobs)
            {
                problems.Add(jobs);
            }
        }
        var schema = db.LeveeSchemaName();
        if (!await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(Triggered(schema))).SingleAsync(ct))
        {
            problems.Add(WebhookChecks.WebhooksUntriggered.Format(schema));
        }
        return problems;
    }

    /// <summary>
    /// The audit's trigger as <see cref="WebhooksSchema"/> makes it: firing in an ordinary session (origin or always, never a
    /// replica's alone), the module's function, after each row inserted as it's inserted (no constraint trigger, deferred to the
    /// commit, when the audit's event setting is a later record's), with no condition, column list or argument. One that
    /// says otherwise records nothing for some writes, however it's named.
    /// </summary>
    internal static string Triggered(string schema) => $"""
        select exists (select from pg_catalog.pg_trigger t
          where t.tgrelid = to_regclass('{schema}.{LeveeSchema.AuditTable}') and t.tgname = '{WebhooksSchema.Trigger}'
            and t.tgenabled in ('O', 'A') and t.tgfoid = coalesce(to_regprocedure('{schema}.levee_webhook_recorded()'), 0)
            and t.tgtype = {WebhooksSchema.TriggerType} and t.tgqual is null and t.tgattr::text = '' and t.tgnargs = 0 and t.tgconstraint = 0) as "Value"
        """;

    public async Task<IReadOnlyList<string>> IsolationAsync(DbContext db, CancellationToken ct)
    {
        var schema = db.LeveeSchemaName();
        List<string> problems = [];
        foreach (var table in new[] { WebhooksSchema.EndpointTable, WebhooksSchema.DeliveryTable, WebhooksSchema.AttemptTable })
        {
            var held = await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
                $"""
                select coalesce(string_agg(p, ', ' order by p), '') as "Value" from unnest(array['select', 'insert', 'update', 'delete', 'truncate']) p
                where to_regclass('{schema}.{table}') is not null and has_table_privilege(to_regclass('{schema}.{table}'), p)
                """)).SingleAsync(ct);
            if (held.Length > 0)
            {
                problems.Add(WebhookChecks.WebhookTablesReached.Format(held, $"{schema}.{table}"));
            }
        }
        return problems;
    }

    /// <summary>Why what the app composes would be refused its first subscription: it takes IWebhooks and declares no delivery; null otherwise.</summary>
    internal static string? Undeclared(WebhookOptions webhooks, WebhookTakers takers) =>
        webhooks.Delivery is null && takers.Names is [_, ..] taking ? WebhookChecks.WebhookDeliveryUndeclared.Format(string.Join(", ", taking)) : null;

    /// <summary>Why the delivery the app declares can't send each delivery as Levee sends it; empty when it can.</summary>
    internal static IEnumerable<string> Delivery(WebhookOptions webhooks, OperationCatalog catalog, IServiceProviderIsService known)
    {
        if (webhooks.Delivery is not { } delivery)
        {
            yield break;
        }
        var name = delivery.Operation.Name;
        if (catalog.Find(delivery.Operation) is not { } descriptor || !known.IsService(typeof(IOperationHandler<,>).MakeGenericType(delivery.Operation, typeof(Unit))))
        {
            yield return WebhookChecks.WebhookDeliveryUnknown.Format(name);
            yield break;
        }
        if (Misdeclared(descriptor) is { } why)
        {
            yield return WebhookChecks.WebhookDeliveryMisdeclared.Format(name, why);
        }
        var due = new WebhookDue(Guid.CreateVersion7(), "probe:scope");
        if (Unmade(delivery, delivery.Make(due), due) is { } unmade)
        {
            yield return WebhookChecks.WebhookDeliveryUnmade.Format(name, unmade);
        }
    }

    /// <summary>
    /// Why <paramref name="made"/> wouldn't open <paramref name="due"/>: another operation, another scope, or held to a holder
    /// (a webhook is the whole scope's); null when it would. Asked at start and again at each send, since what's made may
    /// depend on the delivery.
    /// </summary>
    internal static string? Unmade(WebhookDeliverer delivery, IOperation<Unit> made, WebhookDue due) =>
        made.GetType() != delivery.Operation ? $"is made as {made.GetType().Name}"
        : made is not IScopedOperation scoped || scoped.ScopeKey != due.Scope ? "isn't made to run in the delivery's scope, its ScopeKey the delivery's Scope"
        : made is IHeldOperation { HolderKey.Length: > 0 } ? "is made held to a holder (IHeldOperation's HolderKey), where a webhook is the whole scope's"
        : null;

    private static string? Misdeclared(OperationDescriptor descriptor) =>
        !descriptor.Internal ? "isn't Internal, so a caller other than Levee's job could send it"
        : descriptor.Platform || descriptor.Unscoped || descriptor.CallerScoped || descriptor.Level != ScopeLevel.Partition || !typeof(IScopedOperation).IsAssignableFrom(descriptor.InputType)
            ? "doesn't run in its input's scope, which is the delivery's"
        : descriptor.Holders == Holders.Any ? "reaches every holder's rows (Holders = Holders.Any), where a webhook is the whole scope's, so it could never open its delivery"
        : descriptor.Effects != Effects.External ? "isn't declared Effects.External alone: it sends, and writes nothing"
        : null;

    /// <summary>Why no process this one composes would send a delivery: Levee's jobs aren't added; null where they are.</summary>
    internal static string? Jobs(WebhookDeliverer delivery, IServiceProvider services) =>
        services.GetService<IPlatformJobs>() is null ? WebhookChecks.WebhookJobsMissing.Format(delivery.Operation.Name) : null;

    /// <summary>Why the key ring can't seal webhooks' endpoints and secrets, or null.</summary>
    internal static string? KeyRing(IDataProtectionProvider? protection)
    {
        if (protection is null)
        {
            return WebhookChecks.WebhookKeyRingMissing.Format();
        }
        try
        {
            var protector = protection.CreateProtector(SealedSlot.Purpose, "levee:webhooks:start");
            return protector.Unprotect(protector.Protect(Probe)).AsSpan().SequenceEqual(Probe) ? null
                : WebhookChecks.WebhookKeyRingThatDoesntSeal.Format("what it sealed opened as something else");
        }
        catch (System.Security.Cryptography.CryptographicException e)
        {
            return WebhookChecks.WebhookKeyRingThatDoesntSeal.Format(e.Message);
        }
    }
}

/// <summary>
/// What of the app's takes <see cref="IWebhooks"/>, as the generator marks each assembly whose types do (LEVEE235's
/// <see cref="LeveeTakesAttribute"/>), read at start from the assemblies of what the Host registered: its handlers, processes and
/// adapters among them, registered after the module is.
/// </summary>
internal sealed class WebhookTakers(IServiceCollection services)
{
    private readonly Lazy<IReadOnlyList<string>> _names = new(() =>
        [.. services.Select(Implementation).OfType<Type>().Select(t => t.Assembly).Distinct()
            .SelectMany(a => a.GetCustomAttributes<LeveeTakesAttribute>()).Where(t => t.Port == typeof(IWebhooks)).Select(t => t.Type)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);

    public IReadOnlyList<string> Names => _names.Value;

    private static Type? Implementation(ServiceDescriptor d) => d.IsKeyedService
        ? d.KeyedImplementationType ?? d.KeyedImplementationInstance?.GetType()
        : d.ImplementationType ?? d.ImplementationInstance?.GetType();
}
