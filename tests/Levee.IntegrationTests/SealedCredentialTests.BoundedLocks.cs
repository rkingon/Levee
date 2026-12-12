using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A read a fill sends waits on a lock for a bounded time: the fill holds its credential table while it waits on the read
/// in-process, where Postgres sees no deadlock, so a migration queued between them would otherwise hold all three forever.
/// </summary>
public sealed partial class SealedCredentialTests
{
    [Fact]
    public async Task A_read_a_fill_sends_queued_behind_a_migration_waiting_on_the_fill_is_answered_transient_and_the_migration_commits()
    {
        var fill = await FillDatabaseAsync($"t{Guid.CreateVersion7():N}");
        using var host = PinnedFillHost(fill);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var connection = await ConnectPlatformOnAsync(dispatcher, elsewhere: false);
        var point = $"zip-{Guid.CreateVersion7():N}";
        var held = LockWaits.Held[point] = (new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously));

        var reading = dispatcher.SendAsync(new ReadSharedRate(point, connection, SharedRateVia.NestedPlatform), Platform, Ct);
        await held.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var migrating = OwnerAsync(fill.Owner, $"alter table {MeterConnectionsDb.PlatformTable} add column migrated integer");
        await StepHosts.EventuallyAsync(async () => await QueuedExclusiveAsync(fill) > 0);
        held.Go.SetResult();
        // Unbounded, Npgsql's command timeout ends the wait instead, as store.unavailable.
        var read = await reading.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        await migrating.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal((LeveeErrors.Contention, ErrorKind.Unavailable, true), (read.Error?.Code, read.Error?.Kind, read.Error?.Transient));
        Assert.Empty(_wire.Sent);
        _wire.Answers(point, 7m);
        Assert.Equal(7m, (await dispatcher.SendAsync(new ReadSharedRate(point, connection, SharedRateVia.NestedPlatform), Platform, Ct)).Value);
    }

    /// <summary>
    /// The bound is a read sent from inside another's alone, the session's own where it's shorter; a call nothing sent waits as
    /// the session does.
    /// </summary>
    [Theory]
    [InlineData(null, "0", "5s")]
    [InlineData("1s", "1s", "1s")]
    [InlineData("1min", "1min", "5s")]
    public async Task A_read_sent_from_inside_another_waits_on_a_lock_at_most_5s_or_the_sessions_shorter_bound(string? session, string fills, string sent)
    {
        var fill = await FillDatabaseAsync($"t{Guid.CreateVersion7():N}");
        var app = session is null ? fill.App : new NpgsqlConnectionStringBuilder(fill.App) { Options = $"-c lock_timeout={session}" }.ConnectionString;
        using var host = PinnedFillHost(fill with { App = app });
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var connection = await ConnectPlatformOnAsync(dispatcher, elsewhere: false);
        var point = $"zip-{Guid.CreateVersion7():N}";
        _wire.Answers(point, 7m);

        var read = await dispatcher.SendAsync(new ReadSharedRate(point, connection, SharedRateVia.NestedPlatform), Platform, Ct);

        Assert.Equal(7m, read.Value);
        Assert.Equal((fills, sent), (LockWaits.Seen[(point, false)], LockWaits.Seen[(point, true)]));
    }

    /// <summary>The backends waiting for an exclusive lock on the platform's credential table.</summary>
    private static async Task<long> QueuedExclusiveAsync(FillDatabase db)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"""
            select count(*) from pg_locks l where l.locktype = 'relation' and l.relation = '{MeterConnectionsDb.PlatformTable}'::regclass
              and l.mode = 'AccessExclusiveLock' and not l.granted
            """, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
