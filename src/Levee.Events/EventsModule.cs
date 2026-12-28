using Microsoft.Extensions.DependencyInjection.Extensions;
using System.ComponentModel;
using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;

[assembly: Levee.LeveeModule(typeof(Levee.Events.EventsModule), "events", Levee.EntityFrameworkCore.LeveeSchema.EventsVersion)]
[assembly: Levee.LeveeHandles(typeof(Levee.Admin.ListDrains))]
[assembly: Levee.LeveeHandles(typeof(Levee.Admin.ListRejectedEvents))]
[assembly: Levee.LeveeHandles(typeof(Levee.Admin.ReplayRejectedEvent))]

namespace Levee.Events;

/// <summary>
/// Product events' drains, a module of Levee's own: its tables installed by the owner's <c>LeveeSchema.Modules</c>, its drains
/// declared where the app composes (<c>o.Events(e => e.Drain(...))</c>), and each drain's committed side an Oxbow periodic job
/// that reads the audit past the drain's own cursor, one run at a time across every process, retried with Oxbow's backoff,
/// scheduled where a process adds Levee's jobs and works a queue; its observed side a buffer of its own in every process that
/// composes it. On Oxbow, since a loop of its own would run on every node at once. Composed by the generated
/// <c>LeveeComposition.Modules</c>, never by hand.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class EventsModule : LeveeModule, ISchemaModule, IJobsModule
{
    ModuleSchema ISchemaModule.Schema { get; } = new EventsSchema();

    internal override IEnumerable<string> DrainLogins(LeveeOptions options) =>
        options.Module<EventsOptions>().Drains.Select(d => d.Options.Login).Where(l => !string.IsNullOrWhiteSpace(l)).OfType<string>();

    /// <summary>
    /// Each drain the app declared, and what every process composing it needs of one: its data source, its observed side (a
    /// buffer, and its delivery) and that source's health. Its committed side is the queue's (<see cref="IJobsModule.Jobs"/>).
    /// </summary>
    internal override void Register(IServiceCollection services, IConfiguration? configuration, LeveeOptions options)
    {
        services.TryAddScoped<EventsAdmin>();
        services.AddScoped<IOperationHandler<Levee.Admin.ListDrains, IReadOnlyList<Levee.Admin.AdminDrain>>, ListDrainsHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.ListRejectedEvents, Levee.Admin.AdminRejectedEventsPage>, ListRejectedEventsHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.ReplayRejectedEvent, Levee.Admin.EventReplayOutcome>, ReplayRejectedEventHandler>();
        var drains = options.Module<EventsOptions>().Drains;
        if (drains.Count == 0)
        {
            return;
        }
        services.AddSingleton<Drains>();
        services.AddSingleton<DrainSources>();
        StartChecks.Add(services, DrainGrantedAtStart.Instance);
        // Each drain that takes observed events has a buffer of its own; with none, nothing is observed for them at all.
        services.AddSingleton(sp => new ObservedEvents(
            [.. sp.GetServices<DrainRegistration>().Where(r => r.Options.Filter.TakesObserved).Select(r => new ObservedBuffer(r.Name, r.Options.ObservedCapacity, r.Options.Filter.Takes))],
            sp.GetRequiredService<LeveeOptions>().AppVersion, [.. sp.GetServices<IObservedTap>()]));
        foreach (var registration in drains)
        {
            var drain = registration.Name;
            services.AddSingleton(registration);
            HeldConnection.Add(services, new HeldConnection($"drain:{drain}", $"the drain {drain}'s data source",
                sp => sp.GetRequiredService<DrainSources>()[drain] is var source ? new HeldDatabase(source, source.ConnectionString) : null));
            services.AddSingleton<IHostedService>(sp => new ObservedDelivery(registration, sp.GetRequiredService<Drains>(), sp.GetRequiredService<ObservedEvents>(),
                sp.GetRequiredService<ILogger<ObservedDelivery>>()));
        }
        // Off, nothing marks, sends or listens: no write is told of its commit.
        if (drains.Any(d => DrainWake.Wakes(d.Options)))
        {
            services.AddSingleton<DrainWakes>();
            services.AddSingleton<IAuditCommitted>(sp => sp.GetRequiredService<DrainWakes>());
            services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<DrainWakes>());
        }
    }

    /// <summary>
    /// Each drain's committed side: its job's worker, its hold on the drain checked at start, and its schedule where the process
    /// works a queue; once, however often Levee's jobs are added.
    /// </summary>
    void IJobsModule.Jobs(IOxbowBuilder oxbow)
    {
        var services = oxbow.Services;
        var drains = services.Select(d => d.ImplementationInstance).OfType<DrainRegistration>().ToList();
        if (drains.Count == 0 || services.Any(s => s.ServiceType == typeof(DrainEventsWorker)))
        {
            return;
        }
        oxbow.AddWorker<DrainEvents, DrainEventsWorker>();
        services.AddSingleton<DrainEventsWorker>();
        StartChecks.Add(services, new DrainHoldAtStart());
        if (drains.Any(d => DrainWake.Wakes(d.Options)))
        {
            services.AddSingleton<DrainWakeListener>();
            services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<DrainWakeListener>());
            StartChecks.Add(services, new DrainWakeAtStart());
        }
        // A process that works no queue schedules nothing: its observed events still go out on the drain's own role, and the
        // committed side is drained wherever a process works the queues.
        services.PostConfigure<OxbowOptions>(o =>
        {
            if (o.Queues.Count == 0)
            {
                return;
            }
            foreach (var registration in drains)
            {
                var drain = registration.Name;
                o.AddPeriodicJob(DrainWake.PeriodicName(drain), PeriodicSchedule.Every(registration.Options.Interval), () => new DrainEvents(drain),
                    DrainWake.Schedule(registration.Options, woken: false), true);
            }
        });
    }
}

