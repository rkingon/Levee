using System.Reflection;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// 0.17.0 moves product events' drains out of Levee's core into the events module: an installation whose drains ran on
/// core's tables (0.14.0's DDL for them is 0.16.0's) keeps every row, and a drain left in the middle of a pass carries on
/// where it was once the owner installs the module, a worker of either release holding it in turn.
/// </summary>
public sealed partial class ReleaseUpgradeTests
{
    private Task<string> DrainedAsync(string kind)
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.14.0");
        return InstalledAsync(kind, File.ReadAllText(Path.Combine(upgrades, "schema.sql")),
            File.ReadAllText(Path.Combine(upgrades, "grants.sql")) + "\n" + File.ReadAllText(Path.Combine(upgrades, "drain.sql")));
    }

    /// <summary>A process of this release draining <paramref name="name"/> on <paramref name="owner"/>'s database, never started: each run is the test's.</summary>
    private IHost Drainer(string owner, string name, IEventDrain sink)
    {
        var database = new NpgsqlConnectionStringBuilder(owner).Database;
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(postgres.App) { Database = database }.ConnectionString));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Events(e => e.Drain(name, EventsFrom.Beginning, _ => sink, d =>
        {
            d.ConnectionString = new NpgsqlConnectionStringBuilder(postgres.Drain) { Database = database }.ConnectionString;
            d.BatchSize = 1;
        })));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(null).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    /// <summary>What the owner's deploy runs from 0.17.0: core's upgrade, the modules the app composes, then the grants.</summary>
    private static string Deployed() =>
        $"{PostgresFixture.SchemaUpgrade}\n{LeveeSchema.Modules(LeveeComposition.Modules)}\n{PostgresFixture.Grants}\n{LeveeSchema.DrainGrants("drain")}";

    private async Task<string> AsDrainAsync(string owner, string sql)
    {
        var builder = new NpgsqlConnectionStringBuilder(postgres.Drain) { Database = new NpgsqlConnectionStringBuilder(owner).Database };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        try
        {
            await command.ExecuteNonQueryAsync(Ct);
            return "";
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
    }

    [Fact]
    public async Task A_0_16_drain_mid_pass_resumes_its_batch_in_flight_and_its_late_transaction_once_the_owner_installs_the_events_module()
    {
        var owner = await DrainedAsync("handoff");
        var (sink, name) = (new RecordingDrain(), $"d{Guid.CreateVersion7():N}");
        using var host = Drainer(owner, name, sink);
        var drains = host.Services.GetRequiredService<DrainEventsWorker>();
        await OwnerAsync(owner, $"begin; {Written("first")} commit;");
        await OwnerAsync(owner, $"begin; {Written("second")} commit;");
        await OwnerAsync(owner, $"begin; {Written("refused")} commit;");
        EventBatch? lost = null;
        sink.Before = (batch, _) =>
        {
            if (batch.Events.Any(e => e.Scope == "refused"))
            {
                throw new ProductEventsRejectedException([.. batch.Events.Select(e => e.EventId)], "the receiver refuses this payload");
            }
            if (batch.Events.Any(e => e.Scope == "second") && lost is null)
            {
                lost = batch;
                throw new InvalidOperationException("The answer is lost.");
            }
            return Task.CompletedTask;
        };
        // As the drain left it on 0.16.0's tables: the first delivered, the second's batch in flight, its pass open.
        await Assert.ThrowsAnyAsync<Exception>(() => drains.RunAsync(name, Ct));
        Assert.NotNull(lost);
        var cursor = await ScalarAsync(owner, $"select count(*) from levee_event_cursor where drain = '{name}' and pass is not null and pass_pending_txid is not null");
        Assert.Equal(1L, cursor);
        // A transaction that took its id before the owner's deploy and writes after it: read once it commits, never skipped.
        await using var late = new NpgsqlConnection(owner);
        await late.OpenAsync(Ct);
        await using var slow = await late.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand("select pg_current_xact_id()", late, slow))
        {
            await hold.ExecuteNonQueryAsync(Ct);
        }

        await OwnerAsync(owner, Deployed());
        await using (var write = new NpgsqlCommand(Written("late"), late, slow))
        {
            await write.ExecuteNonQueryAsync(Ct);
        }
        await OwnerAsync(owner, $"begin; {Written("third")} commit;");
        for (var run = 0; run < 6; run++)
        {
            await drains.RunAsync(name, Ct);
        }

        // The batch in flight first, exactly as it was sent, so a store keyed by the batch writes it once; the refused one kept.
        var again = sink.Batches.First(b => b.Events.Any(e => e.Scope == "second"));
        Assert.Equal(lost!.Id, again.Id);
        Assert.Equal(lost.Events.Select(e => e.EventId), again.Events.Select(e => e.EventId));
        Assert.Equal(["first", "second", "third"], sink.Events.Select(e => e.Scope).Where(s => s is "first" or "second" or "third"));
        Assert.DoesNotContain(sink.Events, e => e.Scope == "late");
        Assert.Equal(1L, await ScalarAsync(owner, $"select count(*) from levee_event_rejected where drain = '{name}'"));

        await slow.CommitAsync(Ct);
        await drains.RunAsync(name, Ct);
        await drains.RunAsync(name, Ct);

        Assert.Single(sink.Events, e => e.Scope == "late");
        Assert.Equal((long)LeveeSchema.EventsVersion, await ScalarAsync(owner, "select version::bigint from levee_module where name = 'events'"));
    }

    [Fact]
    public async Task A_0_16_drains_rejection_asked_for_again_before_the_upgrade_is_delivered_once_the_events_module_is_installed()
    {
        var owner = await DrainedAsync("replayed");
        var (sink, name) = (new RecordingDrain(), $"d{Guid.CreateVersion7():N}");
        using var host = Drainer(owner, name, sink);
        var drains = host.Services.GetRequiredService<DrainEventsWorker>();
        await OwnerAsync(owner, $"begin; {Written("refused")} commit;");
        sink.Before = (batch, _) => batch.Events.Any(e => e.Scope == "refused")
            ? throw new ProductEventsRejectedException([.. batch.Events.Select(e => e.EventId)], "the receiver refuses this payload")
            : Task.CompletedTask;
        await drains.RunAsync(name, Ct);
        sink.Before = null;
        // Asked as the 0.16.0 owner asked, on 0.16.0's own replay table.
        await OwnerAsync(owner, $"insert into levee_event_replay (drain, event_id) select drain, event_id from levee_event_rejected where drain = '{name}'");

        await OwnerAsync(owner, Deployed());
        await drains.RunAsync(name, Ct);

        Assert.Single(sink.Events, e => e.Scope == "refused");
        Assert.Equal(0L, await ScalarAsync(owner, $"select count(*) from levee_event_rejected where drain = '{name}'"));
    }

    [Fact]
    public async Task A_0_16_drains_role_keeps_its_cursor_until_the_events_module_is_installed_and_a_role_that_never_drained_is_granted_meanwhile()
    {
        var owner = await DrainedAsync("regranted");
        var name = $"d{Guid.CreateVersion7():N}";
        string Moves() => $"insert into levee_event_cursor (drain) values ('{name}') on conflict do nothing; update levee_event_cursor set id = id where drain = '{name}'; "
            + $"select * from levee_event_replay_take('{name}', 'committed', 1)";

        var before = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, LeveeSchema.DrainGrants("drain")));
        Assert.Equal("", await AsDrainAsync(owner, Moves()));
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade);
        var upgraded = await Assert.ThrowsAsync<PostgresException>(() => OwnerAsync(owner, LeveeSchema.DrainGrants("drain")));
        Assert.Equal("", await AsDrainAsync(owner, Moves()));
        var fresh = $"fresh_{Guid.CreateVersion7():N}"[..30];
        await OwnerAsync(owner, $"create role {fresh} login password 'fresh'; {LeveeSchema.DrainGrants(fresh)}");

        Assert.Contains("Levee's events module keeps them from 0.17.0, and it isn't installed there", before.MessageText, StringComparison.Ordinal);
        Assert.Equal(before.MessageText, upgraded.MessageText);
        Assert.StartsWith("Fix: reference Levee.Events", upgraded.Hint, StringComparison.Ordinal);
        Assert.Equal(2L, await ScalarAsync(owner, $"select count(*) from pg_policy where polname = 'levee_drain_{fresh}'"));

        await OwnerAsync(owner, $"{LeveeSchema.Modules(LeveeComposition.Modules)}\n{LeveeSchema.DrainGrants("drain")}");

        Assert.Equal("", await AsDrainAsync(owner, Moves()));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AsDrainAsync(owner, "update levee_event_rejected set reason = reason"));
    }

    [Fact]
    public async Task A_0_16_drains_host_is_refused_naming_the_owners_deploy_and_starts_on_its_kept_role_once_it_ran()
    {
        var owner = await DrainedAsync("started");
        var name = $"d{Guid.CreateVersion7():N}";
        using (var before = Drainer(owner, name, new RecordingDrain()))
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => before.StartAsync(Ct));
            Assert.Contains("The app composes Levee's module events, and public's schema doesn't hold it", refused.Message, StringComparison.Ordinal);
        }

        await OwnerAsync(owner, Deployed());

        using var after = Drainer(owner, name, new RecordingDrain());
        await after.StartAsync(Ct);
        await after.StopAsync(Ct);
        Assert.Equal(1L, await ScalarAsync(owner, $"select count(*) from levee_event_cursor where drain = '{name}'"));
    }

    [Fact]
    public void A_0_16_drains_queued_run_is_this_releases_job_and_its_hold_on_the_drain_the_same_lock()
    {
        var kind = typeof(DrainEvents).GetCustomAttribute<JobKindAttribute>()!.Kind;
        var queued = JsonSerializer.Deserialize<DrainEvents>("{\"drain\":\"warehouse\"}", new OxbowOptions().JsonSerializerOptions);

        Assert.Equal("levee_events", kind);
        Assert.Equal(new DrainEvents("warehouse"), queued);
        Assert.Equal("{\"drain\":\"warehouse\"}", JsonSerializer.Serialize(new DrainEvents("warehouse"), new OxbowOptions().JsonSerializerOptions));
    }

    [Fact]
    public async Task A_drain_held_by_a_0_16_worker_isnt_run_by_this_releases_until_its_let_go()
    {
        var owner = await DrainedAsync("held");
        await OwnerAsync(owner, Deployed());
        var (sink, name) = (new RecordingDrain(), $"d{Guid.CreateVersion7():N}");
        using var host = Drainer(owner, name, sink);
        var drains = host.Services.GetRequiredService<DrainEventsWorker>();
        await OwnerAsync(owner, $"begin; {Written("waiting")} commit;");
        await using var old = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Drain) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString);
        await old.OpenAsync(Ct);
        // The lock a 0.16.0 run holds the drain by, as 0.16.0 names it.
        await using (var hold = new NpgsqlCommand($"select pg_advisory_lock(hashtextextended('levee_event_cursor:' || '{name}', 0))", old))
        {
            await hold.ExecuteNonQueryAsync(Ct);
        }

        Assert.Null(await drains.RunAsync(name, Ct));
        Assert.Empty(sink.Events);

        await using (var release = new NpgsqlCommand("select pg_advisory_unlock_all()", old))
        {
            await release.ExecuteNonQueryAsync(Ct);
        }
        for (var run = 0; run < 3; run++)
        {
            await drains.RunAsync(name, Ct);
        }
        Assert.Single(sink.Events, e => e.Scope == "waiting");
    }

    [Fact]
    public async Task A_record_from_before_0_17_drains_holding_none_before_and_after_the_upgrade_and_a_held_one_after_carries_its_holder()
    {
        var owner = await DrainedAsync("holder");
        var (sink, name) = (new RecordingDrain(), $"d{Guid.CreateVersion7():N}");
        using var host = Drainer(owner, name, sink);
        var drains = host.Services.GetRequiredService<DrainEventsWorker>();
        await OwnerAsync(owner, $"begin; {Written("drained-before")} commit;");
        await drains.RunAsync(name, Ct);
        await OwnerAsync(owner, $"begin; {Written("kept-before")} commit;");

        await OwnerAsync(owner, Deployed());
        await OwnerAsync(owner, $"begin; select set_config('levee.holder', 'agent:1', true); {Written("held-after")} commit;");
        await drains.RunAsync(name, Ct);

        Assert.Equal([("drained-before", null), ("kept-before", null), ("held-after", "agent:1")],
            sink.Events.Select(e => (e.Scope, e.Holder)).Where(e => e.Scope is "drained-before" or "kept-before" or "held-after"));
    }

    private static async Task<long> ScalarAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// 0.22.0's events module (version 3) counts a batch's failures on the drain's cursor: a drain on 0.21.0's module, its batch in
