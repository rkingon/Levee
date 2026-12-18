using System.ComponentModel;
using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Oxbow;

[assembly: Levee.LeveeModule(typeof(Levee.Inbound.InboundModule), Levee.Inbound.InboundSchema.Name, Levee.Inbound.InboundSchema.Version,
    Provides = [typeof(Levee.IInboundDeliveries)])]
[assembly: Levee.LeveeHandles(typeof(Levee.Admin.ListInboundDeliveries))]
[assembly: Levee.LeveeHandles(typeof(Levee.Admin.ReplayInboundDelivery))]

namespace Levee.Inbound;

/// <summary>
/// A vendor's deliveries, a module of Levee's own: the inbox its sources (<c>AddLeveeInbound</c>) keep what they accept in, its
/// tables installed by the owner's <c>LeveeSchema.Modules</c>; each delivery's processing, each poll and each held socket an
/// Oxbow job of its own kind, made by the inbox's functions alone; its webhook route the Host side's
/// (<c>Levee.Inbound.Host</c>). The binding a delivery holds its caller to stays the pipeline's, in Levee's core. Composed by the
/// generated <c>LeveeComposition.Modules</c>, never by hand.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class InboundModule : LeveeModule, ISchemaModule, IJobsModule
{
    ModuleSchema ISchemaModule.Schema { get; } = new InboundSchema();

    /// <summary>
    /// What every process composing it needs: the inbox and the roots read through the operation's own context, the acceptor,
    /// poller and holder its Host side and its jobs run, and its checks. Whatever sources the app registers, before or after.
    /// </summary>
    internal override void Register(IServiceCollection services, IConfiguration? configuration, LeveeOptions options)
    {
        services.TryAddScoped<IInbox, PostgresInbox>();
        services.TryAddScoped<IInboundRoots, PostgresInboundRoots>();
        services.TryAddSingleton<InboundRootProofs>();
        // In place of core's stand-in, whichever is registered first.
        services.Replace(ServiceDescriptor.Scoped<IInboundDeliveries, PostgresInboundDeliveries>());
        services.TryAddScoped<InboundAdmin>();
        services.AddScoped<IOperationHandler<Levee.Admin.ListInboundDeliveries, Levee.Admin.AdminInboundDeliveriesPage>, ListInboundDeliveriesHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.ReplayInboundDelivery, Levee.Admin.InboundReplayOutcome>, ReplayInboundDeliveryHandler>();
        services.TryAddSingleton<InboundAcceptor>();
        services.TryAddSingleton<IWebhookAcceptor>(sp => sp.GetRequiredService<InboundAcceptor>());
        services.TryAddSingleton<InboundPoller>();
        services.TryAddSingleton<InboundSocketHolder>();
        services.TryAddSingleton<IInboundDriver, InboundDriver>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, StartedChecksRun>());
        StartChecks.Add(services, InboundAtStart.Instance);
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IModuleCheck, InboundAtStartChecks>());
    }

    /// <summary>
    /// Each delivery's processing, each poll and each held socket on the queue: their workers, the queue they're sealed for,
    /// and where the process works a queue, the settling, each polled source's fan-out and each held source's supervisor;
    /// once, however often Levee's jobs are added.
    /// </summary>
    void IJobsModule.Jobs(IOxbowBuilder oxbow)
    {
        var services = oxbow.Services;
        if (services.Any(s => s.ServiceType == typeof(IInboundQueue)))
        {
            return;
        }
        oxbow.AddWorker<InboundJob, InboundJobWorker>();
        oxbow.AddWorker<SettleInbound, SettleInboundWorker>();
        oxbow.AddWorker<PollInbound, PollInboundWorker>();
        oxbow.AddWorker<PollInboundConnection, PollInboundConnectionWorker>();
        oxbow.AddWorker<SuperviseInboundSockets, SuperviseInboundSocketsWorker>();
        oxbow.AddWorker<HoldInboundSocket, HoldInboundSocketWorker>();
        services.AddSingleton<IInboundQueue, OxbowInboundQueue>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHeldQueues, InboundHeldQueues>());
        services.AddOptions<OxbowOptions>().PostConfigure<IEnumerable<IHeldQueues>>((o, heldQueues) =>
        {
            if (o.Queues.Count == 0)
            {
                return;
            }
            var sources = services.Select(d => d.ImplementationInstance).OfType<InboundSource>().ToList();
            // Only where a vendor's source is registered: an installation without one runs none of the inbox's functions.
            if (sources.Count > 0 && JobsUpkeep.Queue(o, heldQueues) is { } upkeep)
            {
                o.AddPeriodicJob("levee_inbound_settle", PeriodicSchedule.Every(SettleInboundWorker.Every), () => new SettleInbound(),
                    new InsertOptions { Queue = upkeep });
            }
            // One fan-out per polled source, on the queue its deliveries are processed on, which some process works; none where a
            // test's wire holds them, for the test to drive. Unique within an every only: a dead node's fan-out stays running
            // until Oxbow rescues it (an hour by default), and would block every later one as long. Two at once are safe:
            // levee_inbound_poll_due runs one per source at a time.
            var held = InboundFakes.HoldPolls(services.Select(d => d.ImplementationInstance).OfType<InboundPollsHeld>());
            foreach (var polled in sources.Where(s => !held && s.Options.Poll is not null))
            {
                var name = polled.Name;
                var every = polled.Options.Poll!.Every;
                o.AddPeriodicJob($"levee_inbound_poll:{name}", PeriodicSchedule.Every(every), () => new PollInbound(name),
                    new InsertOptions
                    {
                        Queue = polled.Options.Queue, MaxAttempts = 1,
                        Unique = new UniqueOptions { ByArgs = true, ByPeriod = every, ByState = PollInboundWorker.LiveStates },
                    });
            }
            // One supervisor per held source, on its deliveries' queue, never its holders' (each takes a worker for its term).
            // Unique within a lease, not while one runs: a dead node's supervisor stays running until Oxbow rescues it (an hour by
            // default), and would hold back every dead holder's replacement that long. Two at once are safe:
            // levee_inbound_socket_due runs one per source at a time.
            var sockets = InboundFakes.HoldSockets(services.Select(d => d.ImplementationInstance).OfType<InboundSocketsHeld>());
            foreach (var heldOpen in sources.Where(s => !sockets && s.Options.Socket is not null))
            {
                var name = heldOpen.Name;
                o.AddPeriodicJob($"levee_inbound_socket:{name}", PeriodicSchedule.Every(InboundSocketHolder.Supervision(heldOpen)), () => new SuperviseInboundSockets(name),
                    new InsertOptions
                    {
                        Queue = heldOpen.Options.Queue, MaxAttempts = 1,
                        Unique = new UniqueOptions { ByArgs = true, ByPeriod = InboundSocketHolder.Lease(heldOpen), ByState = PollInboundWorker.LiveStates },
                    });
            }
        });
    }
}

