using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// Levee.Testing's hooks a test holds Levee's own paths with: a job's run held at the barrier for one operation in one scope
/// alone, Levee's failures made as Levee makes them, and the observed product events captured as Levee built them.
/// </summary>
public sealed class TestingHooksTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly MeterWire _wire = new();

    public void Dispose() => _wire.Dispose();

    private IHost Build(out JobBarrier barrier) => Build(out barrier, _ => { });

    private IHost Build(out JobBarrier barrier, Action<IServiceCollection> more, Action<LeveeOptions>? options = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, options);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddSingleton(new MeterDeclaration("probe.usage.tokens", "{token}", false, nameof(UsageMeter)));
        builder.Services.AddDataProtection();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o => o.Queues["default"] = new QueueOptions { MaxWorkers = 4 })
            .AddLeveeJobs().AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreOrRefuse>();
        builder.Services.AddLeveeProvider<MeterApi>(http => http.BaseAddress = new Uri("https://meter.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _wire);
        barrier = builder.Services.AddLeveeJobBarrier();
        more(builder.Services);
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static async Task EnqueueAsync(IHost host, string tenant, Member member, Guid id, bool reminder = false)
    {
        var queued = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new EnqueueMessage(id, tenant, EndWork.Succeeds, 3, null, reminder), member, Ct);
        Assert.True(queued.IsSuccess, queued.Error?.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_job_held_at_the_barrier_waits_in_its_scope_alone_until_its_released(bool reminder)
    {
        using var host = Build(out var barrier);
        await host.StartAsync(Ct);
        var (held, ada) = NewTenant();
        var (other, bob) = NewTenant();
        var (heldId, otherId) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        using var hold = reminder ? barrier.Hold<SendReminder>(held) : barrier.Hold<SendMessage>(held);

        await EnqueueAsync(host, held, ada, heldId, reminder);
        await EnqueueAsync(host, other, bob, otherId, reminder);
        await hold.ReachedAsync(Ct);
        await StepHosts.EventuallyAsync(() => Task.FromResult(Ends.Ran.ContainsKey(otherId)));

        // Mid-flight: queued, taken by a worker, and not yet run.
        Assert.False(Ends.Ran.ContainsKey(heldId));
        hold.Release();
        await StepHosts.EventuallyAsync(() => Task.FromResult(Ends.Ran.ContainsKey(heldId)));
        await host.StopAsync(Ct);
    }

    /// <summary>
    /// The capture sees what a drain would, and what no drain's filter takes: an adapter's usage report and a vendor's attempt,
    /// each under the call that made it; the one event a drain takes reaches it unchanged.
    /// </summary>
    [Fact]
    public async Task The_observed_events_capture_sees_a_usage_report_and_a_vendors_attempt_beside_a_drain()
    {
        var drain = new RecordingDrain();
        var name = $"d{Guid.CreateVersion7():N}";
        ObservedEventCapture observed = null!;
        using var host = Build(out _, services => observed = services.AddLeveeObservedEvents(),
            o => o.Events(e => e.Drain(name, EventsFrom.Now, _ => drain, x =>
            {
                x.ConnectionString = postgres.Drain;
                x.Filter.Where(p => p.Kind != "provider.attempt");
            })));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 2.5m);

        await dispatcher.SendAsync(new ReportProbeUsage(tenant, "probe.usage.tokens", 900m), ada, Ct);
        await dispatcher.SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);
        var usage = await observed.WaitForAsync("usage", e => e.Scope == tenant, Ct);
        var attempt = await observed.WaitForAsync("provider.attempt", e => e.Scope == tenant, Ct);
        await host.Services.GetServices<IHostedService>().OfType<ObservedDelivery>().Single(d => d.Drain == name)
            .PassAsync(host.Services.GetRequiredService<ObservedEvents>().Of(name), Ct);

        Assert.Equal(("probe.usage.tokens", "probe.usage_report", ada.Subject, "app"), (usage.Event, usage.Operation, usage.Subject, usage.Entry));
        Assert.Equal(new ProductEventUsage("probe.usage.tokens", "{token}", 900m), usage.Usage);
        Assert.Equal(("probe.meter_read", ada.Subject), (attempt.Operation, attempt.Subject));
        Assert.Contains(observed.OfKind("usage"), e => e.EventId == usage.EventId);
        Assert.DoesNotContain(observed.OfKind("usage"), e => e.Kind != "usage");
        Assert.Equal(usage, Assert.Single(drain.Events, e => e.Kind == "usage" && e.Scope == tenant));
        Assert.DoesNotContain(drain.Events, e => e.Kind == "provider.attempt");
    }

    [Fact]
    public async Task The_capture_sees_observed_events_where_the_only_drain_takes_committed_ones()
    {
        var name = $"d{Guid.CreateVersion7():N}";
        ObservedEventCapture observed = null!;
        using var host = Build(out _, services => observed = services.AddLeveeObservedEvents(),
            o => o.Events(e => e.Drain(name, EventsFrom.Now, _ => new RecordingDrain(), x =>
            {
                x.ConnectionString = postgres.Drain;
                x.Filter.Committed();
            })));
        var (tenant, ada) = NewTenant();

        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReportProbeUsage(tenant, "probe.usage.tokens", 1m), ada, Ct);

        Assert.Equal(tenant, (await observed.WaitForAsync("usage", e => e.Scope == tenant, Ct)).Scope);
        Assert.Empty(host.Services.GetRequiredService<ObservedEvents>().Drains);
    }

    /// <summary>A predicate that throws fails its own wait, whether the event was captured before the wait or after.</summary>
    [Fact]
    public async Task A_wait_whose_predicate_throws_fails_alike_before_and_after_the_event()
    {
        ObservedEventCapture observed = null!;
        using var host = Build(out _, s => observed = s.AddLeveeObservedEvents());
        var events = host.Services.GetRequiredService<ObservedEvents>();
        ProductEvent Event(string id) => new() { EventId = id, Source = "observed", Kind = "usage", Event = "probe.usage.tokens", At = DateTimeOffset.UtcNow };
        static bool Throws(ProductEvent e) => throw new InvalidOperationException(e.EventId);
        var before = $"before-{Guid.CreateVersion7():N}";
        events.Publish(Event(before));

        var scanned = await Assert.ThrowsAsync<InvalidOperationException>(() => observed.WaitForAsync("usage", e => e.EventId == before && Throws(e), Ct));
        var after = $"after-{Guid.CreateVersion7():N}";
        var waiting = observed.WaitForAsync("usage", e => e.EventId == after && Throws(e), Ct);
        events.Publish(Event(after));
        var published = await Assert.ThrowsAsync<InvalidOperationException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5), Ct));

        Assert.Equal((before, after), (scanned.Message, published.Message));
    }

    [Fact]
    public async Task Without_the_capture_or_a_drain_nothing_is_observed_and_the_capture_composed_twice_is_one()
    {
        using var bare = Build(out _);
        var services = new ServiceCollection();
        var once = services.AddLeveeObservedEvents();
        var twice = services.AddLeveeObservedEvents();
        ObservedEventCapture observed = null!;
        using var host = Build(out _, s =>
        {
            observed = s.AddLeveeObservedEvents();
            s.AddLeveeObservedEvents();
        });
        var (tenant, ada) = NewTenant();

        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReportProbeUsage(tenant, "probe.usage.tokens", 1m), ada, Ct);
        await observed.WaitForAsync("usage", e => e.Scope == tenant, Ct);

        Assert.Null(ObservedEvents.In(bare.Services));
        Assert.Same(once, twice);
        Assert.Single(observed.Events, e => e.Kind == "usage" && e.Scope == tenant);
    }

    /// <summary>An event published as a wait begins answers it, whichever comes first.</summary>
    [Fact]
    public async Task A_wait_is_answered_by_an_event_published_as_it_begins()
    {
        ObservedEventCapture observed = null!;
        using var host = Build(out _, s => observed = s.AddLeveeObservedEvents());
        var events = host.Services.GetRequiredService<ObservedEvents>();

        for (var i = 0; i < 200; i++)
        {
            var id = $"race-{i}-{Guid.CreateVersion7():N}";
            using var start = new Barrier(2);
            var waiting = Task.Run(() =>
            {
                start.SignalAndWait(Ct);
                return observed.WaitForAsync("usage", e => e.EventId == id, Ct);
            }, Ct);
            var publishing = Task.Run(() =>
            {
                start.SignalAndWait(Ct);
                events.Publish(new ProductEvent { EventId = id, Source = "observed", Kind = "usage", Event = "probe.usage.tokens", At = DateTimeOffset.UtcNow });
            }, Ct);
            await publishing;

            Assert.Equal(id, (await waiting.WaitAsync(TimeSpan.FromSeconds(5), Ct)).EventId);
        }
    }

    [Fact]
    public void A_refusal_made_for_a_test_is_levees_own_code_as_the_kind_levee_answers_it_as()
    {
        var unavailable = LeveeRefusals.Of(LeveeErrors.ProviderUnavailable);
        var holder = LeveeRefusals.Of(LeveeErrors.HolderElsewhere, "Not this holder.");
        var bug = LeveeRefusals.Internal();
        var repeated = LeveeRefusals.Internal("trace-1", repeats: true);
        var thrown = LeveeRefusals.Failed(holder);

        Assert.Equal((ErrorKind.Unavailable, true), (unavailable.Kind, unavailable.Transient));
        Assert.Equal((ErrorKind.Forbidden, "Not this holder."), (holder.Kind, holder.Message));
        Assert.Equal((ErrorKind.Internal, true, 32), (bug.Kind, bug.Transient, bug.Trace!.Length));
        Assert.Equal((ErrorKind.Internal, false, "trace-1"), (repeated.Kind, repeated.Transient, repeated.Trace));
        Assert.Same(holder, thrown.Error);
        Assert.Null(thrown.InnerException);
        Assert.Contains("Fix: a code of LeveeErrors", Assert.Throws<ArgumentException>(() => LeveeRefusals.Of("access.denied")).Message, StringComparison.Ordinal);
        Assert.Contains("Fix: LeveeRefusals.Internal()", Assert.Throws<ArgumentException>(() => LeveeRefusals.Of(LeveeErrors.Internal)).Message, StringComparison.Ordinal);
    }
}
