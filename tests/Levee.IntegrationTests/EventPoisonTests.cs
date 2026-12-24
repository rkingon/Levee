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

/// <summary>
/// An event a drain always fails on never holds back the stream: a refusal is sent alone and rejected at once, a transient failure
/// is retried whole unless the drain caps its attempts, and a receiver that takes nothing is never taken for one event's fault.
/// </summary>
public sealed class EventPoisonTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(string name, IEventDrain drain, int? attempts = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Events(e => e.Drain(name, EventsFrom.Now, _ => drain, d =>
        {
            d.ConnectionString = postgres.Drain;
            d.Attempts = attempts;
        })));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    private static Task<int?> RunAsync(IHost host, string drain) => host.Services.GetRequiredService<DrainEventsWorker>().RunAsync(drain, Ct);

    private static string Name() => $"d{Guid.CreateVersion7():N}";

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static bool Holds(EventBatch batch, Guid note) => batch.Events.Any(e => e.Aggregates.Any(a => a.Id == note.ToString()));

    private static List<string?> Texts(RecordingDrain drain, string tenant) =>
        [.. drain.Events.Where(e => e.Scope == tenant && e.Kind == "operation").Select(e => e.Input!.Value.GetProperty("text").GetString()).Distinct()];

    private async Task<(int Failures, string? Failure)> CursorAsync(string drain)
    {
        await using var connection = new NpgsqlConnection(postgres.Owner);
        await connection.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("select failures, failure from levee_event_cursor where drain = $1", connection);
        read.Parameters.AddWithValue(drain);
        await using var reader = await read.ExecuteReaderAsync(Ct);
        await reader.ReadAsync(Ct);
        return (reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    [Fact]
    public async Task A_refusal_is_rejected_alone_and_the_rest_of_its_batch_and_the_stream_after_it_are_delivered()
    {
        using var traced = new Traced();
        using var root = Traced.Root();
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain);
        await RunAsync(host, name);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var poison = Guid.CreateVersion7();
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "before"), ada, Ct);
        await dispatcher.SendAsync(new CreateNote(poison, tenant, "poison"), ada, Ct);
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "after"), ada, Ct);
        // What a drain dispatching each event meets: the app's policy refusing one, every time, thrown as the operation's failure.
        drain.Before = (batch, _) => Holds(batch, poison)
            ? throw new OperationFailedException(Error.Forbidden("access.denied", "The policy refuses this."), new InvalidOperationException("refused"))
            : Task.CompletedTask;

        await RunAsync(host, name);
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "later"), ada, Ct);
        await RunAsync(host, name);

        Assert.Equal(["before", "after", "later"], Texts(drain, tenant));
        Assert.Contains(drain.Batches, b => b.Id.Contains(".alone.", StringComparison.Ordinal));
        Assert.Equal(1, await postgres.CountAsync(
            "select count(*) from levee_event_rejected where drain = $1 and reason = 'access.denied: The policy refuses this.' and event->'input'->>'text' = 'poison'", name));
        var rejected = traced.MeasuredIn(root.TraceId, "levee.events.rejected").Where(m => (string?)m.Tags["levee.drain"] == name).ToList();
        Assert.Contains(rejected, m => (string?)m.Tags["levee.rejected_by"] == "refused");
        Assert.Equal((0, null), await CursorAsync(name));
    }

    [Fact]
    public async Task A_batch_sent_alone_is_sent_alone_again_after_a_restart_each_event_under_the_id_it_first_had()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        var (poison, flaky) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var flakes = 0;
        drain.Before = (batch, _) => Holds(batch, poison)
            ? throw new OperationFailedException(Error.Forbidden("access.denied", "The policy refuses this."), new InvalidOperationException())
            : Holds(batch, flaky) && flakes++ < 1 ? throw new TimeoutException("the receiver is slow") : Task.CompletedTask;
        var (tenant, ada) = NewTenant();
        using (var first = Build(name, drain))
        {
            await RunAsync(first, name);
            var dispatcher = first.Services.GetRequiredService<Dispatcher>();
            await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "before"), ada, Ct);
            await dispatcher.SendAsync(new CreateNote(poison, tenant, "poison"), ada, Ct);
            await dispatcher.SendAsync(new CreateNote(flaky, tenant, "flaky"), ada, Ct);
            await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(first, name));
        }
        using var again = Build(name, drain);

        await RunAsync(again, name);

        Assert.Equal(["before", "flaky"], Texts(drain, tenant));
        // What was taken alone is sent alone again, under its own id: never in a whole batch beside what failed.
        var before = drain.Batches.Where(b => b.Events.Any(e => e.Scope == tenant && e.Input?.GetProperty("text").GetString() == "before")).ToList();
        Assert.Equal(2, before.Count);
        Assert.All(before, b => Assert.Contains(".alone.", b.Id, StringComparison.Ordinal));
        Assert.Single(before.Select(b => b.Id).Distinct());
        Assert.Equal((0, null), await CursorAsync(name));
    }

    [Fact]
    public async Task An_effect_that_may_have_acted_is_never_rejected_at_the_cap_nor_sent_alone_for_its_own_failure()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain, attempts: 1);
        await RunAsync(host, name);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (acted, refused) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await dispatcher.SendAsync(new CreateNote(acted, tenant, "acted"), ada, Ct);
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "fine"), ada, Ct);
        await dispatcher.SendAsync(new CreateNote(refused, tenant, "refused"), ada, Ct);
        drain.Before = (batch, _) => Holds(batch, refused)
            ? throw new OperationFailedException(Error.Forbidden("access.denied", "The policy refuses this."), new InvalidOperationException())
            : Holds(batch, acted) ? throw new AggregateException(new OperationFailedException(Error.Conflict(LeveeErrors.EffectMayHaveActed, "It may have acted."),
                new InvalidOperationException())) : Task.CompletedTask;

        // Sent alone for another's refusal, at the cap, with the rest taken: never rejected for having failed.
        await Assert.ThrowsAsync<AggregateException>(() => RunAsync(host, name));
        await Assert.ThrowsAsync<AggregateException>(() => RunAsync(host, name));

        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_event_rejected where drain = $1 and event->'input'->>'text' = 'acted'", name));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_event_rejected where drain = $1 and event->'input'->>'text' = 'refused'", name));
        Assert.Contains("fine", Texts(drain, tenant));
    }

    [Fact]
    public async Task A_transient_failure_is_retried_whole_however_often_when_the_drain_caps_nothing()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain);
        await RunAsync(host, name);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var poison = Guid.CreateVersion7();
        await dispatcher.SendAsync(new CreateNote(poison, tenant, "poison"), ada, Ct);
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "fine"), ada, Ct);
        drain.Before = (batch, _) => Holds(batch, poison) ? throw new TimeoutException("the receiver is slow") : Task.CompletedTask;

        for (var run = 0; run < 4; run++)
        {
            await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(host, name));
        }

        Assert.Empty(Texts(drain, tenant));
        Assert.DoesNotContain(drain.Batches, b => b.Id.Contains(".alone.", StringComparison.Ordinal));
        Assert.Equal((4, "TimeoutException: the receiver is slow"), await CursorAsync(name));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_event_rejected where drain = $1", name));
    }

    [Fact]
    public async Task At_the_drains_cap_an_event_failing_alone_while_the_rest_is_taken_is_rejected_and_the_count_survives_a_restart()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        var poison = Guid.CreateVersion7();
        drain.Before = (batch, _) => Holds(batch, poison) ? throw new TimeoutException("the receiver times out on this one") : Task.CompletedTask;
        var (tenant, ada) = NewTenant();
        using (var first = Build(name, drain, attempts: 3))
        {
            await RunAsync(first, name);
            var dispatcher = first.Services.GetRequiredService<Dispatcher>();
            await dispatcher.SendAsync(new CreateNote(poison, tenant, "poison"), ada, Ct);
            await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "fine"), ada, Ct);
            await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(first, name));
            await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(first, name));
        }
        Assert.Equal(2, (await CursorAsync(name)).Failures);
        using var again = Build(name, drain, attempts: 3);

        await RunAsync(again, name);

        Assert.Equal(["fine"], Texts(drain, tenant));
        Assert.Equal(1, await postgres.CountAsync(
            "select count(*) from levee_event_rejected where drain = $1 and reason like 'Failed 3 times in a row%TimeoutException: the receiver times out on this one' "
            + "and event->'input'->>'text' = 'poison'", name));
        Assert.Equal((0, null), await CursorAsync(name));
    }

    [Fact]
    public async Task A_receiver_that_takes_nothing_is_retried_whole_past_the_cap_and_nothing_is_rejected()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain, attempts: 2);
        await RunAsync(host, name);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "one"), ada, Ct);
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "two"), ada, Ct);
        drain.Before = (_, _) => throw new HttpRequestException("the receiver is down");

        for (var run = 0; run < 4; run++)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(host, name));
        }
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_event_rejected where drain = $1", name));
        drain.Before = null;
        await RunAsync(host, name);

        Assert.Equal(["one", "two"], Texts(drain, tenant));
        Assert.Equal((0, null), await CursorAsync(name));
    }

    [Fact]
    public async Task A_batch_whose_answers_keep_being_lost_is_sent_alone_at_the_cap_and_nothing_is_rejected()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain, attempts: 2);
        await RunAsync(host, name);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "one"), ada, Ct);
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "two"), ada, Ct);
        // The receiver keeps every whole batch, and its answer is lost every time; an event sent alone is answered.
        var kept = new List<string>();
        drain.Before = (batch, _) =>
        {
            kept.Add(batch.Id);
            return batch.Events.Count > 1 ? throw new IOException("the answer was lost") : Task.CompletedTask;
        };

        await Assert.ThrowsAsync<IOException>(() => RunAsync(host, name));
        await RunAsync(host, name);

        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_event_rejected where drain = $1", name));
        Assert.Equal(4, kept.Count(id => id.Contains(".alone.", StringComparison.Ordinal) && id.StartsWith($"{name}.committed.", StringComparison.Ordinal)));
        Assert.Equal(["one", "two"], Texts(drain, tenant));
    }

    [Fact]
    public async Task An_effect_that_may_have_acted_is_no_refusal_and_is_retried_whole_at_the_cap_too()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain, attempts: 1);
        await RunAsync(host, name);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "one"), ada, Ct);
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "two"), ada, Ct);
        drain.Before = (_, _) => throw new OperationFailedException(Error.Conflict(LeveeErrors.EffectMayHaveActed, "It may have acted."), new InvalidOperationException());

        await Assert.ThrowsAsync<OperationFailedException>(() => RunAsync(host, name));
        await Assert.ThrowsAsync<OperationFailedException>(() => RunAsync(host, name));

        Assert.DoesNotContain(drain.Batches, b => b.Id.Contains(".alone.", StringComparison.Ordinal));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_event_rejected where drain = $1", name));
    }

    [Fact]
    public async Task An_observed_event_refused_alone_is_rejected_and_what_was_held_with_it_is_sent()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain);
        await RunAsync(host, name);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (other, _) = NewTenant();
        await dispatcher.SendAsync(new ListNotes(tenant), ada, Ct);
        await dispatcher.SendAsync(new ListNotes(other), ada, Ct);
        drain.Before = (batch, _) => batch.Events.Any(e => e.Scope == other)
            ? throw new OperationFailedException(Error.Validation(LeveeErrors.InvalidInput, "The receiver can't read it."), new InvalidOperationException())
            : Task.CompletedTask;

        await host.Services.GetServices<IHostedService>().OfType<ObservedDelivery>().Single(d => d.Drain == name)
            .PassAsync(host.Services.GetRequiredService<ObservedEvents>().Of(name), Ct);

        Assert.Single(drain.Events, e => e.Operation == "notes.list" && e.Scope == tenant);
        Assert.DoesNotContain(drain.Events, e => e.Scope == other);
        Assert.Equal(1, await postgres.CountAsync(
            "select count(*) from levee_event_rejected where drain = $1 and source = 'observed' and reason = 'input.invalid: The receiver can''t read it.'", name));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(null, false)]
    public void A_cap_under_one_attempt_is_refused_as_the_drain_is_registered(int? attempts, bool refused)
    {
        var registering = () => Build(Name(), new RecordingDrain(), attempts).Dispose();

        if (!refused)
        {
            registering();
            return;
        }
        var error = Assert.Throws<ArgumentException>(registering);
        Assert.Contains("Fix: set o.Attempts to 1 or more", error.Message, StringComparison.Ordinal);
    }
}
