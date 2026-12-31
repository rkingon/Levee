using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

internal sealed class RefusedRow
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public string? Holder { get; init; }

    public required string Name { get; init; }
}

/// <summary>One searched table, a model of its own per table: each isolation a search refuses, and those it fills.</summary>
internal abstract class RefusedDb(DbContextOptions options, string table) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<RefusedRow>(e =>
        {
            e.ToTable(table);
            e.HasKey(r => r.Id);
            e.HasSearch(s => s.Words(r => r.Name));
        });
    }
}

internal sealed class PartitionRows(DbContextOptions<PartitionRows> options) : RefusedDb(options, "refused_partition")
{
    public const string Table = "refused_partition";
}

internal sealed class PartitionReadRows(DbContextOptions<PartitionReadRows> options) : RefusedDb(options, "refused_partition_read")
{
    public const string Table = "refused_partition_read";
}

internal sealed class SharedRows(DbContextOptions<SharedRows> options) : RefusedDb(options, "refused_shared")
{
    public const string Table = "refused_shared";
}

internal sealed class PlatformRows(DbContextOptions<PlatformRows> options) : RefusedDb(options, "refused_platform")
{
    public const string Table = "refused_platform";
}

internal sealed class HeldRows(DbContextOptions<HeldRows> options) : RefusedDb(options, "refused_held")
{
    public const string Table = "refused_held";
}

internal sealed class OpenRows(DbContextOptions<OpenRows> options) : RefusedDb(options, "refused_open")
{
    public const string Table = "refused_open";
}

internal sealed class OwnPolicyRows(DbContextOptions<OwnPolicyRows> options) : RefusedDb(options, "refused_own_policy")
{
    public const string Table = "refused_own_policy";
}

internal sealed class DeferredKeyRows(DbContextOptions<DeferredKeyRows> options) : RefusedDb(options, Table)
{
    public const string Table = "refused_deferred_key";
}

internal sealed class PartitionedRows(DbContextOptions<PartitionedRows> options) : RefusedDb(options, "refused_partitioned")
{
    public const string Table = "refused_partitioned";
}

internal sealed class ReplacedRows(DbContextOptions<ReplacedRows> options) : RefusedDb(options, "replaced")
{
    public const string Table = "replaced";
}

internal sealed class TightenedRows(DbContextOptions<TightenedRows> options) : RefusedDb(options, Table)
{
    public const string Table = "tightened";
}

/// <summary>The tightened table declared again, its holder searched too and no typo forgiven: a new generation, stricter.</summary>
internal sealed class TightenedHeldRows(DbContextOptions<TightenedHeldRows> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<RefusedRow>(e =>
        {
            e.ToTable(TightenedRows.Table);
            e.HasKey(r => r.Id);
            e.HasSearch(s => s.Words(r => r.Name, r => r.Holder).Typos(SearchTypos.None));
        });
    }
}

internal sealed class UnfinishedRows(DbContextOptions<UnfinishedRows> options) : RefusedDb(options, "unfinished")
{
    public const string Table = "unfinished";
}

/// <summary>The replaced table declared again, its holder searched too: what stores other words, so a new generation.</summary>
internal sealed class ReplacedHeldRows(DbContextOptions<ReplacedHeldRows> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<RefusedRow>(e =>
        {
            e.ToTable("replaced");
            e.HasKey(r => r.Id);
            e.HasSearch(s => s.Words(r => r.Name, r => r.Holder));
        });
    }
}

internal sealed class CollatedRow
{
    public required string Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; init; }
}

/// <summary>A text key, its words matched as written: no typo hides a fold that differs.</summary>
internal sealed class CollatedDb(DbContextOptions<CollatedDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<CollatedRow>(e =>
        {
            e.ToTable("collated");
            e.HasKey(r => r.Id);
            e.HasSearch(s => s.Words(r => r.Name).Typos(SearchTypos.None));
        });
    }
}

internal sealed class RekeyedRows(DbContextOptions<RekeyedRows> options) : RefusedDb(options, "rekeyed")
{
    public const string Table = "rekeyed";
}

internal sealed class OutgrownRows(DbContextOptions<OutgrownRows> options) : RefusedDb(options, "outgrown")
{
    public const string Table = "outgrown";
}

internal sealed class RekeyedRow
{
    public Guid Id { get; init; }

    public Guid Other { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; init; }
}

/// <summary>The rekeyed table keyed by its other column.</summary>
internal sealed class RekeyedByOtherDb(DbContextOptions<RekeyedByOtherDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<RekeyedRow>(e =>
        {
            e.ToTable("rekeyed");
            e.HasKey(r => r.Other);
            e.HasSearch(s => s.Words(r => r.Name));
        });
    }
}

/// <summary>The outgrown table searched by its holder alone.</summary>
internal sealed class OutgrownByHolderDb(DbContextOptions<OutgrownByHolderDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<RefusedRow>(e =>
        {
            e.ToTable("outgrown");
            e.HasKey(r => r.Id);
            e.Ignore(r => r.Name);
            e.HasSearch(s => s.Words(r => r.Holder));
        });
    }
}

/// <summary>A text key under a collation of its own, its rows found alike.</summary>
internal sealed class OrderedDb(DbContextOptions<OrderedDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<CollatedRow>(e =>
        {
            e.ToTable("ordered");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).UseCollation("en-US-x-icu");
            e.HasSearch(s => s.Words(r => r.Name));
        });
    }
}

internal sealed class SharedTableSearchDb(DbContextOptions<SharedTableSearchDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RefusedRow>(e =>
        {
            e.ToTable("shared_rows");
            e.HasKey(r => r.Id);
            e.HasOne<CollatedRow>().WithOne().HasForeignKey<CollatedRow>(c => c.Id).HasPrincipalKey<RefusedRow>(r => r.Name);
            e.HasSearch(s => s.Words(r => r.Name));
        });
        modelBuilder.Entity<RekeyedRow>(e =>
        {
            e.ToTable("shared_rows");
            e.HasKey(r => r.Id);
            e.HasOne<RefusedRow>().WithOne().HasForeignKey<RekeyedRow>(r => r.Id);
            e.Ignore(r => r.Name);
            e.Ignore(r => r.Tenant);
            e.Ignore(r => r.Other);
        });
    }
}

internal sealed class SplitSearchDb(DbContextOptions<SplitSearchDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<RefusedRow>(e =>
        {
            e.ToTable("split_rows");
            e.HasKey(r => r.Id);
            e.SplitToTable("split_names", t => t.Property(r => r.Name));
            e.HasSearch(s => s.Words(r => r.Holder));
        });
}

internal sealed class JsonFieldSearchDb(DbContextOptions<JsonFieldSearchDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<RefusedRow>(e =>
        {
            e.ToTable("json_rows");
            e.HasKey(r => r.Id);
            e.Property(r => r.Name).HasColumnType("jsonb");
            e.HasSearch(s => s.Words(r => r.Name));
        });
}

internal sealed class NullableRows(DbContextOptions<NullableRows> options) : RefusedDb(options, "searched_nullable")
{
    public const string Table = "searched_nullable";
}

internal sealed class ReplayedRows(DbContextOptions<ReplayedRows> options) : RefusedDb(options, Table)
{
    public const string Table = "replayed";
}

/// <summary>The replayed table declared again, forgiving fewer typos: the same words stored, matched otherwise.</summary>
internal sealed class ReplayedStrictRows(DbContextOptions<ReplayedStrictRows> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<RefusedRow>(e =>
        {
            e.ToTable(ReplayedRows.Table);
            e.HasKey(r => r.Id);
            e.HasSearch(s => s.Words(r => r.Name).Typos(SearchTypos.Fewer));
        });
    }
}

internal sealed class ForgottenRows(DbContextOptions<ForgottenRows> options) : RefusedDb(options, "forgotten")
{
    public const string Table = "forgotten";
}

internal sealed class PopulatedRows(DbContextOptions<PopulatedRows> options) : RefusedDb(options, "populated")
{
    public const string Table = "populated";
}

/// <summary>Contacts as an earlier declaration had them: the note searched no more.</summary>
internal sealed class ContactsWithoutNoteDb(DbContextOptions<ContactsWithoutNoteDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Contact>(e =>
        {
            e.ToTable("contacts");
            e.HasKey(c => c.Id);
            e.HasSearch(s => s.Words(c => c.Name, c => c.Company).Email(c => c.Email).Phone(c => c.Phone).Code(c => c.Code));
        });
        modelBuilder.Entity<ContactCard>(e =>
        {
            e.ToTable("contact_cards");
            e.Property(c => c.Id).HasConversion(id => id.Value, value => new ContactCardId(value));
            e.HasKey(c => c.Id);
            e.HasSearch(s => s.Words(c => c.Name));
        });
    }
}

