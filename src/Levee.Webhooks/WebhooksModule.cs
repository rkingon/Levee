using System.ComponentModel;
using Levee.EntityFrameworkCore;
using Levee.Http;
using Levee.Oxbow;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Oxbow;

[assembly: Levee.LeveeModule(typeof(Levee.Webhooks.WebhooksModule), Levee.Webhooks.WebhooksModule.ModuleName, Levee.Webhooks.WebhooksSchema.Version,
    Provides = [typeof(Levee.IWebhooks)])]
[assembly: Levee.LeveeHandles(typeof(Levee.Admin.ListWebhookDeliveries))]
[assembly: Levee.LeveeHandles(typeof(Levee.Admin.ReplayWebhookDelivery))]
[assembly: Levee.LeveeCredential(typeof(Levee.Webhooks.WebhookSecret))]

namespace Levee.Webhooks;

/// <summary>
/// Outbound webhooks, a module of Levee's own: <see cref="IWebhooks"/> on its tables, each delivery recorded by a trigger on the
/// audit in the write's own transaction, and sent after it commits by a periodic job, through the app's delivery operation and
/// Levee.Http's provider for tenants' endpoints, signed as Standard Webhooks.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class WebhooksModule : LeveeModule, ISchemaModule, IJobsModule
{
    internal const string ModuleName = "webhooks";

    ModuleSchema ISchemaModule.Schema => new WebhooksSchema();

    internal override void Register(IServiceCollection services, IConfiguration? configuration, LeveeOptions options)
    {
        var webhooks = options.Module<WebhookOptions>();
        webhooks.Hold();
        services.AddSingleton(webhooks);
        // The sender runs its delivery alone, granted it by type, the app's policy still deciding; none, with none configured.
        options.ModuleSenders.Add(WebhookSender.Subject);
        if (webhooks.Delivery is { } delivery)
        {
            options.ModuleSends.Add(new ModuleSend(WebhookSender.Subject, delivery.Operation));
        }
        // In place of core's refusal, whichever of the two is registered first.
        services.Replace(ServiceDescriptor.Scoped<IWebhooks, PostgresWebhooks>());
        services.TryAddScoped<WebhooksAdmin>();
        services.AddScoped<IOperationHandler<Levee.Admin.ListWebhookDeliveries, Levee.Admin.AdminWebhookDeliveriesPage>, ListWebhookDeliveriesHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.ReplayWebhookDelivery, Levee.Admin.WebhookReplayOutcome>, ReplayWebhookDeliveryHandler>();
        services.TryAddSingleton<WebhookEvents>();
        services.TryAddSingleton<WebhookOutcomes>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IModuleCheck, WebhooksCheck>());
        services.TryAddSingleton(new WebhookTakers(services));
        // The webhook-id a tenant dedupes on is the event's id itself, never one made of it and the scope.
        services.AddLeveeEndpointProvider<WebhookEndpoints>(o => o.UnscopedKeys = true);
        // The inbox adds the endpoint's origin as who it's to; the body names no one.
        services.AddLeveeDelivery<WebhookEndpoints, WebhookBody>(nameof(WebhookEndpoints.DeliverAsync),
            body => new DevDelivery([]) { Subject = body.Type, Text = body.Data.GetRawText() });
    }

    void IJobsModule.Jobs(IOxbowBuilder oxbow)
    {
        oxbow.AddWorker<SendWebhooks, SendWebhooksWorker>();
        // On the upkeep's queue, which some process works and no long holder occupies; only where a delivery is declared, without
        // which nothing is subscribed.
        JobsUpkeep.OnQueue(oxbow.Services, (o, upkeep) =>
        {
            if (oxbow.Services.Select(d => d.ImplementationInstance).OfType<WebhookOptions>().FirstOrDefault() is { Delivery: not null } webhooks)
            {
                o.AddPeriodicJob("levee_webhooks_send", PeriodicSchedule.Every(webhooks.Every), () => new SendWebhooks(),
                    new InsertOptions { Queue = upkeep, MaxAttempts = 1 });
            }
        });
    }
}
