using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// An installation of the release before: a Host of this one writes in it unfenced (no partition there can be ended) and is
/// refused an ending, with its fix; upgraded, a partition is ended; with the runtime role's grant of the fence taken back (an
/// earlier release's grants rerun), every scoped unit of work is refused rather than run unheld, a cold Host's and a warm one's.
/// </summary>
public sealed partial class PartitionEndingTests
{
    [Fact]
    public async Task An_upgraded_installation_ends_a_partition_and_one_not_upgraded_or_granted_refuses()
    {
        var name = $"ending_upgrade_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        var db = new Database(owner, new NpgsqlConnectionStringBuilder(postgres.App) { Database = name }.ConnectionString);
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.35.1");
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct));
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, NotesTable + "\n" + LeveeSchema.Grants("app") + $"""

            select set_config('levee.platform', 'on', true);
            insert into ending_notes values (gen_random_uuid(), '{Acme}', 'one');
            """);
        await MembersAsync(owner);
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);

        var writtenBefore = await dispatcher.SendAsync(new AddEndingNote(Acme, "two"), new Person("ada"), Ct);
        var closedBefore = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + OtherTables + "\n" + LeveeSchema.Grants("app")
            + "\nrevoke execute on function levee_partition_fence(text, text) from app;");
        var ungranted = await dispatcher.SendAsync(new EndingNotes(Acme), new Person("ada"), Ct);
        await OwnerAsync(owner, LeveeSchema.Grants("app"));
        var read = await dispatcher.SendAsync(new EndingNotes(Acme), new Person("ada"), Ct);
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        var regranted = await dispatcher.SendAsync(new EndingNotes(Acme), new Person("ada"), Ct);
        await OwnerAsync(owner, LeveeSchema.Grants("app"));
        var closed = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.True(writtenBefore.IsSuccess, writtenBefore.Error?.Message);
        Assert.Equal(LeveeErrors.Internal, closedBefore.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message == PostgresChecks.PartitionEndNotInstalled.Format(Acme, "public"));
        Assert.Equal(LeveeErrors.Internal, ungranted.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message == PostgresChecks.PartitionFenceUngranted.Format(Acme, "public"));
        Assert.Equal(2L, read.Value);
        // Warm: the Host knows the installation holds partitions, and the grant taken back refuses at the database.
        Assert.Equal(LeveeErrors.Internal, regranted.Error?.Code);
        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal("members=0 ended=1 notes=0 kept=0 removed=0 held=0 plan=0 profiles=0 addresses=0", await LeftAsync(db, Acme));
    }
}