/// <summary>The same tables, searched no more.</summary>
internal sealed class ContactsUnsearchedDb(DbContextOptions<ContactsUnsearchedDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Contact>(e =>
        {
            e.ToTable("contacts");
            e.HasKey(c => c.Id);
        });
        modelBuilder.Entity<ContactCard>(e =>
        {
            e.ToTable("contact_cards");
            e.Property(c => c.Id).HasConversion(id => id.Value, value => new ContactCardId(value));
            e.HasKey(c => c.Id);
        });
    }
}

/// <summary>Installing a search: what it refuses, what it grants, what a Host's start holds, and how a table is filled.</summary>
public sealed class SearchInstallTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IModel ModelOf<TContext>()
        where TContext : DbContext
    {
        using var db = (TContext)Activator.CreateInstance(typeof(TContext), new DbContextOptionsBuilder<TContext>().UseNpgsql("Host=localhost").Options)!;
        return db.GetService<IDesignTimeModel>().Model;
    }

    private static string Table(string name) =>
        $"""create table if not exists {name} ("Id" uuid primary key, "Tenant" text not null, "Holder" text, "Name" text not null);""";

    private static string NewTenant() => $"t{Guid.CreateVersion7():N}";

    [Fact]
    public async Task An_app_that_declares_no_search_installs_nothing()
    {
        var name = $"nosearch_{Guid.CreateVersion7():N}";
        await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        async Task<long> CountAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection);
            return (long)(await command.ExecuteScalarAsync(Ct))!;
        }

        Assert.Equal(0, await CountAsync("select count(*) from pg_extension where extname = 'fuzzystrmatch'"));
        Assert.Equal(0, await CountAsync("select count(*) from pg_class where relname like 'levee_search%'"));
        Assert.Equal(0, await CountAsync("select count(*) from pg_proc where proname like 'levee_search%'"));
        // A model declaring none, with nothing installed, still runs clean, and installs nothing either.
        await PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.DeclaredSearch(ModelOf<ContactsUnsearchedDb>()) + LeveeSchema.FillSearch());
        Assert.Equal(0, await CountAsync("select count(*) from pg_proc where proname like 'levee_search%'"));
    }

    [Fact]
    public async Task Every_isolation_but_one_scopes_alone_and_a_key_not_checked_at_once_is_refused_with_its_fix()
    {
        await postgres.ExecuteAsync($"""
            {Table(PartitionRows.Table)} {LeveeSchema.PartitionIsolation(PartitionRows.Table, "Tenant")}
            {Table(PartitionReadRows.Table)} {LeveeSchema.PartitionReadOnly(PartitionReadRows.Table, "Tenant")}
            {Table(SharedRows.Table)} {LeveeSchema.Shared(SharedRows.Table)}
            {Table(PlatformRows.Table)} {LeveeSchema.PlatformOnly(PlatformRows.Table)}
            {Table(HeldRows.Table)} {LeveeSchema.Isolation(HeldRows.Table, "Tenant")} {LeveeSchema.HolderIsolation(HeldRows.Table, "Holder")}
            {Table(OpenRows.Table)}
            {Table(OwnPolicyRows.Table)}
            alter table {OwnPolicyRows.Table} enable row level security;
            alter table {OwnPolicyRows.Table} force row level security;
            create policy levee_scope on {OwnPolicyRows.Table} using ("Tenant" = current_setting('levee.scope', true));
            create table {PartitionedRows.Table} ("Id" uuid not null, "Tenant" text not null, "Holder" text, "Name" text not null, primary key ("Id", "Tenant")) partition by list ("Tenant");
            create table {DeferredKeyRows.Table} ("Id" uuid primary key deferrable initially deferred, "Tenant" text not null, "Holder" text, "Name" text not null);
            {LeveeSchema.Isolation(DeferredKeyRows.Table, "Tenant")}
            """);

        foreach (var (model, said) in new[]
        {
            (ModelOf<PartitionRows>(), "isn't the one EnableScopeIsolation writes"),
            (ModelOf<PartitionReadRows>(), "one scope's alone"),
            (ModelOf<SharedRows>(), "one scope's alone"),
            (ModelOf<PlatformRows>(), "one scope's alone"),
            (ModelOf<HeldRows>(), "one scope's alone"),
            (ModelOf<OpenRows>(), "one scope's alone"),
            (ModelOf<OwnPolicyRows>(), "isn't the one EnableScopeIsolation writes"),
            (ModelOf<PartitionedRows>(), "partitioned or inherited"),
            (ModelOf<DeferredKeyRows>(), "isn't unique and checked at once"),
        })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.DeclaredSearch(model)));
            Assert.Contains(said, refused.MessageText, StringComparison.Ordinal);
            Assert.StartsWith("Fix:", refused.Hint, StringComparison.Ordinal);
        }
        Assert.Equal(0, await postgres.CountAsync("""
            select count(*) from pg_trigger where tgname like 'levee_search%' and tgrelid::regclass::text like 'refused%'
            """));
    }

    [Fact]
    public async Task A_nullable_scope_is_searched_by_the_platform_alone_and_its_words_go_with_its_last_row()
    {
        await postgres.ExecuteAsync($"""
            create table {NullableRows.Table} ("Id" uuid primary key, "Tenant" text, "Holder" text, "Name" text not null);
            {LeveeSchema.Isolation(NullableRows.Table, "Tenant")}
            {SearchOf(NullableRows.Table, ModelOf<NullableRows>())}
            {LeveeSchema.Grants("app")}
            """);
        var id = Guid.CreateVersion7();
        await postgres.ExecuteAsync($"""insert into {NullableRows.Table} values ('{id}', null, null, 'Orphanxq Row')""");

        Assert.Equal(1, await HitsAsync(NullableRows.Table, "", "orphanxq", platform: true));
        Assert.Equal(0, await HitsAsync(NullableRows.Table, "", "orphanxq"));
        Assert.Equal(0, await HitsAsync(NullableRows.Table, "''", "orphanxq"));
        await postgres.ExecuteAsync($"""delete from {NullableRows.Table} where "Id" = '{id}'""");
        var generation = await postgres.TextAsync($"select id from levee_search_index where relation = '{NullableRows.Table}'::regclass");
        Assert.Equal(0, await postgres.CountAsync($"select count(*) from levee_search_{generation}_words where term = 'orphanxq'"));
    }

    /// <summary>How many hits <c>levee_search</c> answers the app's role in <paramref name="scope"/>.</summary>
    private async Task<long> HitsAsync(string table, string scope, string text, bool platform = false, string? connection = null)
    {
        await using var app = new NpgsqlConnection(connection ?? postgres.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(Ct);
        await using var set = new NpgsqlCommand("select set_config('levee.scope', $1, true), set_config('levee.platform', $2, true)", app, tx);
        set.Parameters.AddWithValue(scope);
        set.Parameters.AddWithValue(platform ? "on" : "off");
        await set.ExecuteNonQueryAsync(Ct);
        await using var search = new NpgsqlCommand($"select count(*) from public.levee_search('{table}', $1, 1000)", app, tx);
        search.Parameters.AddWithValue(text);
        return (long)(await search.ExecuteScalarAsync(Ct))!;
    }

    private async Task ContactsAsync()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'contacts'") == 0)
        {
            await using var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql(postgres.Owner).Options);
            await postgres.ExecuteAsync($"""
                {SearchTests.Migration(null, db)}
                {LeveeSchema.Isolation("contacts", "Tenant")}
                {LeveeSchema.Isolation("contact_cards", "Tenant")}
                {LeveeSchema.DeclaredSearch(ModelOf<ContactsDb>())}
                """);
        }
    }

    [Fact]
    public async Task Levees_tables_of_words_are_never_the_apps_roles_through_two_grants_and_the_drains_role_cant_search()
    {
        await ContactsAsync();
        var generation = await postgres.TextAsync("select id from levee_search_index where relation = 'contacts'::regclass");
        await postgres.ExecuteAsync(LeveeSchema.Grants("app"));
        await postgres.ExecuteAsync(LeveeSchema.Grants("app"));
        await postgres.ExecuteAsync(LeveeSchema.DrainGrants("drain"));
        var tenant = NewTenant();
        await postgres.ExecuteAsync($"""insert into contacts ("Id", "Tenant", "Name", "Active") values (gen_random_uuid(), '{tenant}', 'Granted Okafor', true)""");

        Assert.Equal(1, await HitsAsync("contacts", tenant, "okafor"));
        foreach (var table in new[] { "words", "terms", "keys" })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => AsAsync(postgres.App, $"select count(*) from levee_search_{generation}_{table}"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
        foreach (var function in new[] { $"levee_search_{generation}_find(true, null, '{{a}}', null, null, null, null, 10, null)", $"levee_search_{generation}_sync(array[gen_random_uuid()])" })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => AsAsync(postgres.App, $"select * from {function}"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
        var drained = await Assert.ThrowsAsync<PostgresException>(() => AsAsync(postgres.Drain, "select * from levee_search('contacts', 'okafor', 10)"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, drained.SqlState);
        // No definer of search's is PUBLIC's to run.
        Assert.Equal(0, await postgres.CountAsync("""
            select count(*) from pg_proc p cross join lateral aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) x
            where p.proname like 'levee_search%' and p.prosecdef and x.grantee = 0
            """));
    }

    private static async Task AsAsync(string login, string sql)
    {
        await using var connection = new NpgsqlConnection(login);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task A_role_whose_read_of_the_table_was_revoked_is_refused_its_search_too()
    {
        await ContactsAsync();
        var tenant = NewTenant();
        await postgres.ExecuteAsync($"""insert into contacts ("Id", "Tenant", "Name", "Active") values (gen_random_uuid(), '{tenant}', 'Revoked Amari', true)""");
        try
        {
            await postgres.ExecuteAsync("revoke select on contacts from app");
            var refused = await Assert.ThrowsAsync<PostgresException>(() => HitsAsync("contacts", tenant, "amari"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
        finally
        {
            await postgres.ExecuteAsync(LeveeSchema.Grants("app"));
        }
    }

    [Fact]
    public async Task Running_it_again_changes_nothing_and_a_field_dropped_from_the_declaration_leaves_none_of_its_words()
    {
        await ContactsAsync();
        var tenant = NewTenant();
        await postgres.ExecuteAsync($"""insert into contacts ("Id", "Tenant", "Name", "Active", "Note") values (gen_random_uuid(), '{tenant}', 'Dropped Field', true, 'secretnotexq')""");
        var before = await postgres.TextAsync("select id from levee_search_index where relation = 'contacts'::regclass");

        await postgres.ExecuteAsync(LeveeSchema.DeclaredSearch(ModelOf<ContactsDb>()));
        Assert.Equal(before, await postgres.TextAsync("select id from levee_search_index where relation = 'contacts'::regclass"));
        Assert.Equal(1, await HitsAsync("contacts", tenant, "secretnotexq"));

        await postgres.ExecuteAsync(LeveeSchema.DeclaredSearch(ModelOf<ContactsWithoutNoteDb>()));
        var after = await postgres.TextAsync("select id from levee_search_index where relation = 'contacts'::regclass");
        Assert.NotEqual(before, after);
        Assert.Equal(0, await postgres.CountAsync($"select count(*) from pg_class where relname like 'levee\\_search\\_{before}\\_%'"));
        Assert.Equal(0, await postgres.CountAsync($"select count(*) from levee_search_{after}_words where term = 'secretnotexq'"));
        Assert.Equal(0, await HitsAsync("contacts", tenant, "secretnotexq"));
        Assert.Equal(1, await HitsAsync("contacts", tenant, "dropped"));

        await postgres.ExecuteAsync(LeveeSchema.DeclaredSearch(ModelOf<ContactsDb>()));
    }

    /// <summary>
    /// Two contexts over one database, each with its own migrations: one's declaration leaves the other's searches alone, and a
    /// Host of one judges only the tables its model maps.
    /// </summary>
    [Fact]
    public async Task A_declaration_leaves_alone_the_searches_of_tables_its_model_doesnt_map()
    {
        await ContactsAsync();
        await postgres.ExecuteAsync($"""
            create table if not exists forgotten ("Id" uuid primary key, "Tenant" text not null, "Holder" text, "Name" text not null);
            {LeveeSchema.Isolation("forgotten", "Tenant")}
            {LeveeSchema.DeclaredSearch(ModelOf<ForgottenRows>())}
            insert into forgotten values (gen_random_uuid(), 't1', null, 'Elsewhere Quispe');
            """);

        await postgres.ExecuteAsync(LeveeSchema.DeclaredSearch(ModelOf<ContactsDb>()));
        using (var host = HostOf<ContactsDb>())
        {
            await host.StartAsync(Ct);
            await host.StopAsync(Ct);
        }

        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_search_index where relation = 'forgotten'::regclass"));
        Assert.Equal(1, await HitsAsync("forgotten", "t1", "quispe"));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_search_index where relation = 'contacts'::regclass"));
        await CleanAsync("select levee_search_drop(id) from levee_search_index where relation = 'forgotten'::regclass");
    }

    /// <summary>
    /// A table its model maps and no longer declares searched: a Host of that model refuses its search, and the model's declaration
    /// leaves none of its words.
    /// </summary>
    [Fact]
    public async Task A_table_its_model_maps_and_no_longer_declares_searched_is_refused_at_start_and_keeps_none_of_its_words()
    {
        await ContactsAsync();
        using (var host = HostOf<ContactsUnsearchedDb>())
        {
            var refused = await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync(Ct));
            Assert.Contains("contacts: searched, but not declared searched", refused.ToString(), StringComparison.Ordinal);
        }

        await postgres.ExecuteAsync(LeveeSchema.DeclaredSearch(ModelOf<ContactsUnsearchedDb>()));

        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_search_index where relation in ('contacts'::regclass, 'contact_cards'::regclass)"));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from pg_trigger where tgrelid = 'contacts'::regclass and tgname like 'levee_search%'"));
        await postgres.ExecuteAsync(LeveeSchema.DeclaredSearch(ModelOf<ContactsDb>()));
    }

    /// <summary>A table's search, as a model mapping only it would install it, the registry's other tables left as they are.</summary>
    private static string SearchOf(string table, IModel? model = null)
    {
        model ??= ModelOf<ForgottenRows>();
        var sql = LeveeSchema.DeclaredSearch(model);
        // Only the install: the reconciliation after it would drop every table this model doesn't declare.
        return sql[..sql.LastIndexOf("do $levee$", StringComparison.Ordinal)];
    }

    private IHost HostOf<TContext>()
        where TContext : DbContext
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddDbContext<TContext>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveePostgres<TContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        return builder.Build();
    }

    /// <summary>A test's cleanup, as the owner: a lock still held by the test's own reads fails it in seconds, never waits.</summary>
    /// <summary>
    /// A declaration replayed as it was moves no kept read on; replayed with another strictness, its matching rewritten in place,
    /// it moves every kept read on.
    /// </summary>
    [Fact]
    public async Task A_replay_that_rewrites_the_matching_moves_kept_reads_on_and_one_that_changes_nothing_doesnt()
    {
        await postgres.ExecuteAsync($"""
            create table {ReplayedRows.Table} ("Id" uuid primary key, "Tenant" text not null, "Name" text not null);
            {LeveeSchema.Isolation(ReplayedRows.Table, "Tenant")}
            """);
        await postgres.ExecuteAsync(SearchOf(ReplayedRows.Table, ModelOf<ReplayedRows>()));
        var generation = await postgres.TextAsync($"select id from levee_search_index where relation = '{ReplayedRows.Table}'::regclass");
        const string writes = "select coalesce(sum(writes), 0)::bigint from levee_read_generation where partition = ''";
        var before = await postgres.CountAsync(writes);

        await postgres.ExecuteAsync(SearchOf(ReplayedRows.Table, ModelOf<ReplayedRows>()));
        var replayed = await postgres.CountAsync(writes);
        await postgres.ExecuteAsync(SearchOf(ReplayedRows.Table, ModelOf<ReplayedStrictRows>()));
        var stricter = await postgres.CountAsync(writes);

        Assert.Equal(before, replayed);
        Assert.True(stricter > replayed, $"{replayed} then {stricter}");
        Assert.Equal(generation, await postgres.TextAsync($"select id from levee_search_index where relation = '{ReplayedRows.Table}'::regclass"));
    }

    private Task CleanAsync(string sql) => postgres.ExecuteAsync($"set lock_timeout = '10s'; {sql}");

    /// <summary>What other tests searched beside the contacts dropped, so a Host of <see cref="ContactsDb"/> declares the whole of it.</summary>
    private Task OnlyContactsSearchedAsync() => CleanAsync("""
        select levee_search_drop(id) from levee_search_index where relation not in ('contacts'::regclass, 'contact_cards'::regclass);
        """);

    [Fact]
    public async Task A_start_refuses_a_disabled_trigger_a_changed_isolation_and_a_search_still_filling_and_starts_once_held()
    {
        await ContactsAsync();
        await OnlyContactsSearchedAsync();
        var generation = await postgres.TextAsync("select id from levee_search_index where relation = 'contacts'::regclass");
        async Task<string> RefusedAsync()
        {
            using var host = HostOf<ContactsDb>();
            return (await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync(Ct))).ToString();
        }

        await postgres.ExecuteAsync($"alter table contacts disable trigger levee_search_{generation}_update");
        Assert.Contains($"contacts: no levee_search_{generation}_update trigger after each update statement", await RefusedAsync(), StringComparison.Ordinal);
        // Switched on again it can't be trusted, having missed writes: the migration again makes its words again.
        await postgres.ExecuteAsync($"alter table contacts enable trigger levee_search_{generation}_update");
        await postgres.ExecuteAsync($"alter table contacts disable trigger levee_search_{generation}_update");
        await postgres.ExecuteAsync(LeveeSchema.DeclaredSearch(ModelOf<ContactsDb>()));
        var rebuilt = await postgres.TextAsync("select id from levee_search_index where relation = 'contacts'::regclass");
        Assert.NotEqual(generation, rebuilt);
        generation = rebuilt;

        await postgres.ExecuteAsync($"update levee_search_index set state = 'filling' where id = {generation}");
        Assert.Contains("contacts: still filling", await RefusedAsync(), StringComparison.Ordinal);
        await postgres.ExecuteAsync($"update levee_search_index set state = 'ready' where id = {generation}");

        // Its key swapped for one checked only at commit after install: a key used again before the old row's deleter finished
        // could keep that row's postings for the new one.
        await postgres.ExecuteAsync("""alter table contacts drop constraint "PK_contacts", add constraint "PK_contacts" primary key ("Id") deferrable initially deferred""");
        Assert.Contains("contacts: its key Id isn't unique and checked at once (Fix: a primary key on it that isn't deferrable", await RefusedAsync(), StringComparison.Ordinal);
        await postgres.ExecuteAsync("""alter table contacts drop constraint "PK_contacts", add constraint "PK_contacts" primary key ("Id")""");

        await postgres.ExecuteAsync(LeveeSchema.PartitionIsolation("contacts", "Tenant"));
        Assert.Contains("contacts: its isolation changed since its search was installed", await RefusedAsync(), StringComparison.Ordinal);
        var changed = await Assert.ThrowsAsync<PostgresException>(() => HitsAsync("contacts", NewTenant(), "anyone"));
        Assert.Equal("LVS04", changed.SqlState);
        await postgres.ExecuteAsync(LeveeSchema.Isolation("contacts", "Tenant"));

        using var held = HostOf<ContactsDb>();
        await held.StartAsync(Ct);
        await held.StopAsync(Ct);
    }

    /// <summary>
    /// A repeatable-read caller whose snapshot was taken before the table's policy was replaced reads the old policy's rows of the
    /// catalog: its search is refused rather than answered under what it can no longer prove.
    /// </summary>
    [Fact]
    public async Task A_caller_whose_snapshot_predates_a_replaced_policy_is_refused_not_answered_by_the_old_one()
    {
        await ContactsAsync();
        var tenant = NewTenant();
        await postgres.ExecuteAsync($"""insert into contacts ("Id", "Tenant", "Name", "Active") values (gen_random_uuid(), '{tenant}', 'Snapshot Ilunga', true)""");
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, Ct);
        // Its snapshot taken by a read of another table: a read of this one would hold back the policy's change until it ends.
        await using (var set = new NpgsqlCommand($"select set_config('levee.scope', '{tenant}', true), count(*) from levee_audit", app, tx))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }

        // Another transaction commits between: the policy's change is then a later id than the snapshot's next.
        await postgres.ExecuteAsync("create table if not exists between_ids (id int); insert into between_ids values (1);");
        await postgres.ExecuteAsync(LeveeSchema.Isolation("contacts", "Tenant"));
        await using var search = new NpgsqlCommand("select count(*) from levee_search('contacts', 'ilunga', 10)", app, tx);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => search.ExecuteScalarAsync(Ct));

        Assert.Equal("LVS04", refused.SqlState);
        await tx.RollbackAsync(Ct);
        Assert.Equal(1, await HitsAsync("contacts", tenant, "ilunga"));
    }

    /// <summary>
    /// A populated table is left filling by its migration and filled after it, a batch at a time: an ordinary write commits while
    /// the fill runs, and once ready every row, that one included, is found.
    /// </summary>
    [Fact]
    public async Task A_large_table_is_filled_after_its_migration_with_the_apps_writes_committing_meanwhile_and_found_whole_when_ready()
    {
        await postgres.ExecuteAsync($"""
            create table populated ("Id" uuid primary key, "Tenant" text not null, "Holder" text, "Name" text not null);
            {LeveeSchema.Isolation("populated", "Tenant")}
            insert into populated select gen_random_uuid(), 't' || (g % 7), null, 'Filled Person' || g from generate_series(1, 30000) g;
            """);
        await postgres.ExecuteAsync(SearchOfPopulated());
        Assert.Equal("filling", await postgres.TextAsync("select state from levee_search_index where relation = 'populated'::regclass"));
        var unready = await Assert.ThrowsAsync<PostgresException>(() => HitsAsync("populated", "t1", "filled"));
        Assert.Equal("LVS02", unready.SqlState);

        var filling = postgres.ExecuteAsync(LeveeSchema.FillSearch());
        while (await postgres.TextAsync("select coalesce(cursor, '') from levee_search_index where relation = 'populated'::regclass") == "")
        {
            await Task.Delay(20, Ct);
        }
        var written = Guid.CreateVersion7();
        await using (var app = new NpgsqlConnection(postgres.App))
        {
            await app.OpenAsync(Ct);
            await using var tx = await app.BeginTransactionAsync(Ct);
            await using var insert = new NpgsqlCommand($"""
                select set_config('levee.scope', 't3', true);
                insert into populated values ('{written}', 't3', null, 'Meanwhile Writer');
                """, app, tx);
            await insert.ExecuteNonQueryAsync(Ct);
            await tx.CommitAsync(Ct);
        }
        var stateAtCommit = await postgres.TextAsync("select state from levee_search_index where relation = 'populated'::regclass");
        await filling;

        Assert.Equal("filling", stateAtCommit);
        Assert.Equal("ready", await postgres.TextAsync("select state from levee_search_index where relation = 'populated'::regclass"));
        Assert.Equal(1, await HitsAsync("populated", "t3", "meanwhile"));
        Assert.Equal(30001, await postgres.CountAsync($"select count(distinct key) from levee_search_{await postgres.TextAsync("select id from levee_search_index where relation = 'populated'::regclass")}_terms"));
    }

    private static string SearchOfPopulated()
    {
        var sql = LeveeSchema.DeclaredSearch(ModelOf<PopulatedRows>());
        return sql[..sql.LastIndexOf("do $levee$", StringComparison.Ordinal)];
    }

    /// <summary>
    /// A later release's code for a generation (its triggers' functions, its search) is written in place by the upgrade: the same
    /// generation, nothing filled again, its words as they were and found.
    /// </summary>
    [Fact]
    public async Task An_upgrade_writes_a_generations_code_again_in_place_and_finds_its_words_as_they_were()
    {
        await ContactsAsync();
        var tenant = NewTenant();
        await postgres.ExecuteAsync($"""insert into contacts ("Id", "Tenant", "Name", "Active") values (gen_random_uuid(), '{tenant}', 'Inplace Mbeki', true)""");
        var generation = await postgres.TextAsync("select id from levee_search_index where relation = 'contacts'::regclass");
        var terms = await postgres.CountAsync($"select count(*) from levee_search_{generation}_terms");
        // As an earlier release left it: its search finding nothing.
        await postgres.ExecuteAsync($"""
            create or replace function levee_search_{generation}_find(p_all boolean, p_scope text, p_tokens text[], p_emails text[], p_email text, p_code text, p_phone text,
                p_limit integer, p_typos text)
              returns table(key uuid, rank integer, more boolean) language sql stable as $$ select null::uuid, 0, false where false $$;
            """);
        Assert.Equal(0, await HitsAsync("contacts", tenant, "mbeki"));

        await postgres.ExecuteAsync(LeveeSchema.Upgrade());

        Assert.Equal(generation, await postgres.TextAsync("select id from levee_search_index where relation = 'contacts'::regclass"));
        Assert.Equal("ready", await postgres.TextAsync($"select state from levee_search_index where id = {generation}"));
        Assert.Equal(terms, await postgres.CountAsync($"select count(*) from levee_search_{generation}_terms"));
        Assert.Equal(1, await HitsAsync("contacts", tenant, "mbeki"));
    }

    /// <summary>
    /// While a new generation fills, the one it replaces answers and is still kept by its triggers: a row moved to another scope
    /// or a personal word cleared meanwhile is never answered from what it was, and a row written meanwhile is found.
    /// </summary>
    [Fact]
    public async Task The_generation_a_new_one_replaces_is_kept_until_it_takes_its_place_never_answering_what_was()
    {
        await postgres.ExecuteAsync($"""
            create table replaced ("Id" uuid primary key, "Tenant" text not null, "Holder" text, "Name" text not null);
            {LeveeSchema.Isolation("replaced", "Tenant")}
            insert into replaced select gen_random_uuid(), 't1', 'holder' || g, 'Replaced Person' || g from generate_series(1, 12000) g;
            update replaced set "Name" = 'Moverxq Okonkwo' where "Name" = 'Replaced Person7';
            update replaced set "Name" = 'Clearxq Abe' where "Name" = 'Replaced Person8';
            """);
        await postgres.ExecuteAsync(SearchOf(ReplacedRows.Table, ModelOf<ReplacedRows>()));
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());
        var old = await postgres.TextAsync("select id from levee_search_index where relation = 'replaced'::regclass");
        var moved = await postgres.TextAsync("""select "Id" from replaced where "Name" = 'Moverxq Okonkwo'""");

        await postgres.ExecuteAsync(SearchOf(ReplacedRows.Table, ModelOf<ReplacedHeldRows>()));
        Assert.Equal($"{old} ready,{long.Parse(old, System.Globalization.CultureInfo.InvariantCulture) + 1} filling",
            await postgres.TextAsync("select string_agg(id || ' ' || state, ',' order by id) from levee_search_index where relation = 'replaced'::regclass"));
        await postgres.ExecuteAsync($"""
            update replaced set "Tenant" = 't2' where "Id" = '{moved}';
            update replaced set "Name" = 'Zed Moe' where "Name" = 'Clearxq Abe';
            insert into replaced values (gen_random_uuid(), 't1', null, 'Meanwhile Person');
            """);

        Assert.Equal(0, await HitsAsync("replaced", "t1", "moverxq"));
        Assert.Equal(1, await HitsAsync("replaced", "t2", "moverxq"));
        Assert.Equal(0, await HitsAsync("replaced", "t1", "clearxq"));
        Assert.Equal(1, await HitsAsync("replaced", "t1", "meanwhile"));
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());
        Assert.Equal($"{long.Parse(old, System.Globalization.CultureInfo.InvariantCulture) + 1} ready",
            await postgres.TextAsync("select string_agg(id || ' ' || state, ',' order by id) from levee_search_index where relation = 'replaced'::regclass"));
        Assert.Equal(1, await HitsAsync("replaced", "t2", "moverxq"));
        Assert.Equal(0, await HitsAsync("replaced", "t1", "clearxq"));
        Assert.Equal(1, await HitsAsync("replaced", "t1", "holder11999"));
        await CleanAsync("select levee_search_drop(id) from levee_search_index where relation = 'replaced'::regclass");
    }

    /// <summary>
    /// A declaration that adds a field and forgives no typo: while its generation fills, the one it replaces answers, forgiving
    /// none from the moment the declaration commits, asked or not, and every kept read moves on; replayed unchanged meanwhile, it
    /// moves none.
    /// </summary>
    [Fact]
    public async Task A_stricter_declaration_holds_from_its_commit_while_the_generation_it_replaces_answers()
    {
        await postgres.ExecuteAsync($"""
            create table {TightenedRows.Table} ("Id" uuid primary key, "Tenant" text not null, "Holder" text, "Name" text not null);
            {LeveeSchema.Isolation(TightenedRows.Table, "Tenant")}
            insert into {TightenedRows.Table} select gen_random_uuid(), 't1', null, 'Tightened Person' || g from generate_series(1, 12000) g;
            """);
        await postgres.ExecuteAsync(SearchOf(TightenedRows.Table, ModelOf<TightenedRows>()));
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());
        Assert.True(await HitsAsync(TightenedRows.Table, "t1", "tightend") > 0);
        const string writes = "select coalesce(sum(writes), 0)::bigint from levee_read_generation where partition = ''";
        var before = await postgres.CountAsync(writes);

        await postgres.ExecuteAsync(SearchOf(TightenedRows.Table, ModelOf<TightenedHeldRows>()));
        var declared = await postgres.CountAsync(writes);
        await postgres.ExecuteAsync(SearchOf(TightenedRows.Table, ModelOf<TightenedHeldRows>()));

        Assert.Equal("ready,filling", await postgres.TextAsync($"select string_agg(state, ',' order by id) from levee_search_index where relation = '{TightenedRows.Table}'::regclass"));
        Assert.True(declared > before, $"{before} then {declared}");
        Assert.Equal(declared, await postgres.CountAsync(writes));
        Assert.Equal(0, await HitsAsync(TightenedRows.Table, "t1", "tightend"));
        Assert.Equal(0, await postgres.CountAsync($"""
            select count(*) from (select set_config('levee.scope', 't1', true)) s, levee_search('{TightenedRows.Table}', 'tightend', 1000, 'forgiven')
            """));
        Assert.True(await HitsAsync(TightenedRows.Table, "t1", "tightened") > 0);
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());
        Assert.Equal(0, await HitsAsync(TightenedRows.Table, "t1", "tightend"));
        await CleanAsync($"select levee_search_drop(id) from levee_search_index where relation = '{TightenedRows.Table}'::regclass");
    }

    /// <summary>
    /// A generation whose search an earlier build wrote, of a table another model declares: a declaration of this model, which
    /// installs the search the app's role calls, brings it up too, so the other table's search answers before its own migration.
    /// </summary>
    [Fact]
    public async Task A_declaration_brings_up_the_search_of_another_models_table_an_earlier_build_wrote()
    {
        await ContactsAsync();
        await postgres.ExecuteAsync($"""
            create table if not exists forgotten ("Id" uuid primary key, "Tenant" text not null, "Holder" text, "Name" text not null);
            {LeveeSchema.Isolation("forgotten", "Tenant")}
            {SearchOf("forgotten")}
            insert into forgotten values (gen_random_uuid(), 't1', null, 'Brought Nakamura');
            """);
        var generation = await postgres.TextAsync("select id from levee_search_index where relation = 'forgotten'::regclass");
        await postgres.ExecuteAsync($"""
            drop function levee_search_{generation}_find(boolean, text, text[], text[], text, text, text, integer, text);
            create function levee_search_{generation}_find(p_all boolean, p_scope text, p_tokens text[], p_email text, p_code text, p_phone text, p_limit integer)
              returns table(key uuid, rank integer, more boolean) language sql stable as $$ select null::uuid, 0, false where false $$;
            """);
        var stale = await Assert.ThrowsAsync<PostgresException>(() => HitsAsync("forgotten", "t1", "nakamura"));
        Assert.Equal("LVS02", stale.SqlState);

        await postgres.ExecuteAsync(LeveeSchema.DeclaredSearch(ModelOf<ContactsDb>()));

        Assert.Equal(1, await HitsAsync("forgotten", "t1", "nakamura"));
        Assert.Equal(0, await postgres.CountAsync($"select count(*) from pg_proc where proname = 'levee_search_{generation}_find' and pronargs = 7"));
        await CleanAsync("select levee_search_drop(id) from levee_search_index where relation = 'forgotten'::regclass");
    }

    /// <summary>An upgrade run twice over a generation still filling leaves it filling where it was, then filled whole.</summary>
    [Fact]
    public async Task An_upgrade_run_twice_leaves_a_fill_under_way_where_it_was()
    {
        await postgres.ExecuteAsync($"""
            create table unfinished ("Id" uuid primary key, "Tenant" text not null, "Holder" text, "Name" text not null);
            {LeveeSchema.Isolation("unfinished", "Tenant")}
            insert into unfinished select gen_random_uuid(), 't1', null, 'Unfinished Person' || g from generate_series(1, 12000) g;
            """);
        await postgres.ExecuteAsync(SearchOf(UnfinishedRows.Table, ModelOf<UnfinishedRows>()));
        var generation = await postgres.TextAsync("select id from levee_search_index where relation = 'unfinished'::regclass");
        await postgres.TextAsync($"select levee_search_{generation}_fill()::text");
        var cursor = await postgres.TextAsync("select cursor from levee_search_index where relation = 'unfinished'::regclass");

        await postgres.ExecuteAsync(LeveeSchema.Upgrade());
        await postgres.ExecuteAsync(LeveeSchema.Upgrade());

        Assert.Equal($"{generation} filling {cursor}",
            await postgres.TextAsync("select string_agg(id || ' ' || state || ' ' || cursor, ',') from levee_search_index where relation = 'unfinished'::regclass"));
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());
        Assert.Equal(1, await HitsAsync("unfinished", "t1", "person11999"));
        Assert.Equal(12000, await postgres.CountAsync($"select count(distinct key) from levee_search_{generation}_terms"));
        await CleanAsync("select levee_search_drop(id) from levee_search_index where relation = 'unfinished'::regclass");
    }

    /// <summary>
    /// A change to the table rolled back, and a lock on its catalog row, leave the row read as the one that holds: neither fails a
    /// search, then or after.
    /// </summary>
    [Fact]
    public async Task A_change_rolled_back_or_a_lock_on_the_tables_catalog_row_never_fails_a_search()
    {
        await ContactsAsync();
        var tenant = NewTenant();
        await postgres.ExecuteAsync($"""insert into contacts ("Id", "Tenant", "Name", "Active") values (gen_random_uuid(), '{tenant}', 'Rolled Nakamura', true)""");

        await postgres.ExecuteAsync("""
            begin;
            savepoint undone;
            alter table contacts add column undone text;
            drop policy levee_scope on contacts;
            rollback to savepoint undone;
            commit;
            begin;
            select 1 from pg_class where oid = 'contacts'::regclass for update;
            select 1 from pg_policy where polrelid = 'contacts'::regclass for update;
            commit;
            """);

        Assert.Equal(1, await HitsAsync("contacts", tenant, "nakamura"));
        Assert.Equal(1, await HitsAsync("contacts", tenant, "nakamura"));
    }

    /// <summary>
    /// A text key and a searched column each under a collation of their own: written, searched and removed alike, and folded
    /// under the database's one collation, so a row's words and a search's are the same.
    /// </summary>
    [Fact]
    public async Task A_key_and_a_field_under_collations_of_their_own_are_written_and_searched_folded_alike()
    {
        await postgres.ExecuteAsync($"""
            create table collated ("Id" text collate "en-US-x-icu" primary key, "Tenant" text not null, "Name" text collate "tr-x-icu" not null);
            {LeveeSchema.Isolation("collated", "Tenant")}
            {SearchOf("collated", ModelOf<CollatedDb>())}
            insert into collated values ('B-1', 't1', 'IZMIR Kaya'), ('a-2', 't1', 'Ömer Kaya');
            update collated set "Name" = 'IZMIR Kayaoglu' where "Id" = 'B-1';
            delete from collated where "Id" = 'a-2';
            """);

        Assert.Equal(1, await HitsAsync("collated", "t1", "IZMIR"));
        Assert.Equal(1, await HitsAsync("collated", "t1", "izmir kayaoglu"));
        Assert.Equal(0, await HitsAsync("collated", "t1", "omer"));
        await CleanAsync("select levee_search_drop(id) from levee_search_index where relation = 'collated'::regclass");
    }

    /// <summary>A candidate the re-read from the table drops (kept words that no longer match a row) leaves the answer saying rows may be missing.</summary>
    [Fact]
    public async Task A_candidate_the_re_read_drops_leaves_the_answer_saying_rows_may_be_missing()
    {
        await ContactsAsync();
        var tenant = NewTenant();
        var generation = await postgres.TextAsync("select id from levee_search_index where relation = 'contacts'::regclass");
        await postgres.ExecuteAsync($"""
            with copy as (insert into levee_search_{generation}_words (scope, term) values ('{tenant}', 'strayxq') returning id)
            insert into levee_search_{generation}_terms select '{tenant}', 'strayxq', 1, gen_random_uuid(), id from copy;
            """);

        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand($"select set_config('levee.scope', '{tenant}', true)", app, tx))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var search = new NpgsqlCommand("select coalesce(key, 'none') || ' ' || truncated::text from levee_search('contacts', 'strayxq', 10)", app, tx);
        Assert.Equal("none true", (string)(await search.ExecuteScalarAsync(Ct))!);
    }

    /// <summary>
    /// A trigger of the search's name and function whose definition isn't Levee's (a condition that lets every write past it) is
    /// refused by a start, and the migration again makes the search again, its writes kept once more.
    /// </summary>
    [Fact]
    public async Task A_trigger_whose_definition_isnt_levees_is_refused_and_the_migration_again_makes_its_search_again()
    {
        await ContactsAsync();
        await OnlyContactsSearchedAsync();
        var generation = await postgres.TextAsync("select id from levee_search_index where relation = 'contacts'::regclass");
        await postgres.ExecuteAsync($"""
            drop trigger levee_search_{generation}_insert on contacts;
            create trigger levee_search_{generation}_insert after insert on contacts referencing new table as new_rows
              for each statement when (false) execute function levee_search_{generation}_insert();
            """);
        using (var host = HostOf<ContactsDb>())
        {
            var refused = await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync(Ct));
            Assert.Contains($"no levee_search_{generation}_insert trigger", refused.ToString(), StringComparison.Ordinal);
        }

        await postgres.ExecuteAsync(LeveeSchema.DeclaredSearch(ModelOf<ContactsDb>()));
        var tenant = NewTenant();
        await postgres.ExecuteAsync($"""insert into contacts ("Id", "Tenant", "Name", "Active") values (gen_random_uuid(), '{tenant}', 'Repaired Odhiambo', true)""");

        Assert.NotEqual(generation, await postgres.TextAsync("select id from levee_search_index where relation = 'contacts'::regclass"));
        Assert.Equal(1, await HitsAsync("contacts", tenant, "odhiambo"));
        using var held = HostOf<ContactsDb>();
        await held.StartAsync(Ct);
        await held.StopAsync(Ct);
    }

    /// <summary>A key moved to another column, its old generation's keys name no row: it's dropped at once, never answering them.</summary>
    [Fact]
    public async Task A_key_moved_to_another_column_drops_the_generation_of_the_old_one_at_once()
    {
        await postgres.ExecuteAsync($"""
            create table rekeyed ("Id" uuid primary key, "Other" uuid not null unique, "Tenant" text not null, "Holder" text, "Name" text not null);
            {LeveeSchema.Isolation("rekeyed", "Tenant")}
            insert into rekeyed select gen_random_uuid(), gen_random_uuid(), 't1', null, 'Rekeyed Person' || g from generate_series(1, 10001) g;
            """);
        await postgres.ExecuteAsync(SearchOf(RekeyedRows.Table, ModelOf<RekeyedRows>()));
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());
        var old = await postgres.TextAsync("select id from levee_search_index where relation = 'rekeyed'::regclass");

        await postgres.ExecuteAsync(SearchOf(RekeyedRows.Table, ModelOf<RekeyedByOtherDb>()));

        Assert.Equal("filling", await postgres.TextAsync("select string_agg(state, ',') from levee_search_index where relation = 'rekeyed'::regclass"));
        Assert.Equal(0, await postgres.CountAsync($"select count(*) from pg_class where relname like 'levee\\_search\\_{old}\\_%'"));
        var unready = await Assert.ThrowsAsync<PostgresException>(() => HitsAsync("rekeyed", "t1", "rekeyed"));
        Assert.Equal("LVS02", unready.SqlState);
        await CleanAsync("select levee_search_drop(id) from levee_search_index where relation = 'rekeyed'::regclass");
    }

    /// <summary>
    /// The declaration replayed with an older generation beside it that can no longer be kept (a column it reads dropped): that
    /// one is dropped, and the table's writes go on.
    /// </summary>
    [Fact]
    public async Task A_declaration_replayed_drops_an_older_generation_that_can_no_longer_be_kept()
    {
        await postgres.ExecuteAsync($"""
            create table outgrown ("Id" uuid primary key, "Tenant" text not null, "Holder" text, "Name" text not null);
            {LeveeSchema.Isolation("outgrown", "Tenant")}
            insert into outgrown select gen_random_uuid(), 't1', 'holder' || g, 'Outgrown Person' || g from generate_series(1, 10001) g;
            """);
        await postgres.ExecuteAsync(SearchOf(OutgrownRows.Table, ModelOf<OutgrownRows>()));
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());
        var old = await postgres.TextAsync("select id from levee_search_index where relation = 'outgrown'::regclass");
        await postgres.ExecuteAsync(SearchOf(OutgrownRows.Table, ModelOf<OutgrownByHolderDb>()));

        await postgres.ExecuteAsync("""alter table outgrown drop column "Name";""");
        await postgres.ExecuteAsync(SearchOf(OutgrownRows.Table, ModelOf<OutgrownByHolderDb>()));
        await postgres.ExecuteAsync("""insert into outgrown ("Id", "Tenant", "Holder") values (gen_random_uuid(), 't1', 'holderlatexq')""");

        Assert.Equal(0, await postgres.CountAsync($"select count(*) from levee_search_index where id = {old}"));
        await postgres.ExecuteAsync(LeveeSchema.FillSearch());
        Assert.Equal(1, await HitsAsync("outgrown", "t1", "holderlatexq"));
        await CleanAsync("select levee_search_drop(id) from levee_search_index where relation = 'outgrown'::regclass");
    }

    /// <summary>Words are split and folded under Levee's collation whatever the collation of the value they're made from.</summary>
    [Fact]
    public async Task Words_are_classified_under_levees_collation_whatever_the_values()
    {
        await ContactsAsync();

        Assert.Equal("{иван}", await postgres.TextAsync("""select levee_search_words('Иван' collate "C")::text"""));
        Assert.Equal("{иван}", await postgres.TextAsync("select levee_search_tokens('Иван')::text"));
        Assert.Equal("иван7", await postgres.TextAsync("""select levee_search_identifier('code', 'ИВАН-7' collate "C")"""));
    }

    /// <summary>
    /// A digit to a search is a Unicode decimal digit, as .NET's <see cref="System.Text.Rune.IsDigit(System.Text.Rune)"/> has
    /// it, in every script in use, astral ones included, whatever the database's locale; a number that isn't a decimal digit
    /// (a circled one, a fraction, a Roman numeral) isn't one. Held to these: digits Unicode adds later come with each side's version.
    /// </summary>
    [Fact]
    public async Task A_digit_to_a_search_is_a_unicode_decimal_digit_in_every_script_in_use()
    {
        await ContactsAsync();
        // The zero of each: ASCII, Arabic-Indic, Persian, N'Ko, Devanagari, Bengali, Gurmukhi, Gujarati, Oriya, Tamil, Telugu,
        // Kannada, Malayalam, Thai, Lao, Tibetan, Myanmar, Khmer, Mongolian, full-width, mathematical bold, Adlam.
        int[] zeros = [0x30, 0x660, 0x6F0, 0x7C0, 0x966, 0x9E6, 0xA66, 0xAE6, 0xB66, 0xBE6, 0xC66, 0xCE6, 0xD66, 0xE50, 0xED0, 0xF20,
            0x1040, 0x17E0, 0x1810, 0xFF10, 0x1D7CE, 0x1E950];
        var digits = zeros.SelectMany(z => Enumerable.Range(z, 10)).ToArray();
        int[] others = ['a', 'é', 'ж', 'ب', 'क', '中', 0x2460, 0xBD, 0x216B, 0xB2, 0x0BF0];

        Assert.All(digits.Concat(others), cp => Assert.Equal(System.Text.Rune.IsDigit(new System.Text.Rune(cp)), digits.Contains(cp)));
        Assert.Equal("", await postgres.TextAsync($"""
            select coalesce(string_agg(to_hex(cp), ','), '') from unnest(array[{string.Join(",", digits)}]) cp
            where levee_search_allowance(pg_catalog.chr(cp) || 'bcdef', 'forgiven') <> 0
            """));
        Assert.Equal("", await postgres.TextAsync($"""
            select coalesce(string_agg(to_hex(cp), ','), '') from unnest(array[{string.Join(",", others)}]) cp
            where levee_search_allowance(pg_catalog.chr(cp) || 'bcdef', 'forgiven') = 0
            """));
    }

    /// <summary>
    /// Rows ranked alike come highest key first in their key's own collation, as the candidates were capped in: there Z follows a,
    /// where ordinal puts it first.
    /// </summary>
    [Fact]
    public async Task Rows_ranked_alike_come_highest_key_first_in_their_keys_own_collation()
    {
        await postgres.ExecuteAsync($"""
            create table ordered ("Id" text collate "en-US-x-icu" primary key, "Tenant" text not null, "Name" text not null);
            {LeveeSchema.Isolation("ordered", "Tenant")}
            {SearchOf("ordered", ModelOf<OrderedDb>())}
            {LeveeSchema.Grants("app")}
            insert into ordered values ('Z', 't1', 'Tied Kaya'), ('a', 't1', 'Tied Kaya');
            """);
        SearchPage<CollatedRow> first;
        // Its transaction ended before the cleanup, which takes the table's lock.
        await using (var app = new NpgsqlConnection(postgres.App))
        {
            await app.OpenAsync(Ct);
            await using var tx = await app.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand("select set_config('levee.scope', 't1', true)", app, tx))
            {
                await set.ExecuteNonQueryAsync(Ct);
            }
            await using (var db = new OrderedDb(new DbContextOptionsBuilder<OrderedDb>().UseNpgsql(app).Options))
            {
                await db.Database.UseTransactionAsync(tx, Ct);
                first = await db.Set<CollatedRow>().AsNoTracking().SearchAsync("kaya", 1, Ct);
            }
            await tx.RollbackAsync(Ct);
        }

        Assert.Equal(["Z"], first.Rows.Select(r => r.Id));
        await CleanAsync("select levee_search_drop(id) from levee_search_index where relation = 'ordered'::regclass");
    }

    /// <summary>
    /// Every statement Levee sends for search is ASCII, comments included: it reaches databases that aren't UTF8, where a
    /// character past ASCII the database's encoding can't hold fails the whole statement, search declared or not.
    /// </summary>
    [Fact]
    public void Every_statement_levee_sends_for_search_is_ascii()
    {
        foreach (var (name, sql) in new[]
        {
            ("Create", LeveeSchema.Create()), ("Upgrade", LeveeSchema.Upgrade()), ("FillSearch", LeveeSchema.FillSearch()),
            ("DeclaredSearch", LeveeSchema.DeclaredSearch(ModelOf<ContactsDb>())), ("none declared", LeveeSchema.DeclaredSearch(ModelOf<ContactsUnsearchedDb>())),
        })
        {
            var past = sql.Select((c, i) => (c, i)).FirstOrDefault(x => x.c > 127);
            Assert.True(past == default, $"{name}: U+{(int)past.c:X4} at {past.i}: ...{sql[Math.Max(0, past.i - 60)..Math.Min(sql.Length, past.i + 20)]}...");
        }
    }

    /// <summary>A table shared with another entity, an entity split over tables, and a field stored as JSON are refused (an owned type can't declare one: HasSearch takes an entity's own builder).</summary>
    [Fact]
    public void A_shared_or_split_table_and_a_field_stored_as_another_type_are_refused()
    {
        foreach (var model in new[] { ModelOf<SharedTableSearchDb>(), ModelOf<SplitSearchDb>(), ModelOf<JsonFieldSearchDb>() })
        {
            var refused = Assert.Throws<InvalidOperationException>(() => LeveeSchema.DeclaredSearch(model));
            Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A whole number of each width (nullable, value-converted) is words, an enum stored by its name is text, and a field may be
    /// words and one identifier; an enum stored as a number, a decimal, a date or a flag, a number as an identifier, a field twice
    /// as words and one as two identifiers are each refused with its fix as the model is built.
    /// </summary>
    [Fact]
    public void A_whole_number_is_words_a_field_words_and_one_identifier_and_the_rest_refused_with_its_fix()
    {
        var declared = Assert.Single(Searches.Of(ModelOf<WholeNumbersSearchDb>()));
        Assert.Equal("w1=Name;w2=Stock;w3=Doors;w4=Number;w5=Interior;w6=Phone;p7=Phone", declared.Definition.Split(";key=Id;")[1]);
        Assert.Single(Searches.Of(ModelOf<NumberSearchDb>()));
        foreach (var (refused, said) in new (Func<IModel>, string)[]
        {
            (() => ModelOf<ColourSearchDb>(), "TypedRow's search names Colour, an enum stored as a number"),
            (() => ModelOf<TrimSearchDb>(), "TypedRow's search names Trim, an enum stored as a number"),
            (() => ModelOf<PaintSearchDb>(), "TypedRow's search names Paint, an enum stored as a number"),
            (() => ModelOf<PricedSearchDb>(), "TypedRow's search names Price, stored as Decimal, neither text nor a whole number"),
            (() => ModelOf<SoldSearchDb>(), "TypedRow's search names Sold, stored as DateOnly, neither text nor a whole number"),
            (() => ModelOf<CertifiedSearchDb>(), "TypedRow's search names Certified, stored as Boolean, neither text nor a whole number"),
            (() => ModelOf<NumberCodeSearchDb>(), "TypedRow's search names Stock, stored as Int64, as an identifier"),
            (() => ModelOf<WordsTwiceSearchDb>(), "TypedRow's search names Name twice as words, or as two identifiers"),
            (() => ModelOf<TwoIdentifiersSearchDb>(), "TypedRow's search names Phone twice as words, or as two identifiers"),
            (() => ModelOf<WordsThenEmailNameSearchDb>(), "TypedRow's search names Phone twice as words, or as two identifiers (an email's name made words is its words)"),
            (() => ModelOf<EmailNameThenWordsSearchDb>(), "TypedRow's search names Phone twice as words, or as two identifiers (an email's name made words is its words)"),
        })
        {
            var message = Assert.Throws<InvalidOperationException>(refused).Message;
            Assert.StartsWith(said, message, StringComparison.Ordinal);
            Assert.Contains("Fix:", message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_field_secret_sealed_not_text_or_a_key_of_two_columns_is_refused_as_the_model_is_built()
    {
        Assert.Contains("[Secret]", Assert.Throws<InvalidOperationException>(() => ModelOf<SecretSearchDb>()).Message, StringComparison.Ordinal);
        Assert.Contains("[Secret]", Assert.Throws<InvalidOperationException>(() => ModelOf<SecretValueSearchDb>()).Message, StringComparison.Ordinal);
        Assert.Contains("neither text nor a whole number", Assert.Throws<InvalidOperationException>(() => ModelOf<PricedSearchDb>()).Message, StringComparison.Ordinal);
        Assert.Contains("one column", Assert.Throws<InvalidOperationException>(() => ModelOf<PairKeySearchDb>()).Message, StringComparison.Ordinal);
        Assert.Contains("no field", Assert.Throws<InvalidOperationException>(() => ModelOf<EmptySearchDb>()).Message, StringComparison.Ordinal);
    }
}

internal sealed class SecretRow
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    [Secret]
    public required string TaxId { get; init; }

    public required Identity Identity { get; init; }

    public int Age { get; init; }
}

internal sealed record Identity(string Passport);

internal sealed class SecretSearchDb(DbContextOptions<SecretSearchDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<SecretRow>(e =>
        {
            e.HasKey(r => r.Id);
            e.ComplexProperty(r => r.Identity);
            e.HasSearch(s => s.Words(r => r.TaxId));
        });
}

internal sealed class SecretValueRow
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    [Secret]
    public required Identity Identity { get; init; }
}

internal sealed class SecretValueSearchDb(DbContextOptions<SecretValueSearchDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<SecretValueRow>(e =>
        {
            e.HasKey(r => r.Id);
            e.ComplexProperty(r => r.Identity);
            e.HasSearch(s => s.Code(r => r.Identity.Passport));
        });
}

internal sealed class NumberSearchDb(DbContextOptions<NumberSearchDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<SecretRow>(e =>
        {
            e.HasKey(r => r.Id);
            e.Ignore(r => r.TaxId);
            e.ComplexProperty(r => r.Identity);
            e.HasSearch(s => s.Words(r => r.Age));
        });
}

internal enum RowColour
{
    Red,
    Blue,
}

/// <summary>A row with a field of every kind a search reads or refuses.</summary>
internal sealed class TypedRow
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; init; }

    public string? Phone { get; init; }

    public long Stock { get; init; }

    public short? Doors { get; init; }

    public StockNumber Number { get; init; }

    public decimal Price { get; init; }

    public DateOnly Sold { get; init; }

    public bool Certified { get; init; }

    public RowColour Colour { get; init; }

    public RowColour? Trim { get; init; }

    public RowColour Paint { get; init; }

    public RowColour Interior { get; init; }
}