/// <summary>The drains of product events the app declares, where it composes its operations: <c>o.Events(e => e.Drain(...))</c>.</summary>
public sealed class EventsOptions : LeveeModuleOptions
{
    public EventsOptions()
        : base("events")
    {
    }

    private readonly List<DrainRegistration> _drains = [];

    internal IReadOnlyList<DrainRegistration> Drains => _drains;

    /// <summary>
    /// A product-event drain, <paramref name="drain"/> by name. Drains are independent: each has its own cursor, buffer, filter
    /// and losses, so one that's slow or failing holds back no other.
    /// </summary>
    /// <param name="from">Where it starts the first time it runs: the audit's beginning (a warehouse's backfill), or now
    /// (a receiver that acts on what it's sent). Its cursor decides after that.</param>
    public EventsOptions Drain(string drain, EventsFrom from, Func<IServiceProvider, IEventDrain> create, Action<DrainOptions> configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(drain);
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new DrainOptions();
        configure(options);
        var connections = (string.IsNullOrWhiteSpace(options.Login) ? 0 : 1) + (string.IsNullOrWhiteSpace(options.ConnectionString) ? 0 : 1) + (options.DataSource is null ? 0 : 1);
        if (connections == 0)
        {
            throw new ArgumentException(DrainChecks.NoConnection.Format(drain), nameof(configure));
        }
        if (connections > 1)
        {
            throw new ArgumentException(DrainChecks.TwoConnections.Format(drain), nameof(configure));
        }
        if (options.Interval < TimeSpan.FromSeconds(1))
        {
            throw new ArgumentException(DrainChecks.IntervalUnderASecond.Format(drain, options.Interval), nameof(configure));
        }
        if (options.BatchSize < 1)
        {
            throw new ArgumentException(DrainChecks.BatchUnderOne.Format(drain, options.BatchSize), nameof(configure));
        }
        if (options.Attempts < 1)
        {
            throw new ArgumentException(DrainChecks.AttemptsUnderOne.Format(drain, options.Attempts), nameof(configure));
        }
        if (_drains.Any(d => d.Name == drain))
        {
            throw new ArgumentException(DrainChecks.NameTaken.Format(drain), nameof(drain));
        }
        _drains.Add(new DrainRegistration(drain, from, create, options));
        return this;
    }
}


