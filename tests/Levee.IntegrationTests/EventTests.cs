using System.Text.Json;
using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>A drain that keeps what it's sent, and does what a test tells it to first: fail, wait, or reject.</summary>
internal sealed class RecordingDrain : IEventDrain
{
    private readonly Lock _lock = new();
    private readonly List<EventBatch> _batches = [];

    public Func<EventBatch, CancellationToken, Task>? Before { get; set; }

    public IReadOnlyList<EventBatch> Batches
    {
        get
        {
            lock (_lock)
            {
                return [.. _batches];
            }
        }
    }

    public IReadOnlyList<ProductEvent> Events => [.. Batches.SelectMany(b => b.Events)];

    public async Task DeliverAsync(EventBatch batch, CancellationToken ct)
    {
        if (Before is { } before)
        {
            await before(batch, ct);
        }
        lock (_lock)
        {
            _batches.Add(batch);
        }
    }
}

public sealed class EventTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(params (string Name, EventsFrom From, IEventDrain Drain, Action<DrainOptions>? More)[] drains) => Build(works: true, drains);

    /// <param name="works">Whether the Host works the queues; one that only serves requests has no jobs role (<c>AddLeveeOxbow(jobs: null)</c>).</param>
    private IHost Build(bool works, params (string Name, EventsFrom From, IEventDrain Drain, Action<DrainOptions>? More)[] drains)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Events(e =>
        {
            foreach (var (name, from, drain, more) in drains)
            {
                e.Drain(name, from, _ => drain, d =>
                {
                    d.ConnectionString = postgres.Drain;
                    more?.Invoke(d);
                });
            }
        }));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(works ? postgres.JobsSource : null).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static Task<int?> RunAsync(IHost host, string drain) => host.Services.GetRequiredService<DrainEventsWorker>().RunAsync(drain, Ct);

    private static Task ObserveAsync(IHost host, string drain, CancellationToken? ct = null) =>
        host.Services.GetServices<IHostedService>().OfType<ObservedDelivery>().Single(d => d.Drain == drain)
            .PassAsync(host.Services.GetRequiredService<ObservedEvents>().Of(drain), ct ?? Ct);

    private static string Name() => $"d{Guid.CreateVersion7():N}";

    [Fact]
    public async Task A_committed_write_is_its_audit_record_stamped_redacted_and_with_the_events_its_handler_tracked()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));
        await RunAsync(host, name);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "hello there"), ada, Ct)).Value;
        await RunAsync(host, name);

        var mine = drain.Events.Where(e => e.Scope == tenant).ToList();
        var created = Assert.Single(mine, e => e.Kind == "operation");
        Assert.Equal(("committed", "notes.create", "notes.create", "ok"), (created.Source, created.Event, created.Operation, created.Outcome));
        Assert.Equal((ada.Subject, "user", "app"), (created.Subject, created.SubjectKind, created.Entry));
        Assert.True(created.Is<CreateNote>());
        Assert.Equal("hello there", created.Input!.Value.GetProperty("text").GetString());
        Assert.Equal(note.Version, created.Result!.Value.GetProperty("version").GetUInt32());
        var aggregate = Assert.Single(created.Aggregates);
        Assert.Equal(("notes", note.Id.ToString(), null, (long?)note.Version), (aggregate.Table, aggregate.Id, aggregate.VersionFrom, aggregate.VersionTo));
        var written = Assert.Single(mine, e => e.Kind == "custom");
        Assert.Equal(("Note Written", $"{created.EventId}:1"), (written.Event, written.EventId));
        Assert.True(written.Is<NoteWritten>());
        // Personal on the declared event, as on an input: the audit never holds it, so no drain can.
        Assert.Equal("[personal]", written.Properties!.Value.GetProperty("text").GetString());
        Assert.Equal(2, written.Properties!.Value.GetProperty("words").GetInt32());
    }

    [Fact]
    public async Task A_transaction_that_took_a_lower_id_and_commits_after_a_later_one_holds_nothing_back_and_is_delivered_not_skipped()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));
        await RunAsync(host, name);
        var (tenant, ada) = NewTenant();
        var longId = Guid.CreateVersion7();
        // Holds an audit record, uncommitted, written by a transaction older than the write that commits after it.
        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var slow = await owner.BeginTransactionAsync(Ct);
        await using (var write = new NpgsqlCommand($"""
            select set_config('levee.scope', '{tenant}', true);
            select levee_audit_write('{longId}', '{tenant}', 'slow@{tenant}', 'probe.slow', '{"{}"}'::jsonb);
            """, owner, slow))
        {
            await write.ExecuteNonQueryAsync(Ct);
        }

        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "later"), ada, Ct);
        await RunAsync(host, name);

        // The later write is delivered while the older transaction still runs; that one is read once it commits.
        Assert.Equal(["notes.create"], drain.Events.Where(e => e.Scope == tenant && e.Kind == "operation").Select(e => e.Operation));
        Assert.False(Telemetry.Lag(name, NullLogger()).Held);

        await slow.CommitAsync(Ct);
        await RunAsync(host, name);

        var mine = drain.Events.Where(e => e.Scope == tenant && e.Kind == "operation").Select(e => e.Operation).ToList();
        Assert.Equal(["notes.create", "probe.slow"], mine);
        Assert.Equal(0, Telemetry.Lag(name, NullLogger()).Seconds);
    }

    [Fact]
    public async Task Delivery_isnt_commit_order_and_an_aggregates_versions_put_its_writes_in_order()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));
        await RunAsync(host, name);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "first"), ada, Ct)).Value;
        EditLateGate.Reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        EditLateGate.Go = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // The late edit takes its transaction's id first, then waits while another edit commits, and commits after it.
        var late = dispatcher.SendAsync(new EditLate(note.Id, tenant, "third"), ada, Ct);
        await EditLateGate.Reached.Task.WaitAsync(Ct);
        var edited = (await dispatcher.SendAsync(new EditNote(note.Id, tenant, "second", note.Version), ada, Ct)).Value;
        EditLateGate.Go.SetResult();
        Assert.True((await late).IsSuccess);
        await RunAsync(host, name);

        var touching = drain.Events.Where(e => e.Kind == "operation" && e.Aggregates.Any(a => a.Id == note.Id.ToString())).ToList();
        // Delivered in the order the transactions took their ids: the late edit, which committed last, comes before the edit.
        Assert.Equal(["notes.create", "probe.edit_late", "notes.edit"], touching.Select(e => e.Operation));
        // Each write's version_from is the version_to of the one it followed: a reader orders the aggregate's writes by that chain.
        var versions = touching.ToDictionary(e => e.Operation!, e => e.Aggregates.Single(a => a.Id == note.Id.ToString()));
        Assert.Equal((null, (long?)note.Version), (versions["notes.create"].VersionFrom, versions["notes.create"].VersionTo));
        Assert.Equal(((long?)note.Version, (long?)edited.Version), (versions["notes.edit"].VersionFrom, versions["notes.edit"].VersionTo));
        Assert.Equal((long?)edited.Version, versions["probe.edit_late"].VersionFrom);
        var chain = new List<string>();
        for (long? at = null; touching.FirstOrDefault(e => versions[e.Operation!].VersionFrom == at && !chain.Contains(e.Operation!)) is { } next;
            at = versions[next.Operation!].VersionTo)
        {
            chain.Add(next.Operation!);
        }
        Assert.Equal(["notes.create", "notes.edit", "probe.edit_late"], chain);
    }

    [Fact]
    public async Task One_drain_failing_or_blocked_holds_back_nothing_of_anothers_committed_or_observed()
    {
        var (steady, stuck) = (new RecordingDrain(), new RecordingDrain());
        var (steadyName, stuckName) = (Name(), Name());
        using var host = Build((steadyName, EventsFrom.Now, steady, null), (stuckName, EventsFrom.Now, stuck, o => o.ObservedCapacity = 2));
        await RunAsync(host, steadyName);
        await RunAsync(host, stuckName);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "one"), ada, Ct);
        for (var i = 0; i < 5; i++)
        {
            await dispatcher.SendAsync(new ListNotes(tenant), ada, Ct);
        }
        // Its buffer is its own: full at two, it drops three of its own, and the other's holds all five.
        var observed = host.Services.GetRequiredService<ObservedEvents>();
        Assert.Equal(3, observed.Of(stuckName).TakeDropped());
        Assert.Equal(0, observed.Of(steadyName).TakeDropped());

        stuck.Before = (_, ct) => Task.Delay(Timeout.Infinite, ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var blockedCommitted = host.Services.GetRequiredService<DrainEventsWorker>().RunAsync(stuckName, stop.Token);
        var blockedObserved = ObserveAsync(host, stuckName, stop.Token);
        await RunAsync(host, steadyName);
        await ObserveAsync(host, steadyName);

        Assert.Contains(steady.Events, e => e.Scope == tenant && e.Source == "committed" && e.Operation == "notes.create");
        Assert.Equal(5, steady.Events.Count(e => e.Scope == tenant && e.Source == "observed" && e.Operation == "notes.list"));
        Assert.Empty(stuck.Events);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blockedCommitted);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blockedObserved);

        // Failing rather than waiting, it's the same: its own run throws for Oxbow to retry, and the other is delivered.
        stuck.Before = (_, _) => throw new InvalidOperationException("the receiver is down");
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "two"), ada, Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(host, stuckName));
        await RunAsync(host, steadyName);
        Assert.Equal(2, steady.Events.Count(e => e.Scope == tenant && e.Operation == "notes.create" && e.Kind == "operation"));
    }

    [Fact]
    public async Task A_filter_selects_by_type_before_anything_is_buffered_and_what_it_leaves_out_still_moves_the_cursor()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, o => o.Filter.Committed().On<EditNote>()));
        await RunAsync(host, name);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "one"), ada, Ct)).Value;
        await dispatcher.SendAsync(new EditNote(note.Id, tenant, "two", note.Version), ada, Ct);
        await dispatcher.SendAsync(new ListNotes(tenant), ada, Ct);
        await RunAsync(host, name);

        // Committed only: no buffer of observed events is kept for it at all.
        Assert.DoesNotContain(host.Services.GetRequiredService<ObservedEvents>().Drains, d => d.Drain == name);
        var mine = Assert.Single(drain.Events, e => e.Scope == tenant);
        Assert.Equal("Note Edited", mine.Event);
        Assert.True(mine.Is<EditNote>());
        // What it left out is behind its cursor all the same: the next run reads none of it again.
        Assert.Equal(0, await RunAsync(host, name));
        Assert.Equal("", await postgres.TextAsync("select coalesce(max(pass::text), '') from levee_event_cursor where drain = $1", name));
    }

    [Fact]
    public void A_filter_naming_what_is_never_an_event_is_refused_as_the_drains_are_made()
    {
        using var ignored = Build((Name(), EventsFrom.Now, new RecordingDrain(), o => o.Filter.On<NoteHistory>()));
        var refused = Assert.Throws<InvalidOperationException>(() => ignored.Services.GetRequiredService<Drains>()["x"]);
        Assert.Contains("[ProductEvent(Ignore = true)]", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);

        using var unknown = Build((Name(), EventsFrom.Now, new RecordingDrain(), o => o.Filter.On<NoteView>()));
        var neither = Assert.Throws<InvalidOperationException>(() => unknown.Services.GetRequiredService<Drains>()["x"]);
        Assert.Contains("neither an operation in the catalog nor a [ProductEvent] record", neither.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_drain_from_now_is_sent_no_history_and_one_from_the_beginning_is_sent_all_of_it()
    {
        var (now, all) = (new RecordingDrain(), new RecordingDrain());
        var (nowName, allName) = (Name(), Name());
        var (tenant, ada) = NewTenant();
        using (var before = Build())
        {
            await before.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "history"), ada, Ct);
        }
        using var host = Build((nowName, EventsFrom.Now, now, null), (allName, EventsFrom.Beginning, all, o => o.BatchSize = 5000));
        foreach (var started in host.Services.GetServices<IHostedService>().OfType<ObservedDelivery>())
        {
            await started.StartAsync(Ct);
        }
        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "news"), ada, Ct);
        await RunAsync(host, nowName);
        await RunAsync(host, allName);

        string[] Texts(RecordingDrain drain) =>
            [.. drain.Events.Where(e => e.Scope == tenant && e.Kind == "operation").Select(e => e.Input!.Value.GetProperty("text").GetString()!)];
        Assert.Equal(["news"], Texts(now));
        Assert.Equal(["history", "news"], Texts(all));
    }

    [Fact]
    public async Task What_a_drain_rejects_for_good_is_recorded_counted_and_skipped_and_a_failure_that_isnt_never_skips()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));
        await RunAsync(host, name);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var poison = Guid.CreateVersion7();
        await dispatcher.SendAsync(new CreateNote(poison, tenant, "poison"), ada, Ct);
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "fine"), ada, Ct);

        // A failure the drain doesn't call permanent is retried, however often: nothing moves, nothing is skipped.
        drain.Before = (_, _) => throw new TimeoutException("the receiver is slow");
        await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(host, name));
        await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(host, name));
        Assert.Empty(drain.Events);

        drain.Before = (batch, _) =>
        {
            var bad = batch.Events.Where(e => e.Aggregates.Any(a => a.Id == poison.ToString())).Select(e => e.EventId).ToList();
            return bad.Count > 0 ? throw new ProductEventsRejectedException(bad, "the receiver refuses this payload") : Task.CompletedTask;
        };
        await RunAsync(host, name);
        await RunAsync(host, name);

        var texts = drain.Events.Where(e => e.Scope == tenant && e.Kind == "operation").Select(e => e.Input!.Value.GetProperty("text").GetString()).ToList();
        Assert.Equal(["fine"], texts);
        Assert.Equal(1, await postgres.CountAsync(
            "select count(*) from levee_event_rejected where drain = $1 and reason = 'the receiver refuses this payload' and event->'input'->>'text' = 'poison'", name));
    }

    [Fact]
    public async Task Two_runs_of_one_drain_never_deliver_at_once()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));
        await RunAsync(host, name);
        var (tenant, ada) = NewTenant();
        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "once"), ada, Ct);
        var delivering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        drain.Before = async (_, ct) =>
        {
            delivering.TrySetResult();
            await release.Task.WaitAsync(ct);
        };

        // As a second host's run of the same drain would: one holds it, and the other finds it held and does nothing.
        using var other = Build((name, EventsFrom.Now, drain, null));
        var first = RunAsync(host, name);
        await delivering.Task.WaitAsync(Ct);
        Assert.Null(await RunAsync(other, name));
        release.SetResult();
        await first;

        Assert.Single(drain.Events, e => e.Scope == tenant && e.Kind == "operation");
    }

    [Fact]
    public async Task A_read_a_refusal_and_a_failed_write_are_observed_and_a_rolled_back_write_sends_nothing()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));
        await RunAsync(host, name);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (other, _) = NewTenant();
        var id = Guid.CreateVersion7();

        await dispatcher.SendAsync(new CreateNote(id, tenant, "kept"), ada, Ct);
        await dispatcher.SendAsync(new ListNotes(tenant), ada, Ct);
        await dispatcher.SendAsync(new ListNotes(other), ada, Ct);
        await dispatcher.SendAsync(new NoteHistory(id, tenant), ada, Ct);
        // Tracked, then refused by the store as it flushes: rolled back, so what it tracked is never sent.
        var again = await dispatcher.SendAsync(new CreateNote(id, tenant, "again"), ada, Ct);
        Assert.False(again.IsSuccess);
        await RunAsync(host, name);
        await ObserveAsync(host, name);

        var read = Assert.Single(drain.Events, e => e.Operation == "notes.list" && e.Scope == tenant);
        Assert.Equal(("observed", "ok"), (read.Source, read.Outcome));
        Assert.Equal("kept", read.Result!.Value[0].GetProperty("text").GetString());
        var refused = Assert.Single(drain.Events, e => e.Operation == "notes.list" && e.Scope == other);
        Assert.Equal(("refused", "forbidden", "access.tenant"), (refused.Outcome, refused.ErrorKind, refused.ErrorCode));
        // A history read is declared no event.
        Assert.DoesNotContain(drain.Events, e => e.Operation == "notes.history");
        var failed = Assert.Single(drain.Events, e => e.Operation == "notes.create" && e.Source == "observed" && e.Scope == tenant);
        Assert.Equal("refused", failed.Outcome);
        Assert.Single(drain.Events, e => e.Kind == "custom" && e.Scope == tenant);
        Assert.Single(drain.Events, e => e.Kind == "operation" && e.Source == "committed" && e.Scope == tenant);
    }

    [Fact]
    public async Task A_held_calls_events_carry_its_holder_committed_and_observed_and_an_unheld_calls_carry_none()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));
        await RunAsync(host, name);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (other, _) = NewTenant();
        var agent = new TenantAgent($"agent-1@{tenant}", tenant, "agent:1");

        Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "by the agent"), agent, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "by ada"), ada, Ct)).IsSuccess);
        await dispatcher.SendAsync(new ListNotes(tenant), agent, Ct);
        await dispatcher.SendAsync(new ListNotes(other), agent, Ct);
        await RunAsync(host, name);
        await ObserveAsync(host, name);

        var written = drain.Events.Where(e => e.Source == "committed" && e.Scope == tenant).ToList();
        Assert.Equal(["agent:1", "agent:1"], written.Where(e => e.Subject == agent.Subject).Select(e => e.Holder));
        Assert.Equal([null, null], written.Where(e => e.Subject == ada.Subject).Select(e => e.Holder));
        Assert.Equal("agent:1", Assert.Single(drain.Events, e => e.Operation == "notes.list" && e.Scope == tenant).Holder);
        // Refused another tenant before it had a scope: a holder names no one outside its scope.
        var refused = Assert.Single(drain.Events, e => e.Operation == "notes.list" && e.Subject == agent.Subject && e.Outcome == "refused");
        Assert.Equal((null, null), (refused.Scope, refused.Holder));
    }

    [Fact]
    public async Task A_host_that_works_no_queue_drains_what_it_observes_and_leaves_what_committed_to_the_one_that_does()
    {
        var (reads, writes) = (new RecordingDrain(), new RecordingDrain());
        var (readsName, writesName) = (Name(), Name());
        using var requests = Build(works: false, (readsName, EventsFrom.Now, reads, null), (writesName, EventsFrom.Now, writes, null));
        using var worker = Build((readsName, EventsFrom.Now, reads, null), (writesName, EventsFrom.Now, writes, null));
        // Its start checks pass: it schedules no drain's job, which would need the jobs role it doesn't hold.
        await requests.StartAsync(Ct);
        try
        {
            var periodic = requests.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<global::Oxbow.OxbowOptions>>().Value.PeriodicJobs;
            Assert.DoesNotContain(periodic, p => p.Name?.StartsWith("levee-events:", StringComparison.Ordinal) == true);
            await RunAsync(worker, readsName);
            await RunAsync(worker, writesName);
            var dispatcher = requests.Services.GetRequiredService<Dispatcher>();
            var (tenant, ada) = NewTenant();

            await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "kept"), ada, Ct);
            await dispatcher.SendAsync(new ListNotes(tenant), ada, Ct);
            await ObserveAsync(requests, readsName);
            await ObserveAsync(requests, writesName);
            await RunAsync(worker, writesName);

            foreach (var drain in new[] { reads, writes })
            {
                Assert.Single(drain.Events, e => e.Operation == "notes.list" && e.Scope == tenant && e.Source == "observed");
            }
            Assert.Single(writes.Events, e => e.Kind == "operation" && e.Operation == "notes.create" && e.Scope == tenant && e.Source == "committed");
        }
        finally
        {
            await requests.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task An_upgrade_rewrites_no_record_and_a_drain_from_the_beginning_reads_those_from_before_by_time_then_the_rest_by_transaction()
    {
        const string schema = "events_upgrade";
        var (tenant, _) = NewTenant();
        // An installation from before the audit kept each record's transaction.
        await postgres.ExecuteAsync($"""
            create schema {schema};
            {LeveeSchema.Create(schema)}
            alter table {schema}.levee_audit drop column txid;
            """);
        Task WriteAsync(string operation) => postgres.ExecuteAsync($"""
            begin;
            select set_config('levee.scope', '{tenant}', true);
            select {schema}.levee_audit_write('{Guid.CreateVersion7()}', '{tenant}', 'x', '{operation}', '{"{}"}'::jsonb);
            commit;
            """);
        foreach (var operation in new[] { "probe.before1", "probe.before2", "probe.before3" })
        {
            await WriteAsync(operation);
        }
        var stored = await postgres.TextAsync($"select pg_relation_filenode('{schema}.levee_audit')::text");

        // A drain role is one installation's, as the runtime role is: this schema's has its own.
        await postgres.ExecuteAsync($"create role {schema}_drain login password 'drain'; " + LeveeSchema.Upgrade(schema) + LeveeSchema.Modules(LeveeComposition.Modules, schema)
            + LeveeSchema.DrainGrants($"{schema}_drain", schema));

        // History is immutable: the table isn't rewritten, and what was there keeps no transaction id.
        Assert.Equal(stored, await postgres.TextAsync($"select pg_relation_filenode('{schema}.levee_audit')::text"));
        Assert.Equal(3, await postgres.CountAsync($"select count(*) from {schema}.levee_audit where txid is null"));
        await WriteAsync("probe.after1");
        await WriteAsync("probe.after2");
        Assert.Equal(2, await postgres.CountAsync($"select count(*) from {schema}.levee_audit where txid is not null"));

        // The first batch's answer is lost: the retry delivers that same range, and nothing is skipped or sent twice after it.
        var (drain, name) = (new RecordingDrain(), Name());
        var lost = new List<EventBatch>();
        drain.Before = (batch, _) =>
        {
            if (lost.Count == 0)
            {
                lost.Add(batch);
                throw new TimeoutException("written, and its answer lost");
            }
            return Task.CompletedTask;
        };
        using var host = Build((name, EventsFrom.Beginning, drain, o =>
        {
            o.Schema = schema;
            o.BatchSize = 2;
            o.ConnectionString = new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = $"{schema}_drain", Password = "drain" }.ConnectionString;
        }));
        await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(host, name));
        await RunAsync(host, name);

        Assert.Equal(["probe.before1", "probe.before2", "probe.before3", "probe.after1", "probe.after2"],
            drain.Events.Where(e => e.Scope == tenant).Select(e => e.Operation));
        Assert.Equal(lost[0].Id, drain.Batches[0].Id);
        Assert.Equal(lost[0].Events.Select(e => e.EventId), drain.Batches[0].Events.Select(e => e.EventId));
    }

    [Fact]
    public async Task A_committed_write_sent_over_http_keeps_its_route_and_is_answered_ok()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));
        await RunAsync(host, name);
        var (tenant, _) = NewTenant();
        await postgres.ExecuteAsync($"""
            begin;
            select set_config('levee.scope', '{tenant}', true);
            select levee_audit_write('{Guid.CreateVersion7()}', '{tenant}', 'x', 'notes.create', '{"{}"}'::jsonb, '[]'::jsonb,
              '{"{"}"entry":"http","http":{"{"}"route":"/ops/{"{"}name{"}"}","method":"POST"{"}"}{"}"}'::jsonb);
            commit;
            """);

        await RunAsync(host, name);

        var written = Assert.Single(drain.Events, e => e.Scope == tenant);
        Assert.Equal(("http", new ProductEventHttp("/ops/{name}", "POST", 200)), (written.Entry, written.Http));
    }

    [Fact]
    public async Task A_record_written_by_an_earlier_releases_writer_is_drained_too()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));
        await RunAsync(host, name);
        var (tenant, _) = NewTenant();
        await postgres.ExecuteAsync($"""
            begin;
            select set_config('levee.scope', '{tenant}', true);
            select levee_audit_write('{Guid.CreateVersion7()}', '{tenant}', 'old@{tenant}', 'probe.old', '{"{\"a\":1}"}'::jsonb);
            commit;
            """);
        await RunAsync(host, name);

        var old = Assert.Single(drain.Events, e => e.Scope == tenant);
        Assert.Equal(("probe.old", null, null), (old.Operation, old.SubjectKind, old.Entry));
        Assert.Equal(1, old.Input!.Value.GetProperty("a").GetInt32());
    }

    [Fact]
    public async Task The_drains_role_reads_every_scopes_audit_and_nothing_else_and_is_never_the_runtime_role()
    {
        var (tenant, ada) = NewTenant();
        using (var host = Build())
        {
            await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "read by the drain"), ada, Ct);
        }
        await using var drain = new NpgsqlConnection(postgres.Drain);
        await drain.OpenAsync(Ct);
        async Task<PostgresException?> Refused(string sql)
        {
            await using var command = new NpgsqlCommand(sql, drain);
            try
            {
                await command.ExecuteNonQueryAsync(Ct);
                return null;
            }
            catch (PostgresException e)
            {
                return e;
            }
        }

        // No scope set, and still every scope's records: the drain's own policy.
        await using (var read = new NpgsqlCommand("select count(*) from levee_audit where scope = $1", drain) { Parameters = { new() { Value = tenant } } })
        {
            Assert.Equal(1L, await read.ExecuteScalarAsync(Ct));
        }
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Refused("select * from notes"))?.SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Refused(
            $"insert into levee_audit (id, at, subject, operation, input) values ('{Guid.CreateVersion7()}', now(), 'x', 'x', '{{}}')"))?.SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Refused(
            $"select levee_audit_write('{Guid.CreateVersion7()}', null, 'x', 'x', '{{}}'::jsonb)"))?.SqlState);
        var runtime = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.DrainGrants("app")));
        Assert.Contains("runtime role", runtime.MessageText, StringComparison.Ordinal);
        var jobs = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.DrainGrants("jobs")));
        Assert.Contains("jobs is the jobs role", jobs.MessageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_drains_the_jobs_and_the_runtime_role_each_reach_only_their_own()
    {
        async Task<string?> As(string connection, string sql)
        {
            await using var session = new NpgsqlConnection(connection);
            await session.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, session);
            try
            {
                await command.ExecuteNonQueryAsync(Ct);
                return null;
            }
            catch (PostgresException e)
            {
                return e.SqlState;
            }
        }
        const string denied = PostgresErrorCodes.InsufficientPrivilege;

        // The drain: the audit and its own tables, never the queue it's run from.
        Assert.Null(await As(postgres.Drain, "select 1 from levee_audit"));
        Assert.Equal(denied, await As(postgres.Drain, "select 1 from oxbow_job"));
        // The jobs role: the queue, never the audit a drain reads or its place in it.
        Assert.Null(await As(postgres.Jobs, "select 1 from oxbow_job"));
        Assert.Equal(denied, await As(postgres.Jobs, "select 1 from levee_audit"));
        Assert.Equal(denied, await As(postgres.Jobs, "select 1 from levee_event_cursor"));
        // The runtime role: its scope's audit, never a drain's cursor or rejections.
        Assert.Equal(denied, await As(postgres.App, "select 1 from levee_event_cursor"));
        Assert.Equal(denied, await As(postgres.App, "select 1 from levee_event_rejected"));
    }

    [Fact]
    public async Task A_role_reused_for_a_drain_is_reset_to_the_drains_access_alone_however_often_its_granted()
    {
        var (tenant, ada) = NewTenant();
        using (var host = Build())
        {
            await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "read by the reused drain"), ada, Ct);
        }
        var role = $"reused_{Guid.CreateVersion7():N}"[..30];
        var elsewhere = $"elsewhere_{Guid.CreateVersion7():N}"[..30];
        // What an earlier setup left it: an app table, another schema's table, and the defaults that would grant it the next one.
        await postgres.ExecuteAsync($"""
            create role {role} login password 'reused' nosuperuser nobypassrls nocreaterole nocreatedb;
            create schema {elsewhere};
            create table {elsewhere}.ledger (id int);
            grant usage on schema {elsewhere} to {role};
            grant select, insert on {elsewhere}.ledger to {role};
            grant select, update on notes to {role};
            alter default privileges in schema {elsewhere} grant select on tables to {role};
            """);

        await postgres.ExecuteAsync(LeveeSchema.DrainGrants(role));
        await postgres.ExecuteAsync(LeveeSchema.DrainGrants(role));
        await postgres.ExecuteAsync($"create table {elsewhere}.later (id int);");

        // As the role itself: the drain's tables, as the drain uses them, and nothing it held before.
        await using var reused = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = role, Password = "reused" }.ConnectionString);
        await reused.OpenAsync(Ct);
        async Task<string?> As(string sql)
        {
            await using var command = new NpgsqlCommand(sql, reused);
            try
            {
                await command.ExecuteNonQueryAsync(Ct);
                return null;
            }
            catch (PostgresException e)
            {
                return e.SqlState;
            }
        }
        Assert.Null(await As($"select 1 from levee_audit where scope = '{tenant}'"));
        Assert.Null(await As("select 1 from levee_audit_aggregate"));
        Assert.Null(await As($"insert into levee_event_cursor (drain) values ('{role}'); update levee_event_cursor set id = id where drain = '{role}'"));
        Assert.Null(await As("select 1 from levee_event_rejected"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await As("select 1 from notes"));
        // The schema's usage is revoked too, which would deny these whatever the tables' own grants: their ACLs are asked instead.
        Assert.Equal("f f f", await postgres.TextAsync($"select concat_ws(' ', has_table_privilege('{role}', '{elsewhere}.ledger', 'select'), "
            + $"has_table_privilege('{role}', '{elsewhere}.ledger', 'insert'), has_table_privilege('{role}', '{elsewhere}.later', 'select'))"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await As($"select 1 from {elsewhere}.ledger"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await As($"delete from levee_event_cursor where drain = '{role}'"));
        await using (var read = new NpgsqlCommand($"select count(*) from levee_audit where scope = '{tenant}'", reused))
        {
            Assert.Equal(1L, await read.ExecuteScalarAsync(Ct));
        }
    }

    [Fact]
    public async Task A_role_that_belongs_to_another_isnt_made_a_drain()
    {
        var role = $"lent_{Guid.CreateVersion7():N}"[..30];
        var lender = $"lender_{Guid.CreateVersion7():N}"[..30];
        await postgres.ExecuteAsync($"create role {role} login password 'lent'; create role {lender}; grant {lender} to {role};");

        var belongs = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.DrainGrants(role)));

        Assert.Contains($"{role} belongs to {lender}", belongs.MessageText, StringComparison.Ordinal);
        Assert.Contains("the drain's role holds the drain's grants and nothing else", belongs.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_role_that_holds_what_another_role_granted_isnt_made_a_drain()
    {
        var role = $"held_{Guid.CreateVersion7():N}"[..30];
        var grantor = $"grantor_{Guid.CreateVersion7():N}"[..30];
        var theirs = $"theirs_{Guid.CreateVersion7():N}"[..30];
        // The grantor holds a grant option and passes it on: the owner's revoke can't take back what the grantor granted.
        await postgres.ExecuteAsync($"""
            create role {role} login password 'held';
            create role {grantor};
            create table {theirs}(v int);
            grant select on {theirs} to {grantor} with grant option;
            set role {grantor};
            grant select on {theirs} to {role};
            reset role;
            """);

        var granted = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.DrainGrants(role)));

        Assert.Contains($"what another role granted on table {theirs}", granted.MessageText, StringComparison.Ordinal);
        Assert.StartsWith("Fix: as the role that granted each", granted.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_drain_grant_grants_nothing()
    {
        var role = $"refused_{Guid.CreateVersion7():N}"[..30];
        var theirs = $"theirs_{Guid.CreateVersion7():N}"[..30];
        // Refused by the residue check, after the reset's revokes and before any of the drain's grants.
        await postgres.ExecuteAsync($"""
            create role {role} login password 'refused';
            create role {theirs}_grantor;
            create table {theirs}(v int);
            grant select on {theirs} to {theirs}_grantor with grant option;
            set role {theirs}_grantor;
            grant select on {theirs} to {role};
            reset role;
            """);

        await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.DrainGrants(role)));

        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = role, Password = "refused" }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("select 1 from levee_event_cursor", connection);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        Assert.Equal("0", await postgres.TextAsync($"select count(*)::text from pg_policy where polname = 'levee_drain_{role}'"));
    }

    [Fact]
    public async Task A_drain_from_now_skips_what_had_committed_as_it_started_and_is_sent_what_was_still_running()
    {
        var (tenant, ada) = NewTenant();
        // A transaction older than what commits next, holding an audit record, still running as the drain starts.
        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var running = await owner.BeginTransactionAsync(Ct);
        await using (var write = new NpgsqlCommand($"""
            select set_config('levee.scope', '{tenant}', true);
            select levee_audit_write('{Guid.CreateVersion7()}', '{tenant}', 'slow@{tenant}', 'probe.running', '{"{}"}'::jsonb);
            """, owner, running))
        {
            await write.ExecuteNonQueryAsync(Ct);
        }
        using (var before = Build())
        {
            Assert.True((await before.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "history"), ada, Ct)).IsSuccess);
        }
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));

        await RunAsync(host, name);
        await running.CommitAsync(Ct);
        await RunAsync(host, name);

        Assert.Equal(["probe.running"], drain.Events.Where(e => e.Scope == tenant).Select(e => e.Operation));
    }

    [Fact]
    public async Task A_batch_whose_answer_was_lost_is_delivered_again_whole_whatever_the_batch_size_is_now()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"levee-events-{Name()}");
        var name = Name();
        var files = new JsonLinesEventDrain(directory);
        var lost = new RecordingDrain
        {
            Before = async (batch, ct) =>
            {
                await files.DeliverAsync(batch, ct);
                throw new TimeoutException("written, and its answer lost");
            },
        };
        try
        {
            using var host = Build((name, EventsFrom.Now, lost, o => o.BatchSize = 2));
            await RunAsync(host, name);
            var (tenant, ada) = NewTenant();
            var dispatcher = host.Services.GetRequiredService<Dispatcher>();
            await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "one"), ada, Ct);
            await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "two"), ada, Ct);
            await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(host, name));
            var file = Assert.Single(Directory.GetFiles(directory));
            var written = await File.ReadAllLinesAsync(file, Ct);

            using var retry = Build((name, EventsFrom.Now, new JsonLinesEventDrain(directory), o => o.BatchSize = 1));
            await RunAsync(retry, name);

            Assert.Equal(written, await File.ReadAllLinesAsync(file, Ct));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task A_drain_whose_receiver_fails_shows_the_backlog_it_fails_on()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));
        await RunAsync(host, name);
        var (tenant, ada) = NewTenant();
        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "one"), ada, Ct);
        drain.Before = (_, _) => throw new TimeoutException("the receiver is down");

        await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(host, name));

        Assert.True(Telemetry.Lag(name, NullLogger()).Seconds > 0);
    }

    [Fact]
    public async Task A_declared_event_is_known_by_its_name_whatever_its_record_was_called_and_one_no_longer_declared_is_recorded_not_dropped()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, o => o.Filter.Committed().On<NoteWritten>()));
        await RunAsync(host, name);
        var (tenant, _) = NewTenant();
        // As a release before wrote them: one under a record since moved and renamed, its event name kept; one the app no longer declares.
        var facts = """
            {"events":[{"event":"Note Written","type":"Sample.Contracts.Old.NoteWrote, Sample.Contracts","properties":{"words":1}},
                       {"event":"Note Scribbled","properties":{"words":2}}]}
            """;
        await postgres.ExecuteAsync($"""
            begin;
            select set_config('levee.scope', '{tenant}', true);
            select levee_audit_write('{Guid.CreateVersion7()}', '{tenant}', 'x', 'notes.create', '{"{}"}'::jsonb, '[]'::jsonb, '{facts}'::jsonb);
            commit;
            """);

        await RunAsync(host, name);

        var written = Assert.Single(drain.Events, e => e.Scope == tenant);
        Assert.True(written.Is<NoteWritten>());
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_event_rejected where drain = $1 and event->>'event' = 'Note Scribbled'", name));
    }

    [Fact]
    public async Task A_drain_that_cant_reach_its_database_as_it_starts_still_starts_and_places_its_cursor_on_its_first_run()
    {
        var name = Name();
        using var host = Build((name, EventsFrom.Now, new RecordingDrain(),
            o => o.ConnectionString = new NpgsqlConnectionStringBuilder(postgres.Drain) { Port = 1, Timeout = 1 }.ConnectionString));
        var delivery = host.Services.GetServices<IHostedService>().OfType<ObservedDelivery>().Single();

        await delivery.StartAsync(Ct);
        await delivery.StopAsync(Ct);

        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_event_cursor where drain = $1", name));
    }

    [Fact]
    public async Task A_process_stopping_sends_every_batch_it_still_holds()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, o => o.BatchSize = 2));
        var (tenant, ada) = NewTenant();
        for (var i = 0; i < 5; i++)
        {
            await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ListNotes(tenant), ada, Ct);
        }

        await host.Services.GetServices<IHostedService>().OfType<ObservedDelivery>().Single().StopAsync(Ct);

        Assert.Equal(5, drain.Events.Count(e => e.Operation == "notes.list" && e.Scope == tenant));
        Assert.Equal(3, drain.Batches.Count);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task A_subtransactions_or_a_prepared_transactions_record_is_read_once_it_commits_and_holds_nothing_back(bool prepared, bool commits)
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));
        await RunAsync(host, name);
        var (tenant, _) = NewTenant();
        var gid = $"levee_{Name()}";
        await using var connection = new NpgsqlConnection(postgres.Owner);
        await connection.OpenAsync(Ct);
        async Task Exec(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(Ct);
        }
        await Exec($"begin; savepoint sub; select set_config('levee.scope', '{tenant}', true); select levee_audit_write('{Guid.CreateVersion7()}', '{tenant}', 'x', 'probe.slow', '{{}}'::jsonb)");
        if (prepared)
        {
            await Exec($"prepare transaction '{gid}'");
        }
        try
        {
            await postgres.ExecuteAsync($"begin; select set_config('levee.scope', '{tenant}', true); select levee_audit_write('{Guid.CreateVersion7()}', '{tenant}', 'x', 'probe.fast', '{{}}'::jsonb); commit;");
            await RunAsync(host, name);
            Assert.Equal(["probe.fast"], drain.Events.Where(e => e.Scope == tenant).Select(e => e.Operation));
        }
        finally
        {
            await Exec((prepared, commits) switch
            {
                (true, true) => $"commit prepared '{gid}'",
                (true, false) => $"rollback prepared '{gid}'",
                (false, true) => "commit",
                _ => "rollback",
            });
        }
        await RunAsync(host, name);

        Assert.Equal(commits ? ["probe.fast", "probe.slow"] : ["probe.fast"], drain.Events.Where(e => e.Scope == tenant).Select(e => e.Operation));
    }

    /// <summary>Holds an audit record uncommitted, in a transaction that began before anything the test commits after it.</summary>
    private async Task<NpgsqlTransaction> SlowAsync(NpgsqlConnection owner, string tenant)
    {
        await owner.OpenAsync(Ct);
        var slow = await owner.BeginTransactionAsync(Ct);
        await using var write = new NpgsqlCommand($"""
            select set_config('levee.scope', '{tenant}', true);
            select levee_audit_write('{Guid.CreateVersion7()}', '{tenant}', 'slow@{tenant}', 'probe.slow', '{"{}"}'::jsonb);
            """, owner, slow);
        await write.ExecuteNonQueryAsync(Ct);
        return slow;
    }

    [Fact]
    public async Task A_passs_batch_whose_answer_was_lost_is_delivered_again_exactly_though_an_older_transaction_committed_inside_its_range()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"levee-events-{Name()}");
        var name = Name();
        var files = new JsonLinesEventDrain(directory);
        var lost = new RecordingDrain
        {
            Before = async (batch, ct) =>
            {
                await files.DeliverAsync(batch, ct);
                throw new TimeoutException("written, and its answer lost");
            },
        };
        try
        {
            using var host = Build((name, EventsFrom.Now, lost, o => o.BatchSize = 2));
            await RunAsync(host, name);
            var (tenant, ada) = NewTenant();
            await using var owner = new NpgsqlConnection(postgres.Owner);
            await using var slow = await SlowAsync(owner, tenant);
            var dispatcher = host.Services.GetRequiredService<Dispatcher>();
            await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "one"), ada, Ct);
            await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "two"), ada, Ct);
            await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(host, name));
            var file = Assert.Single(Directory.GetFiles(directory));
            var written = await File.ReadAllLinesAsync(file, Ct);
            await slow.CommitAsync(Ct);

            using var retry = Build((name, EventsFrom.Now, new JsonLinesEventDrain(directory), o => o.BatchSize = 1));
            await RunAsync(retry, name);

            // The same two, under the same name: the older transaction, inside its range now, is the next pass's.
            Assert.Equal(written, await File.ReadAllLinesAsync(file, Ct));
            Assert.Equal(2, Directory.GetFiles(directory).Length);
            var late = Assert.Single(Directory.GetFiles(directory), f => f != file);
            Assert.Contains("probe.slow", await File.ReadAllTextAsync(late, Ct), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task A_pass_cut_off_and_resumed_delivers_every_record_once_under_the_batch_ids_it_first_had()
    {
        var name = Name();
        var (tenant, _) = NewTenant();
        EventBatch? failed = null;
        var drain = new RecordingDrain
        {
            Before = (batch, _) =>
            {
                if (failed is null)
                {
                    failed = batch;
                    throw new TimeoutException("written, and its answer lost");
                }
                return Task.CompletedTask;
            },
        };
        // Each run delivers one batch of two and stops: cut off partway through its pass.
        using var host = Build((name, EventsFrom.Now, drain, o => (o.BatchSize, o.RunFor) = (2, TimeSpan.Zero)));
        await RunAsync(host, name);
        Task WriteAsync(params Guid[] ids) => postgres.ExecuteAsync(
            $"begin; select set_config('levee.scope', '{tenant}', true); "
            + string.Concat(ids.Select(id => $"select levee_audit_write('{id}', '{tenant}', 'x', 'probe.cut', '{{}}'::jsonb); "))
            + "commit;");
        await using var owner = new NpgsqlConnection(postgres.Owner);
        await using var slow = await SlowAsync(owner, tenant);
        Guid[] committed = [Guid.CreateVersion7(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.CreateVersion7()];
        await WriteAsync(committed[0]);
        // Three records of one transaction, their ids in no order of writing: split across batches.
        await WriteAsync(committed[1], committed[2], committed[3]);
        await WriteAsync(committed[4]);

        await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(host, name));
        await RunAsync(host, name);
        Assert.Equal("open", await postgres.TextAsync("select case when pass is null then 'ended' else 'open' end from levee_event_cursor where drain = $1", name));
        // Committed while the pass is cut off: one older than its snapshot, inside its range, and one newer.
        await slow.CommitAsync(Ct);
        var later = Guid.CreateVersion7();
        await WriteAsync(later);
        for (var runs = 0; await RunAsync(host, name) > 0; runs++)
        {
            Assert.True(runs < 20, "the drain never caught up");
        }

        var mine = drain.Batches.SelectMany(b => b.Events).Where(e => e.Scope == tenant).ToList();
        Assert.Equal([.. committed.Append(later).Select(id => id.ToString()).Order()], mine.Where(e => e.Operation == "probe.cut").Select(e => e.EventId).Order());
        Assert.Single(mine, e => e.Operation == "probe.slow");
        Assert.Equal(7, mine.Count);
        // The batch whose answer was lost was sent again whole, under its own id, and no two batches share one.
        var again = drain.Batches[0];
        Assert.Equal(failed!.Id, again.Id);
        Assert.Equal(failed.Events.Select(e => e.EventId), again.Events.Select(e => e.EventId));
        Assert.Equal(drain.Batches.Count, drain.Batches.Select(b => b.Id).Distinct().Count());
    }

    [Fact]
    public async Task A_worker_from_before_passes_is_refused_mid_pass_and_a_replay_waits_on_the_passs_batch_in_flight()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));
        await RunAsync(host, name);
        var (tenant, ada) = NewTenant();
        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "one"), ada, Ct);
        drain.Before = (_, _) => throw new TimeoutException("the receiver is down");
        await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(host, name));
        var rejected = $"{Guid.CreateVersion7()}";
        await postgres.ExecuteAsync($"""
            insert into levee_event_rejected (drain, event_id, source, reason, event) values ('{name}', '{rejected}', 'committed', 'no', '{"{}"}'::jsonb);
            insert into levee_event_replay (drain, event_id) values ('{name}', '{rejected}');
            """);
        await using var connection = new NpgsqlConnection(postgres.Drain);
        await connection.OpenAsync(Ct);
        async Task<long> TakeAsync(bool byPasses)
        {
            await using var says = new NpgsqlCommand($"select set_config('levee.drain_passes', '{(byPasses ? "on" : "")}', false)", connection);
            await says.ExecuteNonQueryAsync(Ct);
            await using var take = new NpgsqlCommand($"select count(*) from levee_event_replay_take('{name}', 'committed', 10)", connection);
            return (long)(await take.ExecuteScalarAsync(Ct))!;
        }

        // What an earlier release's run writes as it pends its batch, without saying it reads by passes.
        await using var pend = new NpgsqlCommand(
            $"update levee_event_cursor set pending_txid = txid, pending_id = id where drain = '{name}'", connection);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => pend.ExecuteNonQueryAsync(Ct));
        Assert.Contains("from before Levee 0.11.0", refused.MessageText, StringComparison.Ordinal);
        Assert.Contains("Fix:", refused.Hint, StringComparison.Ordinal);
        // Its run takes a replay before its batch: refused there too, with the pass's batch in flight or between two.
        Assert.Contains("from before Levee 0.11.0", (await Assert.ThrowsAsync<PostgresException>(() => TakeAsync(byPasses: false))).MessageText, StringComparison.Ordinal);
        await using (var between = await connection.BeginTransactionAsync(Ct))
        {
            await using var delivered = new NpgsqlCommand($"""
                select set_config('levee.drain_passes', 'on', true);
                update levee_event_cursor set pass_pending_txid = null, pass_pending_id = null where drain = '{name}';
                """, connection, between);
            await delivered.ExecuteNonQueryAsync(Ct);
            Assert.Contains("from before Levee 0.11.0", (await Assert.ThrowsAsync<PostgresException>(() => TakeAsync(byPasses: false))).MessageText, StringComparison.Ordinal);
        }
        Assert.Equal(0, await TakeAsync(byPasses: true));
        await postgres.ExecuteAsync($"delete from levee_event_rejected where drain = '{name}'");

        drain.Before = null;
        await RunAsync(host, name);

        Assert.Single(drain.Events, e => e.Scope == tenant && e.Kind == "operation");
        // Between passes the cursor is what an earlier release reads by, and it may move it and take a replay.
        Assert.Equal(0, await TakeAsync(byPasses: false));
        await pend.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task A_pass_cleared_by_half_is_refused_by_the_table_and_one_cleared_whole_is_read_again_from_its_start()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));
        await RunAsync(host, name);
        var (tenant, ada) = NewTenant();
        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "one"), ada, Ct);
        drain.Before = (_, _) => throw new TimeoutException("the receiver is down");
        await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(host, name));

        // As a worker that reads by passes would write it, so it's the table's check that answers, not the trigger.
        foreach (var half in new[] { "pass = null", "pass_pending_txid = null", "pass_pending_id = null" })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(
                $"begin; select set_config('levee.drain_passes', 'on', true); update levee_event_cursor set {half} where drain = '{name}'; commit;"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
        }
        await postgres.ExecuteAsync(
            $"update levee_event_cursor set pass = null, pass_txid = null, pass_id = null, pass_pending_txid = null, pass_pending_id = null where drain = '{name}'");
        drain.Before = null;
        await RunAsync(host, name);

        Assert.Single(drain.Events, e => e.Scope == tenant && e.Kind == "operation");
    }

    [Fact]
    public async Task What_an_earlier_releases_run_delivered_between_passes_isnt_sent_again()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build((name, EventsFrom.Now, drain, null));
        await RunAsync(host, name);
        var (tenant, ada) = NewTenant();
        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "one"), ada, Ct);
        // An earlier release's run delivered it, and advanced past it as it does: its floor, by transaction and id.
        await postgres.ExecuteAsync($"""
            update levee_event_cursor c set txid = a.txid, id = a.id
              from (select txid, id from levee_audit where scope = '{tenant}' order by txid desc, id desc limit 1) a where c.drain = '{name}'
            """);

        Assert.Equal(0, await RunAsync(host, name));
        Assert.Equal(0, Telemetry.Lag(name, NullLogger()).Seconds);
    }

    [Fact]
    public void A_drain_reading_batches_of_none_is_refused_as_its_registered()
    {
        var refused = Assert.Throws<ArgumentException>(() => Build((Name(), EventsFrom.Now, new RecordingDrain(), o => o.BatchSize = 0)));
        Assert.Contains("o.BatchSize to 1 or more", refused.Message, StringComparison.Ordinal);
    }

    private static Microsoft.Extensions.Logging.Abstractions.NullLogger NullLogger() => Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
}
