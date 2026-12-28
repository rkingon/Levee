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

/// <summary>The owner asks for a drain's rejected events again; the drain's own run delivers them, as its role and nothing else.</summary>
public sealed class EventReplayTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(string name, IEventDrain drain, Action<DrainOptions>? more = null, string? connection = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Events(e => e.Drain(name, EventsFrom.Now, _ => drain, d =>
        {
            d.ConnectionString = connection ?? postgres.Drain;
            more?.Invoke(d);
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

    private static Func<EventBatch, CancellationToken, Task> Rejecting(Func<ProductEvent, bool> refuses, string reason = "the receiver refuses this payload") =>
        (batch, _) => batch.Events.Where(refuses).Select(e => e.EventId).ToList() is { Count: > 0 } bad
            ? throw new ProductEventsRejectedException(bad, reason)
            : Task.CompletedTask;

    private static string? Text(ProductEvent e) => e.Kind == "operation" && e.Input is { } input && input.TryGetProperty("text", out var text) ? text.GetString() : null;

    private Task AskAsync(string drain, IReadOnlyCollection<string>? ids = null) => postgres.ExecuteAsync(LeveeSchema.ReplayRejected(drain, ids));

    /// <summary>A rejection kept as a release would have kept it, as the owner writes it.</summary>
    private async Task KeepAsync(string drain, string id, string source, string json)
    {
        await using var connection = new NpgsqlConnection(postgres.Owner);
        await connection.OpenAsync(Ct);
        await using var keep = new NpgsqlCommand(
            "insert into levee_event_rejected (drain, event_id, source, reason, event) values ($1, $2, $3, 'kept by the test', $4::jsonb)", connection);
        keep.Parameters.AddWithValue(drain);
        keep.Parameters.AddWithValue(id);
        keep.Parameters.AddWithValue(source);
        keep.Parameters.AddWithValue(json);
        await keep.ExecuteNonQueryAsync(Ct);
    }

    private Task<long> RejectedAsync(string drain) => postgres.CountAsync("select count(*) from levee_event_rejected where drain = $1", drain);

    private Task<long> AskedAsync(string drain) => postgres.CountAsync("select count(*) from levee_event_replay where drain = $1", drain);

    [Fact]
    public async Task A_rejected_event_asked_for_again_is_delivered_as_it_was_kept_in_a_replay_of_its_own_and_is_no_longer_rejected()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain);
        await RunAsync(host, name);
        var (tenant, ada) = NewTenant();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "poison"), ada, Ct);
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "fine"), ada, Ct);
        drain.Before = Rejecting(e => Text(e) == "poison");
        await RunAsync(host, name);
        var kept = await postgres.TextAsync("select event::text from levee_event_rejected where drain = $1", name);
        drain.Before = null;

        // Nothing asked, nothing sent.
        var before = drain.Batches.Count;
        await RunAsync(host, name);
        Assert.Equal(before, drain.Batches.Count);

        await AskAsync(name);
        await AskAsync(name);
        await RunAsync(host, name);
        await RunAsync(host, name);

        var replay = Assert.Single(drain.Batches.Skip(before));
        var poison = Assert.Single(replay.Events);
        Assert.Equal(ProductEventSource.Committed, replay.Source);
        Assert.StartsWith($"{name}.committed.replay.{poison.EventId.Replace(':', '-')}.", replay.Id, StringComparison.Ordinal);
        Assert.Equal("poison", Text(poison));
        Assert.True(poison.Is<CreateNote>());
        Assert.True(JsonElement.DeepEquals(JsonDocument.Parse(kept).RootElement, JsonSerializer.SerializeToElement(poison, JsonLinesEventDrain.Options)));
        Assert.Equal(0, await RejectedAsync(name));
        Assert.Equal(0, await AskedAsync(name));
    }

    [Fact]
    public async Task One_rejected_again_in_a_replay_is_kept_at_rest_with_its_new_reason_and_the_rest_is_delivered()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain);
        await RunAsync(host, name);
        var (tenant, ada) = NewTenant();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "never"), ada, Ct);
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "later"), ada, Ct);
        drain.Before = Rejecting(e => e.Scope == tenant && e.Kind == "operation");
        await RunAsync(host, name);
        var kept = await postgres.TextAsync("select event::text from levee_event_rejected where drain = $1 and event->'input'->>'text' = 'never'", name);

        drain.Before = Rejecting(e => Text(e) == "never", "still refused");
        await AskAsync(name);
        await RunAsync(host, name);
        await AskAsync(name, ["no-such-event"]);
        await RunAsync(host, name);

        Assert.Equal(["later"], drain.Events.Where(e => e.Scope == tenant && e.Kind == "operation").Select(Text));
        Assert.Equal(1, await postgres.CountAsync(
            "select count(*) from levee_event_rejected where drain = $1 and reason = 'still refused' and event::text = $2", name, kept));
        Assert.Equal(0, await AskedAsync(name));
    }

    [Fact]
    public async Task A_replay_whose_answer_was_lost_is_delivered_again_exactly_whatever_was_asked_or_changed_since()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"levee-replay-{Name()}");
        var name = Name();
        var files = new JsonLinesEventDrain(directory);
        try
        {
            var (tenant, ada) = NewTenant();
            var refusing = new RecordingDrain { Before = Rejecting(e => e.Scope == tenant && e.Kind == "operation") };
            using (var host = Build(name, refusing))
            {
                await RunAsync(host, name);
                var dispatcher = host.Services.GetRequiredService<Dispatcher>();
                foreach (var text in new[] { "a", "b", "c" })
                {
                    await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, text), ada, Ct);
                }
                await RunAsync(host, name);
            }
            var ids = (await postgres.TextAsync(
                "select string_agg(event_id, ',' order by event->'input'->>'text') from levee_event_rejected where drain = $1", name)).Split(',');
            await AskAsync(name, [ids[0], ids[1]]);
            using (var lost = Build(name, new RecordingDrain
            {
                Before = async (batch, ct) =>
                {
                    await files.DeliverAsync(batch, ct);
                    throw new TimeoutException("written, and its answer lost");
                },
            }))
            {
                await RunAsync(lost, name);
            }
            var file = Assert.Single(Directory.GetFiles(directory));
            var written = await File.ReadAllLinesAsync(file, Ct);
            Assert.Equal(2, written.Length);
            Assert.Equal(2, await postgres.CountAsync("select count(*) from levee_event_replay where drain = $1 and pending", name));

            // Asked since, a smaller batch, and a filter that no longer takes b: the retry is the batch that was written, exactly.
            await AskAsync(name, [ids[2]]);
            using (var retry = Build(name, files, o =>
            {
                o.BatchSize = 1;
                o.Filter.Where(e => e.Input?.GetProperty("text").GetString() != "b");
            }))
            {
                await RunAsync(retry, name);
            }

            Assert.Equal(written, await File.ReadAllLinesAsync(file, Ct));
            Assert.Equal(2, Directory.GetFiles(directory).Length);
            Assert.Equal(0, await RejectedAsync(name));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task A_replay_waits_for_the_batch_in_flight_whose_retry_still_skips_what_it_rejected()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"levee-replay-{Name()}");
        var name = Name();
        var files = new JsonLinesEventDrain(directory);
        try
        {
            var (tenant, ada) = NewTenant();
            using (var host = Build(name, new RecordingDrain
            {
                Before = async (batch, ct) =>
                {
                    if (batch.Events.Any(e => Text(e) == "a"))
                    {
                        throw new ProductEventsRejectedException([.. batch.Events.Where(e => Text(e) == "a").Select(e => e.EventId)], "not a");
                    }
                    await files.DeliverAsync(batch, ct);
                    throw new TimeoutException("written, and its answer lost");
                },
            }))
            {
                await RunAsync(host, name);
                var dispatcher = host.Services.GetRequiredService<Dispatcher>();
                await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "a"), ada, Ct);
                await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "b"), ada, Ct);
                await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(host, name));
            }
            var file = Assert.Single(Directory.GetFiles(directory));
            var written = await File.ReadAllLinesAsync(file, Ct);

            await AskAsync(name);
            using (var retry = Build(name, files))
            {
                await RunAsync(retry, name);
            }

            Assert.Equal(written, await File.ReadAllLinesAsync(file, Ct));
            var replayed = Assert.Single(Directory.GetFiles(directory), f => f != file);
            Assert.Contains(".committed.replay.", replayed, StringComparison.Ordinal);
            Assert.Equal(["a"], (await File.ReadAllLinesAsync(replayed, Ct)).Select(l => JsonDocument.Parse(l).RootElement.GetProperty("input").GetProperty("text").GetString()));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task A_replay_that_fails_is_sent_again_next_run_and_holds_back_nothing_past_the_cursor()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain);
        await RunAsync(host, name);
        var (tenant, ada) = NewTenant();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "refused"), ada, Ct);
        drain.Before = Rejecting(e => Text(e) == "refused");
        await RunAsync(host, name);
        await AskAsync(name);

        drain.Before = (batch, _) => batch.Id.Contains(".replay.", StringComparison.Ordinal) ? throw new TimeoutException("the receiver is slow") : Task.CompletedTask;
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "after"), ada, Ct);
        await RunAsync(host, name);
        Assert.Equal(["after"], drain.Events.Where(e => e.Scope == tenant && e.Kind == "operation").Select(Text));
        Assert.Equal(1, await AskedAsync(name));

        drain.Before = null;
        await RunAsync(host, name);
        Assert.Equal(["after", "refused"], drain.Events.Where(e => e.Scope == tenant && e.Kind == "operation").Select(Text));
        Assert.Equal(0, await RejectedAsync(name));
    }

    [Fact]
    public async Task An_owners_request_skips_a_rejection_the_drain_settles_as_it_asks()
    {
        var name = Name();
        foreach (var id in new[] { "s-1", "s-2" })
        {
            await KeepAsync(name, id, "committed", $$"""{"event_id":"{{id}}","source":"committed","kind":"operation","event":"x","at":"2026-01-01T00:00:00Z","aggregates":[]}""");
        }
        await using var settling = new NpgsqlConnection(postgres.Owner);
        await settling.OpenAsync(Ct);
        await using var transaction = await settling.BeginTransactionAsync(Ct);
        await using (var settle = new NpgsqlCommand("delete from levee_event_rejected where drain = $1 and event_id = 's-1'", settling, transaction))
        {
            settle.Parameters.AddWithValue(name);
            await settle.ExecuteNonQueryAsync(Ct);
        }

        var asking = AskAsync(name);
        await Task.Delay(TimeSpan.FromMilliseconds(300), Ct);
        await transaction.CommitAsync(Ct);
        await asking;

        Assert.Equal("s-2", await postgres.TextAsync("select string_agg(event_id, ',') from levee_event_replay where drain = $1", name));
    }

    [Fact]
    public async Task Two_runs_at_once_deliver_a_replay_once()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain);
        await RunAsync(host, name);
        var (tenant, ada) = NewTenant();
        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "once"), ada, Ct);
        drain.Before = Rejecting(e => e.Scope == tenant && e.Kind == "operation");
        await RunAsync(host, name);
        await AskAsync(name);
        var delivering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        drain.Before = async (_, ct) =>
        {
            delivering.TrySetResult();
            await release.Task.WaitAsync(ct);
        };

        using var other = Build(name, drain);
        var first = RunAsync(host, name);
        await delivering.Task.WaitAsync(Ct);
        Assert.Null(await RunAsync(other, name));
        release.SetResult();
        await first;
        await RunAsync(other, name);

        Assert.Single(drain.Events, e => e.Scope == tenant && e.Kind == "operation");
    }

    [Fact]
    public async Task What_was_observed_is_replayed_as_observed_and_placed_as_it_was_built()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain, o => o.Filter.On<CreateNote>());
        await RunAsync(host, name);
        var at = DateTimeOffset.UtcNow.ToString("O");
        // A vendor's send names its caller's operation, but is none of its events; what a drain dropped is always its own.
        await KeepAsync(name, "o-provider", "observed",
            $$"""{"event_id":"o-provider","source":"observed","kind":"provider.attempt","event":"acme send","at":"{{at}}","operation":"notes.create","aggregates":[]}""");
        await KeepAsync(name, "o-dropped", "observed",
            $$"""{"event_id":"o-dropped","source":"observed","kind":"events.dropped","event":"events.dropped","at":"{{at}}","properties":{"count":3},"aggregates":[]}""");
        await KeepAsync(name, "o-create", "observed",
            $$"""{"event_id":"o-create","source":"observed","kind":"operation","event":"notes.create","at":"{{at}}","operation":"notes.create","outcome":"refused","aggregates":[]}""");

        await AskAsync(name);
        await RunAsync(host, name);

        var replay = Assert.Single(drain.Batches);
        Assert.Equal(ProductEventSource.Observed, replay.Source);
        Assert.Equal(["o-create", "o-dropped"], replay.Events.Select(e => e.EventId));
        Assert.Equal(0, await RejectedAsync(name));
    }

    [Fact]
    public async Task What_a_filter_still_cant_place_stays_rejected_and_what_it_no_longer_takes_is_let_go()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain, o => o.Filter.On<NoteWritten>());
        await RunAsync(host, name);
        var at = DateTimeOffset.UtcNow.ToString("O");
        await KeepAsync(name, "c-gone", "committed",
            $$"""{"event_id":"c-gone","source":"committed","kind":"operation","event":"notes.gone","at":"{{at}}","operation":"notes.gone","outcome":"ok","aggregates":[]}""");
        await KeepAsync(name, "c-create", "committed",
            $$"""{"event_id":"c-create","source":"committed","kind":"operation","event":"notes.create","at":"{{at}}","operation":"notes.create","outcome":"ok","aggregates":[]}""");
        await KeepAsync(name, "c-written:1", "committed",
            $$"""{"event_id":"c-written:1","source":"committed","kind":"custom","event":"Note Written","at":"{{at}}","operation":"notes.create","properties":{"words":1},"aggregates":[]}""");

        await AskAsync(name);
        await RunAsync(host, name);

        Assert.Equal(["c-written:1"], drain.Events.Select(e => e.EventId));
        Assert.Equal(1, await postgres.CountAsync(
            "select count(*) from levee_event_rejected where drain = $1 and event_id = 'c-gone' and reason like '%dotnet levee db replay ' || $1 || ' --event c-gone prints%'", name));
        Assert.Equal(1, await RejectedAsync(name));
        Assert.Equal(0, await AskedAsync(name));
    }

    [Theory]
    [InlineData("warehouse", "0193:1", "public", "dotnet levee db replay warehouse --event 0193:1")]
    [InlineData("the warehouse", "a", "levee", "dotnet levee db replay 'the warehouse' --event a --schema levee")]
    [InlineData("it's", "a", "public", "dotnet levee db replay 'it'\\''s' --event a")]
    public void The_command_a_refusal_names_is_one_a_shell_reads_back_as_it_was(string drain, string id, string schema, string command) =>
        Assert.Equal(command, DrainEventsWorker.ReplayCommand(drain, id, schema));

    [Fact]
    public async Task A_kept_payload_is_delivered_member_for_member()
    {
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain);
        await RunAsync(host, name);
        var at = DateTimeOffset.UtcNow.ToString("O");
        await KeepAsync(name, "c-null", "committed", $$"""
            {"event_id":"c-null","source":"committed","kind":"operation","event":"notes.create","at":"{{at}}","operation":"notes.create","outcome":"ok",
             "input":{"text":"x"},"result":null,"ui":{"route":"/notes/{id}","trigger_id":"save","web":"Site"},"aggregates":[{"schema":"public","table":"notes","id":"1","version_to":2}]}
            """);
        await KeepAsync(name, "o-send", "observed", $$"""
            {"event_id":"o-send","source":"observed","kind":"provider.attempt","event":"acme send","at":"{{at}}","outcome":"ok",
             "provider":{"name":"acme","action":"send","outcome":"2xx","call":"k1","attempt":1,"status":200},"aggregates":[]}
            """);

        await AskAsync(name);
        await RunAsync(host, name);

        var kept = Assert.Single(drain.Events, e => e.EventId == "c-null");
        Assert.Equal(JsonValueKind.Null, kept.Result!.Value.ValueKind);
        Assert.Equal(new ProductEventUi("/notes/{id}", "save", null, "Site"), kept.Ui);
        Assert.Equal(new ProductEventAggregate("public", "notes", "1", null, 2), Assert.Single(kept.Aggregates));
        var send = Assert.Single(drain.Events, e => e.EventId == "o-send");
        Assert.Null(send.Result);
        Assert.Equal(new ProductEventProvider("acme", "send", "2xx") { Call = "k1", Attempt = 1, Status = 200 }, send.Provider);
    }

    [Fact]
    public async Task The_drains_role_takes_and_settles_only_what_the_owner_asked_and_no_other_role_reaches_the_replay()
    {
        var name = Name();
        await KeepAsync(name, "r-1", "committed", """{"event_id":"r-1","source":"committed","kind":"operation","event":"x","at":"2026-01-01T00:00:00Z","aggregates":[]}""");
        async Task<string?> As(string connection, string sql)
        {
            await using var session = new NpgsqlConnection(connection);
            await session.OpenAsync(Ct);
            try
            {
                await using var command = new NpgsqlCommand(sql, session);
                await command.ExecuteNonQueryAsync(Ct);
                return null;
            }
            catch (PostgresException e)
            {
                return e.SqlState;
            }
        }
        const string denied = PostgresErrorCodes.InsufficientPrivilege;

        Assert.Equal(denied, await As(postgres.Drain, $"insert into levee_event_replay (drain, event_id) values ('{name}', 'r-1')"));
        Assert.Equal(denied, await As(postgres.Drain, "select 1 from levee_event_replay"));
        Assert.Equal(denied, await As(postgres.Drain, $"delete from levee_event_rejected where drain = '{name}'"));
        // Settling what nobody asked changes nothing.
        Assert.Null(await As(postgres.Drain, $"select levee_event_replay_settle('{name}', array['r-1'], null)"));
        Assert.Equal(1, await RejectedAsync(name));
        foreach (var other in new[] { postgres.App, postgres.Jobs })
        {
            Assert.Equal(denied, await As(other, $"select * from levee_event_replay_take('{name}', 'committed', 10)"));
            Assert.Equal(denied, await As(other, $"select levee_event_replay_settle('{name}', array['r-1'], null)"));
        }
    }

    [Fact]
    public async Task A_drain_whose_installation_has_no_replay_or_whose_role_isnt_granted_it_drains_as_before()
    {
        var database = $"replay_{Guid.CreateVersion7():N}";
        await postgres.DatabaseAsync(database);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = database }.ConnectionString;
        var drainRole = new NpgsqlConnectionStringBuilder(postgres.Drain) { Database = database }.ConnectionString;
        async Task Owner(string sql)
        {
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(Ct);
        }
        var tenant = $"t{Guid.CreateVersion7():N}";
        async Task WriteAsync(string text) => await Owner($$"""
            begin;
            select set_config('levee.scope', '{{tenant}}', true);
            select levee_audit_write('{{Guid.CreateVersion7()}}', '{{tenant}}', 'x', 'notes.create', '{"text":"{{text}}"}'::jsonb, '[]'::jsonb, '{}'::jsonb);
            commit;
            """);
        // As an installation from before 0.10.0 is.
        await Owner("""
            drop function public.levee_event_replay_take(text, text, integer);
            drop function public.levee_event_replay_settle(text, text[], text);
            drop table public.levee_event_replay;
            """);
        await Owner(LeveeSchema.DrainGrants("drain"));
        var (drain, name) = (new RecordingDrain(), Name());
        using var host = Build(name, drain, connection: drainRole);
        await RunAsync(host, name);
        string[] Texts() => [.. drain.Events.Where(e => e.Scope == tenant).Select(e => Text(e)!)];

        drain.Before = Rejecting(e => Text(e) == "refused");
        await WriteAsync("refused");
        await WriteAsync("one");
        await RunAsync(host, name);
        Assert.Equal(["one"], Texts());

        // Core upgraded, the events module not yet installed (an app's migration asking, before the owner's deploy step): the
        // request is kept, it waits, and the rest is drained; the module and the drain's grants deliver it.
        await Owner(PostgresFixture.SchemaUpgrade);
        await Owner(LeveeSchema.ReplayRejected(name));
        drain.Before = null;
        await WriteAsync("two");
        await RunAsync(host, name);
        Assert.Equal(["one", "two"], Texts());

        await Owner($"{LeveeSchema.Modules(LeveeComposition.Modules)}\n{LeveeSchema.DrainGrants("drain")}");
        await RunAsync(host, name);
        Assert.Equal(["one", "two", "refused"], Texts());

        await Owner("revoke execute on function public.levee_event_replay_take(text, text, integer) from drain");
        await WriteAsync("three");
        await RunAsync(host, name);
        Assert.Equal(["one", "two", "refused", "three"], Texts());
    }
}