/// <summary>A search of <see cref="TypedRow"/> as <paramref name="declare"/> declares it, each model its own.</summary>
internal abstract class TypedSearchDb(DbContextOptions options, Action<SearchBuilder<TypedRow>> declare) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<TypedRow>(e =>
        {
            e.HasKey(r => r.Id);
            e.Property(r => r.Number).HasConversion(n => n.Value, value => new StockNumber(value));
            e.Property(r => r.Paint).HasConversion<int>();
            e.Property(r => r.Interior).HasConversion<string>();
            e.HasSearch(declare);
        });
}

internal sealed class WholeNumbersSearchDb(DbContextOptions<WholeNumbersSearchDb> options)
    : TypedSearchDb(options, s => s.Words(r => r.Name, r => r.Stock, r => r.Doors, r => r.Number, r => r.Interior).Phone(r => r.Phone).Words(r => r.Phone));

internal sealed class PricedSearchDb(DbContextOptions<PricedSearchDb> options) : TypedSearchDb(options, s => s.Words(r => r.Price));

internal sealed class SoldSearchDb(DbContextOptions<SoldSearchDb> options) : TypedSearchDb(options, s => s.Words(r => r.Sold));

internal sealed class CertifiedSearchDb(DbContextOptions<CertifiedSearchDb> options) : TypedSearchDb(options, s => s.Words(r => r.Certified));