/// <summary>How one drain reads the audit and its share of what's observed.</summary>
public sealed class DrainOptions
{
    /// <summary>
    /// The drain role's login, its key under <c>Postgres:Logins</c> (<c>drain</c>): the conventional shape, its data source made as
    /// every login's is (<c>LeveeDataSource.Create</c>), and what the Tool grants as the drain's role, read from the same
    /// declaration (<c>LeveeOwnerPlan</c>). Set this, <see cref="DataSource"/> or <see cref="ConnectionString"/>, one alone; with
    /// either of the others, the owner grants the role by hand.
    /// </summary>
    public string? Login { get; set; }

    /// <summary>
    /// The drain role's connection string, verified TLS outside Development as every data source is; <see cref="DataSource"/>
    /// is the shape, from the app's settings. A role of its own, granted <c>LeveeSchema.DrainGrants(role)</c>, which reads every
    /// scope's audit, its cursor and its rejections; it revokes nothing, so the role is a fresh one. Never the app's runtime
    /// role, which reads one scope at a time.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// The drain role's data source, where it's built rather than given as a string (<c>LeveeDataSource.Create(configuration,
    /// environment, "drain")</c>, or with callbacks a connection string can't carry): made once per process, and disposed with
    /// it. Set this or <see cref="ConnectionString"/>, never both.
    /// </summary>
    public Func<IServiceProvider, NpgsqlDataSource>? DataSource { get; set; }

    /// <summary>The schema Levee's objects are in.</summary>
    public string Schema { get; set; } = "public";

    /// <summary>How many audit records one read takes: at least one.</summary>
    public int BatchSize { get; set; } = 500;

    /// <summary>How often the drain's job runs: at least a second, as Oxbow's periodic schedule allows.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long one run of the job delivers before it ends and leaves the rest to the next, inside Oxbow's job timeout.</summary>
    public TimeSpan RunFor { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How many times in a row a batch may fail transiently before it's sent an event at a time, and an event failing alone
    /// while the rest of its batch is taken is rejected (recorded, counted, replayable): null, the default, for never, the batch
    /// retried whole however long. A refusal is sent an event at a time whatever this is. Set it only for a receiver that dedupes
    /// on <see cref="ProductEvent.EventId"/>: an event sent alone is a batch of its own id, and may repeat one whose answer was lost.
    /// </summary>
    public int? Attempts { get; set; }

    /// <summary>
    /// Whether a write that commits an event this drain may take starts its run at once, rather than at its next
    /// <see cref="Interval"/>: off unless set. Each process sends the wake after the commit, and a process working
    /// <see cref="Queue"/> enqueues the drain's job on it; the schedule stays, delivering what a wake missed (a process that died
    /// between the commit and the wake, one that polls only). Turn it on once every worker runs this release.
    /// </summary>
    public bool WakeOnCommit { get; set; }

    /// <summary>The queue the drain's job is enqueued on: one some process works.</summary>
    public string? Queue { get; set; }

    /// <summary>
    /// How long observed events gather in each process before they're sent, unless a batch fills first: with
    /// <see cref="Interval"/> and <see cref="BatchSize"/>, the latency what's downstream of the drain sees.
    /// </summary>
    public TimeSpan ObservedFlush { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How many observed events wait for this drain in each process before the newest are dropped and counted.</summary>
    public int ObservedCapacity { get; set; } = 10_000;

    /// <summary>What this drain takes: everything, unless narrowed.</summary>
    public DrainFilter Filter { get; } = new();
}