/// flight and a refusal rejected there, carries on once the owner installs it and grants the drain again, counting from then.
/// </summary>
public sealed partial class ReleaseUpgradeTests
{
    [Fact]
    public async Task A_0_21_drain_with_a_batch_in_flight_delivers_it_and_counts_its_failures_once_the_owner_installs_the_events_module_and_grants_it()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.21.0");
        var owner = await InstalledAsync("counted", File.ReadAllText(Path.Combine(upgrades, "schema.sql")),
            File.ReadAllText(Path.Combine(upgrades, "modules.sql")) + "\n" + File.ReadAllText(Path.Combine(upgrades, "grants.sql")) + "\n"
            + File.ReadAllText(Path.Combine(upgrades, "drain.sql")));
        var (sink, name) = (new RecordingDrain(), $"d{Guid.CreateVersion7():N}");
        using var host = Drainer(owner, name, sink);
        var drains = host.Services.GetRequiredService<DrainEventsWorker>();
        foreach (var scope in new[] { "first", "refused", "second" })
        {
            await OwnerAsync(owner, $"begin; {Written(scope)} commit;");
        }
        var lost = false;
        sink.Before = (batch, _) =>
        {
            if (batch.Events.Any(e => e.Scope == "refused"))
            {
                throw new OperationFailedException(Error.Forbidden("access.denied", "The policy refuses this."), new InvalidOperationException());
            }
            if (batch.Events.Any(e => e.Scope == "second") && !lost)
            {
                lost = true;
                throw new InvalidOperationException("The answer is lost.");
            }
            return batch.Events.Any(e => e.Scope == "third") ? throw new TimeoutException("the receiver is slow") : Task.CompletedTask;
        };
        // On 0.21.0's module a refusal is rejected alone, and a transient failure is retried with nothing counted.
        await Assert.ThrowsAsync<InvalidOperationException>(() => drains.RunAsync(name, Ct));

        await OwnerAsync(owner, Deployed());
        await drains.RunAsync(name, Ct);
        await OwnerAsync(owner, $"begin; {Written("third")} commit;");
        await Assert.ThrowsAsync<TimeoutException>(() => drains.RunAsync(name, Ct));

        Assert.Equal(["first", "second"], sink.Events.Select(e => e.Scope).Distinct());
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using (var read = new NpgsqlCommand($"""
            select (select failures from levee_event_cursor where drain = '{name}'),
              (select count(*) from levee_event_rejected where drain = '{name}' and reason = 'access.denied: The policy refuses this.'),
              levee_module_version('events')
            """, connection))
        await using (var reader = await read.ExecuteReaderAsync(Ct))
        {
            await reader.ReadAsync(Ct);
            Assert.Equal((1, 1L, 3), (reader.GetInt32(0), reader.GetInt64(1), reader.GetInt32(2)));
        }
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppSelectsAsync(owner, "select failures from levee_event_cursor"));
    }

    private async Task<string> AppSelectsAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(owner).Database }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        try
        {
            await command.ExecuteNonQueryAsync(Ct);
            return "";
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
    }
}