internal sealed class ColourSearchDb(DbContextOptions<ColourSearchDb> options) : TypedSearchDb(options, s => s.Words(r => r.Colour));

internal sealed class TrimSearchDb(DbContextOptions<TrimSearchDb> options) : TypedSearchDb(options, s => s.Words(r => r.Trim));

internal sealed class PaintSearchDb(DbContextOptions<PaintSearchDb> options) : TypedSearchDb(options, s => s.Words(r => r.Paint));

internal sealed class NumberCodeSearchDb(DbContextOptions<NumberCodeSearchDb> options) : TypedSearchDb(options, s => s.Words(r => r.Name).Code(r => r.Stock));

internal sealed class WordsTwiceSearchDb(DbContextOptions<WordsTwiceSearchDb> options) : TypedSearchDb(options, s => s.Words(r => r.Name).Words(r => r.Name));

internal sealed class TwoIdentifiersSearchDb(DbContextOptions<TwoIdentifiersSearchDb> options) : TypedSearchDb(options, s => s.Words(r => r.Name).Phone(r => r.Phone).Code(r => r.Phone));

internal sealed class WordsThenEmailNameSearchDb(DbContextOptions<WordsThenEmailNameSearchDb> options)
    : TypedSearchDb(options, s => s.Words(r => r.Name, r => r.Phone).Email(r => r.Phone, nameAsWords: true));

internal sealed class EmailNameThenWordsSearchDb(DbContextOptions<EmailNameThenWordsSearchDb> options)
    : TypedSearchDb(options, s => s.Email(r => r.Phone, nameAsWords: true).Words(r => r.Name, r => r.Phone));

internal sealed class PairKeySearchDb(DbContextOptions<PairKeySearchDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<RefusedRow>(e =>
        {
            e.HasKey(r => new { r.Id, r.Tenant });
            e.HasSearch(s => s.Words(r => r.Name));
        });
}

internal sealed class EmptySearchDb(DbContextOptions<EmptySearchDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<RefusedRow>(e =>
        {
            e.HasKey(r => r.Id);
            e.HasSearch(_ => { });
        });
}