/// <summary>
/// <see cref="StartedChecks"/> run once the Host has started and every endpoint is mapped (a probe's path beside the app's
/// own), by whichever runner the Host has first: a Host with a source may compose no unit of work's package that runs them.
/// </summary>
internal sealed class StartedChecksRun(IServiceProvider services) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => StartedChecks.RunAsync(services);

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Each held source's holders' queue, each holder taking a worker for its term, and its deliveries' queue, which some process works.</summary>
internal sealed class InboundHeldQueues(IEnumerable<InboundSource> sources) : IHeldQueues
{
    public IEnumerable<(string Held, string Worked)> Queues =>
        sources.Where(s => s.Options.Socket is not null).Select(s => (s.Options.Socket!.Queue, s.Options.Queue));
}

/// <summary>A poll or a hold run now, as its job runs it, for a test's faked vendor (<see cref="IInboundDriver"/>).</summary>
internal sealed class InboundDriver(InboundPoller poller, InboundSocketHolder holder) : IInboundDriver
{
    public Task<PollEnd> PollAsync(InboundSource source, Guid connection, string? rootName, string? child, CancellationToken ct) =>
        poller.PollAsync(source, connection, rootName, null, child, ct);

    public Task<HoldEnd> HoldAsync(InboundSource source, Guid connection, CancellationToken ct) =>
        holder.HoldAsync(source, connection, over: null, run: null, ct);
}
