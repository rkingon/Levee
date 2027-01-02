using Levee.EntityFrameworkCore;
using Levee.Generated;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// An installation of the release before: a Host of this one whose catalog ends partitions doesn't start on it, one whose catalog
/// doesn't does; one already running writes in it unfenced (no partition there can be ended) and is refused an ending, with its
/// fix; upgraded, a partition is ended; with the runtime role's grant of the fence taken back (an earlier release's grants rerun),
/// every scoped unit of work is refused rather than run unheld, a cold Host's and a warm one's.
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

        var startedBefore = await StartProblemsAsync(db, LeveeComposition.Catalog);
        var startedWithoutEnding = await StartProblemsAsync(db, Unending);
        var writtenBefore = await dispatcher.SendAsync(new AddEndingNote(Acme, "two"), new Person("ada"), Ct);
        var closedBefore = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + OtherTables + "\n" + LeveeSchema.Grants("app")
            + "\nrevoke execute on function levee_partition_fence(text, text) from app;");
        var ungranted = await dispatcher.SendAsync(new EndingNotes(Acme), new Person("ada"), Ct);
        var startedUngranted = await StartProblemsAsync(db, LeveeComposition.Catalog);
        await OwnerAsync(owner, LeveeSchema.Grants("app"));
        var started = await StartProblemsAsync(db, LeveeComposition.Catalog);
        var read = await dispatcher.SendAsync(new EndingNotes(Acme), new Person("ada"), Ct);
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        var regranted = await dispatcher.SendAsync(new EndingNotes(Acme), new Person("ada"), Ct);
        await OwnerAsync(owner, LeveeSchema.Grants("app"));
        var closed = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.Contains(EndingUninstalled, startedBefore);
        Assert.DoesNotContain(startedWithoutEnding, p => p.Contains("EndsPartition", StringComparison.Ordinal));
        Assert.Contains(EndingUninstalled, startedUngranted);
        Assert.DoesNotContain(EndingUninstalled, started);
        Assert.True(writtenBefore.IsSuccess, writtenBefore.Error?.Message);
        Assert.Equal(LeveeErrors.Internal, closedBefore.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message == PostgresChecks.PartitionEndNotInstalled.Format("ending.close", "public"));
        Assert.Equal(LeveeErrors.Internal, ungranted.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception?.Message == PostgresChecks.PartitionFenceUngranted.Format(Acme, "public"));
        Assert.Equal(2L, read.Value);
        // Warm: the Host knows the installation holds partitions, and the grant taken back refuses at the database.
        Assert.Equal(LeveeErrors.Internal, regranted.Error?.Code);
        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal("members=0 ended=1 notes=0 kept=0 removed=0 held=0 plan=0 profiles=0 addresses=0", await LeftAsync(db, Acme));
    }

    /// <summary>
    /// A schema with the raising fence alone, as a prerelease of this one upgraded it, a partition of it ended: its grants run and
    /// keep what's there, a Host whose catalog ends partitions doesn't start on it (one whose catalog doesn't does), and the ended
    /// partition is refused all the same, by the fence's raise; upgraded and granted, the same Host's refusal is answered, no
    /// query of EF's logged as failing.
    /// </summary>
    [Fact]
    public async Task A_schema_with_the_raising_fence_alone_still_refuses_an_ended_partition_and_is_answered_once_upgraded()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, $"""
            insert into levee_partition_ended (partition, ended_by, finished) values ('initech', 'ada', true);
            drop function levee_partition_fenced(text, text);
            {LeveeSchema.Grants("app")}
            """);
        using var logs = new LevelledLogs();
        using var host = Build(db, logs);
        var dispatcher = DispatcherOf(host);
        var client = new Integration("tool-client", "initech", new HashSet<string> { "ending.read" });

        var granted = await ScalarAsync(db, "select string_agg(p.proname, ',' order by p.proname) from pg_proc p where p.proname in ('levee_partition_fence', 'levee_partition_fenced', 'levee_partition_end', 'levee_partition_end_finish') and has_function_privilege('app', p.oid, 'execute')");
        var startedTrial = await StartProblemsAsync(db, LeveeComposition.Catalog);
        var startedTrialWithoutEnding = await StartProblemsAsync(db, Unending);
        var raised = await dispatcher.SendAsync(new EndingNotes("initech"), client, Ct);
        await OwnerAsync(db.Owner, PostgresFixture.SchemaUpgrade + "\n" + LeveeSchema.Grants("app"));
        var started = await StartProblemsAsync(db, LeveeComposition.Catalog);
        var loud = logs.Entries.Count(EfError);
        var answered = await dispatcher.SendAsync(new EndingNotes("initech"), client, Ct);

        Assert.Equal("levee_partition_end,levee_partition_end_finish,levee_partition_fence", granted);
        Assert.Contains(EndingUninstalled, startedTrial);
        Assert.DoesNotContain(startedTrialWithoutEnding, p => p.Contains("EndsPartition", StringComparison.Ordinal));
        Assert.Equal(LeveeErrors.PartitionEnded, raised.Error?.Code);
        Assert.True(loud > 0);
        Assert.DoesNotContain(EndingUninstalled, started);
        Assert.Equal(LeveeErrors.PartitionEnded, answered.Error?.Code);
        Assert.Equal(loud, logs.Entries.Count(EfError));
    }

    private static string EndingUninstalled
    {
        get
        {
            var ending = LeveeComposition.Catalog.All.Where(o => o.EndsPartition).Select(o => o.Name).Order(StringComparer.Ordinal).ToList();
            return PostgresChecks.PartitionEndNotInstalledAtStart.Format(string.Join(", ", ending), ending.Count == 1 ? "ends its partition" : "end their partitions", "public", "");
        }
    }

    /// <summary>The test app's catalog with no operation that ends its partition.</summary>
    private static OperationCatalog Unending => new(LeveeComposition.Catalog.All.Where(o => !o.EndsPartition));

    /// <summary>What the Host's start says of the database, its catalog <paramref name="catalog"/>.</summary>
    private static async Task<IReadOnlyList<string>> StartProblemsAsync(Database db, OperationCatalog catalog)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(catalog);
        builder.Services.AddDbContext<EndingDb>(o => o.UseNpgsql(db.App));
        builder.Services.AddLeveePostgres<EndingDb>();
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        return await new IsolationAtStart<EndingDb>().ProblemsAsync(scope.ServiceProvider, Ct);
    }

    /// <summary>
    /// A module keeping partitions' rows installed from before its part of an ending (its function gone, its version set back, as
    /// the release before left it): every ending is refused, its fix said, nothing changed; installed again with the runtime
    /// role's grants, the partition is ended with the module's rows.
    /// </summary>
    [Theory]
    [InlineData("api_access")]
    [InlineData("inbound")]
    [InlineData("invitations")]
    [InlineData("webhooks")]
    public async Task A_module_installed_from_before_its_part_refuses_the_ending_until_its_installed_again(string module)
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, ModuleRows(Acme) + $"""
            drop function levee_partition_end_{module}(text);
            update levee_module set version = version - 1 where name = '{module}';
            """);
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);

        var refused = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
        var refusedLeft = await LeftAsync(db, Acme);
        var refusedModules = await ModulesLeftAsync(db, Acme);
        await OwnerAsync(db.Owner, PostgresFixture.Modules + "\n" + LeveeSchema.Grants("app"));
        var closed = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Assert.Contains(Logged.Entries, e => e.Exception is PostgresException { SqlState: "0A000" } pg
            && pg.MessageText.StartsWith($"Levee's module {module} keeps rows of the partition {Acme}", StringComparison.Ordinal)
            && pg.Hint!.StartsWith($"Fix: as the schema's owner, run this release's LeveeSchema.Modules with {module}", StringComparison.Ordinal));
        Assert.Equal("members=2 ended=0 notes=2 kept=1 removed=1 held=4 plan=1 profiles=1 addresses=1", refusedLeft);
        Assert.Equal(AllLive, refusedModules);
        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal(NoneLive, await ModulesLeftAsync(db, Acme));
    }

    /// <summary>
    /// This release's API access installed over a core from before partitions end (as a migration's CredentialLeads installs it):
    /// a key is issued as before, no partition there being ended; where the tombstone is there without the fence, refused.
    /// </summary>
    [Fact]
    public async Task This_releases_api_access_over_an_older_core_issues_as_before_and_refuses_a_tombstone_without_its_fence()
    {
        var name = $"ending_old_core_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = name }.ConnectionString;
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.35.1");
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct));
        await OwnerAsync(owner, await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(owner, LeveeSchema.Modules(Levee.Generated.LeveeComposition.Modules.Where(m => m is ApiAccess.ApiAccessModule)) + "\n" + Leads);
        var issue = $"select levee_api_key_admin_issue('{Acme}', null, gen_random_uuid(), '{KeyLead}', '{{0}}', {Hash}, array['ending.read'], null)";

        await RuntimeScalarAsync(app, AsStaff, string.Format(System.Globalization.CultureInfo.InvariantCulture, issue, "before"));
        await OwnerAsync(owner, "create table levee_partition_ended (partition text primary key)");
        var refused = await Assert.ThrowsAsync<PostgresException>(() => RuntimeScalarAsync(app, AsStaff, string.Format(System.Globalization.CultureInfo.InvariantCulture, issue, "after")));

        Assert.Equal(1L, await ScalarAsync(new Database(owner, app), "select count(*) from levee_api_key where prefix = 'before'"));
        Assert.Equal("55000", refused.SqlState);
        Assert.StartsWith("Fix: as the schema's owner, run this release's LeveeSchema.Upgrade", refused.Hint, StringComparison.Ordinal);
    }
}
