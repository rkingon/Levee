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
internal sealed class WebhooksCheck(WebhookOptions webhooks, OperationCatalog catalog, IServiceProviderIsService known, IServiceProvider services) : IModuleCheck
{
    private static readonly byte[] Probe = "levee:webhooks-at-start"u8.ToArray();

    public async Task<IReadOnlyList<string>> AtStartAsync(DbContext db, CancellationToken ct)
    {
        List<string> problems = [.. Delivery(webhooks, catalog, known)];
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
        if (!await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
                $"select exists (select from pg_catalog.pg_trigger where tgname = '{WebhooksSchema.Trigger}' and tgenabled <> 'D' and tgrelid = to_regclass('{schema}.{LeveeSchema.AuditTable}')) as \"Value\""))
            .SingleAsync(ct))
        {
            problems.Add(WebhookChecks.WebhooksUntriggered.Format(schema));
        }
        return problems;
    }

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
        var made = delivery.Make(due);
        if (made.GetType() != delivery.Operation)
        {
            yield return WebhookChecks.WebhookDeliveryUnmade.Format(name, $"is made as {made.GetType().Name}");
        }
        else if (made is not IScopedOperation scoped || scoped.ScopeKey != due.Scope)
        {
            yield return WebhookChecks.WebhookDeliveryUnmade.Format(name, "isn't made to run in the delivery's scope, its ScopeKey the delivery's Scope");
        }
    }

    private static string? Misdeclared(OperationDescriptor descriptor) =>
        !descriptor.Internal ? "isn't Internal, so a caller other than Levee's job could send it"
        : descriptor.Platform || descriptor.Unscoped || descriptor.CallerScoped || descriptor.Level != ScopeLevel.Partition || !typeof(IScopedOperation).IsAssignableFrom(descriptor.InputType)
            ? "doesn't run in its input's scope, which is the delivery's"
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
