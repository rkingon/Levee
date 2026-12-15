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
        // In place of core's refusal, whichever of the two is registered first.
        services.Replace(ServiceDescriptor.Scoped<IWebhooks, PostgresWebhooks>());
        services.TryAddSingleton<WebhookEvents>();
        services.TryAddSingleton<WebhookOutcomes>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IModuleCheck, WebhooksCheck>());
        // The webhook-id a tenant dedupes on is the event's id itself, never one made of it and the scope.
        services.AddLeveeEndpointProvider<WebhookEndpoints>(o => o.UnscopedKeys = true);
    }

    void IJobsModule.Jobs(IOxbowBuilder oxbow)
    {
        oxbow.AddWorker<SendWebhooks, SendWebhooksWorker>();
        // Only where the process works a queue, on the first, as Levee's own upkeep is, so some process works it; and only where a
        // delivery is declared, without which nothing is subscribed.
        oxbow.Services.PostConfigure<OxbowOptions>(o =>
        {
            if (o.Queues.Count > 0 && oxbow.Services.Select(d => d.ImplementationInstance).OfType<WebhookOptions>().FirstOrDefault() is { Delivery: not null } webhooks)
            {
                o.AddPeriodicJob("levee_webhooks_send", PeriodicSchedule.Every(webhooks.Every), () => new SendWebhooks(),
                    new InsertOptions { Queue = o.Queues.Keys.Order(StringComparer.Ordinal).First(), MaxAttempts = 1 });
            }
        });
    }
}
