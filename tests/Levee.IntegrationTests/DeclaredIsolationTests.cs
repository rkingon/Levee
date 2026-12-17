using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A table its mapping declares one scope's (HasScopeIsolation, as a module's does), isolated by the migration from its own
/// target model and held to exactly that policy as the Host starts, read as the app's role.
/// </summary>
public sealed class DeclaredIsolationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Installed<TContext>()
        where TContext : DbContext
    {
        using var db = (TContext)Activator.CreateInstance(typeof(TContext), new DbContextOptionsBuilder<TContext>().UseNpgsql().Options)!;
        return LeveeSchema.DeclaredIsolation(db.Model);
    }

    private async Task<long> CountAsAppAsync(string scope, string table) => (long)(await AsAppAsync(scope, $"select count(*) from {table}")).Answer!;

    /// <summary><paramref name="sql"/> as the runtime role in <paramref name="scope"/>: its answer (the rows a write touched), or the SQLSTATE refusing it.</summary>
    private async Task<(object? Answer, string? Refused)> AsAppAsync(string scope, string sql)
    {
        await using var db = new NpgsqlConnection(postgres.App);
        await db.OpenAsync(Ct);
        await using var tx = await db.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("select set_config('levee.scope', $1, true)", db, tx) { Parameters = { new() { Value = scope } } })
        {
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, db, tx);
        try
        {
            var answer = sql.StartsWith("select", StringComparison.Ordinal) ? await command.ExecuteScalarAsync(Ct) : await command.ExecuteNonQueryAsync(Ct);
            await tx.CommitAsync(Ct);
            return (answer, null);
        }
        catch (PostgresException e)
        {
            return (null, e.SqlState);
        }
    }

    private Task<string> PoliciesAsync(string table) =>
        postgres.TextAsync($"select string_agg(polname, ',' order by polname) from pg_policy where polrelid = '{table}'::regclass");

    [Fact]
    public async Task The_declared_policy_is_installed_and_installing_it_again_changes_nothing()
    {
        await postgres.ExecuteAsync("""
            create table declared_plans ("Id" uuid primary key, "Tenant" text not null, "Name" text not null);
            insert into declared_plans values (gen_random_uuid(), 'acme', 'a'), (gen_random_uuid(), 'globex', 'g');
            """);

        await postgres.ExecuteAsync(Installed<DeclaredPlansDb>());
        await postgres.ExecuteAsync(Installed<DeclaredPlansDb>());

        Assert.Equal("levee_scope", await PoliciesAsync("declared_plans"));
        Assert.Equal(1, await CountAsAppAsync("acme", "declared_plans"));
    }

    [Fact]
    public async Task A_table_shared_before_is_one_scopes_after()
    {
        await postgres.ExecuteAsync($"""
            create table declared_shared ("Id" uuid primary key, "Tenant" text not null, "Name" text not null);
            {LeveeSchema.Shared("declared_shared")}
            insert into declared_shared values (gen_random_uuid(), 'acme', 'a'), (gen_random_uuid(), 'globex', 'g');
            """);
        Assert.Equal(2, await CountAsAppAsync("acme", "declared_shared"));

        await postgres.ExecuteAsync(Installed<DeclaredSharedDb>());

        Assert.Equal("levee_scope", await PoliciesAsync("declared_shared"));
        Assert.Equal(1, await CountAsAppAsync("acme", "declared_shared"));
    }

    [Fact]
    public async Task A_policy_of_the_apps_own_beside_it_refuses_the_migration()
    {
        await postgres.ExecuteAsync("""
            create table declared_foreign ("Id" uuid primary key, "Tenant" text not null, "Name" text not null);
            alter table declared_foreign enable row level security;
            create policy anyone on declared_foreign using (true);
            """);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(Installed<DeclaredForeignDb>()));

        Assert.Contains("has policies of its own (anyone)", refused.MessageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bounded_scope_column_compares_the_whole_scope_so_a_longer_one_sharing_its_prefix_reads_nothing()
    {
        await postgres.ExecuteAsync("""
            create table declared_bounded ("Id" uuid primary key, "Tenant" character varying(8) not null, "Name" text not null);
            insert into declared_bounded values (gen_random_uuid(), 'tenant-a', 'a');
            """);

        await postgres.ExecuteAsync(Installed<DeclaredBoundedDb>());

        Assert.Equal(1, await CountAsAppAsync("tenant-a", "declared_bounded"));
        Assert.Equal(0, await CountAsAppAsync("tenant-a-other", "declared_bounded"));
    }

    [Fact]
    public async Task A_Guid_scope_is_its_key_as_Guid_ToString_spells_it_and_no_other_spelling_reads_or_writes_its_rows()
    {
        var (acme, globex) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await postgres.ExecuteAsync($"""
            create table declared_guids ("Id" uuid primary key, "Tenant" uuid not null, "Name" text not null);
            insert into declared_guids values (gen_random_uuid(), '{acme}', 'a'), (gen_random_uuid(), '{globex}', 'g');
            """);

        await postgres.ExecuteAsync(Installed<DeclaredGuidsDb>());

        Assert.Equal(1, await CountAsAppAsync(acme.ToString(), "declared_guids"));
        Assert.Equal((1, (string?)null), await WriteAsync(acme.ToString()));
        // Each another key of Levee's (its audit, its quotas, its cached reads), though Postgres reads each as the same uuid.
        foreach (var spelled in new[] { acme.ToString().ToUpperInvariant(), acme.ToString("B"), acme.ToString("N") })
        {
            Assert.Equal(0, await CountAsAppAsync(spelled, "declared_guids"));
            Assert.Equal(0, (await AsAppAsync(spelled, """update declared_guids set "Name" = 'taken'""")).Answer);
            Assert.Equal(0, (await AsAppAsync(spelled, """delete from declared_guids""")).Answer);
            Assert.Equal((null, PostgresErrorCodes.InsufficientPrivilege), await WriteAsync(spelled));
        }
        // A key that isn't a Guid's names none of its rows, rather than failing the statement.
        Assert.Equal(0, await CountAsAppAsync("acme", "declared_guids"));
        Assert.Equal(2, await CountAsAppAsync(acme.ToString(), "declared_guids"));

        async Task<(object?, string?)> WriteAsync(string scope) =>
            await AsAppAsync(scope, $"""insert into declared_guids values (gen_random_uuid(), '{acme}', 'written')""");
    }

    [Theory]
    [InlineData(true, "uuid")]
    [InlineData(false, "text")]
    public void A_scope_is_compared_as_the_text_of_the_column_its_conversion_stores_it_in(bool storedAsGuid, string stored)
    {
        using var db = new ConvertedDb(new DbContextOptionsBuilder<ConvertedDb>().UseNpgsql().Options, storedAsGuid);

        var (_, _, _, columnType) = Assert.Single(EntityFrameworkCore.DeclaredIsolation.Of(db.Model));

        Assert.Equal(stored, columnType);
        Assert.Contains("(\"Tenant\")::text operator(pg_catalog.=) (select nullif(public.levee_scope(), '')) collate pg_catalog.\"C\"", LeveeSchema.DeclaredIsolation(db.Model),
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_migration_with_no_target_model_is_told_to_have_one_and_one_declaring_nothing_adds_nothing()
    {
        var empty = Assert.Throws<InvalidOperationException>(() => new Undesigned().UpOperations);
        using var undeclared = new UndeclaredDb(new DbContextOptionsBuilder<UndeclaredDb>().UseNpgsql().Options);
        var nothing = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        nothing.EnableDeclaredIsolation(undeclared.Model);

        Assert.Contains("a target model that maps nothing", empty.Message, StringComparison.Ordinal);
        Assert.Empty(nothing.Operations);
    }

    [Fact]
    public void A_scope_in_a_column_that_holds_neither_a_string_nor_a_Guid_is_refused_as_it_is_declared()
    {
        using var db = new NumberedDb(new DbContextOptionsBuilder<NumberedDb>().UseNpgsql().Options);

        var refused = Assert.Throws<InvalidOperationException>(() => db.Model);

        Assert.Contains("declares its scope in Tenant, stored as Int32", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_scope_named_through_another_row_is_refused_as_it_is_declared()
    {
        using var db = new NestedDb(new DbContextOptionsBuilder<NestedDb>().UseNpgsql().Options);

        var refused = Assert.Throws<ArgumentException>(() => db.Model);

        Assert.Contains("HasScopeIsolation takes the property its table's scope is in", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("declared", null)]
    [InlineData("shared", "its policy isn't scope isolation on Tenant")]
    [InlineData("another column", "its policy isn't scope isolation on Tenant")]
    [InlineData("declared guid", null)]
    // As an installer before 0.15.0 wrote it: the key cast to a uuid, so two spellings of a key would share its rows.
    [InlineData("cast guid", "its levee_scope policy isn't the one EnableScopeIsolation, EnableScopePartitionIsolation or EnableDeclaredIsolation writes (one from before 0.15.0")]
    // A Guid's column made text, which could hold its key spelled another way.
    [InlineData("text guid", "its column is text, not the uuid its Guid is stored as, so it could hold a key spelled another way (its case, its braces)")]
    public async Task The_start_holds_the_table_to_the_policy_its_mapping_declares(string installed, string? refusal)
    {
        var table = $"declared_start_{installed.Replace(' ', '_')}";
        var guid = installed.EndsWith("guid", StringComparison.Ordinal);
        await postgres.ExecuteAsync($"""
            create collation if not exists levee_test_caseless (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
            create table {table} ("Id" uuid primary key, "Tenant" {installed switch { "text guid" => "text collate levee_test_caseless", _ when guid => "uuid", _ => "text" }} not null, "Name" text not null);
            {installed switch
            {
                "declared" or "declared guid" => "",
                "shared" => LeveeSchema.Shared(table),
                "cast guid" => $"""
                    {LeveeSchema.Isolation(table, "Tenant")}
                    drop policy levee_scope on {table};
                    create policy levee_scope on {table} using (levee_platform() or "Tenant" = nullif(levee_scope(), '')::uuid)
                      with check (levee_platform() or "Tenant" = nullif(levee_scope(), '')::uuid);
                    """,
                "text guid" => LeveeSchema.Isolation(table, "Tenant"),
                _ => LeveeSchema.Isolation(table, "Name"),
            }}
            """);
        if (installed.StartsWith("declared", StringComparison.Ordinal))
        {
            await postgres.ExecuteAsync(LeveeSchema.DeclaredIsolation(StartModel(table, guid)));
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(new StartTable(table, guid));
        builder.Services.AddDbContext<DeclaredStartDb>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<DeclaredStartDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();

        var problems = await ActivatorUtilities.CreateInstance<PostgresUnitOfWorkFactory<DeclaredStartDb>>(scope.ServiceProvider).ProblemsAtStartAsync(Ct);

        var declared = problems.Where(p => p.Contains("(HasScopeIsolation)", StringComparison.Ordinal)).ToList();
        if (refusal is null)
        {
            Assert.Empty(declared);
        }
        else
        {
            var problem = Assert.Single(declared);
            Assert.Contains($"{(guid ? "GuidPlan" : "Plan")} declares its table {table} one scope's by Tenant (HasScopeIsolation), but {refusal}", problem, StringComparison.Ordinal);
            Assert.Contains("Fix: in a migration (dotnet ef migrations add, then in its Up), migrationBuilder.EnableDeclaredIsolation(TargetModel)", problem, StringComparison.Ordinal);
        }
    }

    private static Microsoft.EntityFrameworkCore.Metadata.IModel StartModel(string table, bool guid)
    {
        using var db = new DeclaredStartDb(new DbContextOptionsBuilder<DeclaredStartDb>().UseNpgsql().Options, new StartTable(table, guid));
        return db.Model;
    }
}

internal sealed class Plan
{
    public Guid Id { get; private set; }
    public string Tenant { get; private set; } = "";
    public string Name { get; private set; } = "";
}

internal sealed class GuidPlan
{
    public Guid Id { get; private set; }
    public Guid Tenant { get; private set; }
    public string Name { get; private set; } = "";
}

internal sealed class NumberedPlan
{
    public Guid Id { get; private set; }
    public int Tenant { get; private set; }
}

internal abstract class DeclaredModel(DbContextOptions options, string table, string? columnType = null, bool guid = false) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        if (guid)
        {
            modelBuilder.Entity<GuidPlan>(e =>
            {
                e.ToTable(table);
                e.HasKey(p => p.Id);
                e.HasScopeIsolation(p => p.Tenant);
            });
            return;
        }
        modelBuilder.Entity<Plan>(e =>
        {
            e.ToTable(table);
            e.HasKey(p => p.Id);
            if (columnType is not null)
            {
                e.Property(p => p.Tenant).HasColumnType(columnType);
            }
            e.HasScopeIsolation(p => p.Tenant);
        });
    }
}

internal sealed class DeclaredPlansDb(DbContextOptions<DeclaredPlansDb> options) : DeclaredModel(options, "declared_plans");

internal sealed class DeclaredSharedDb(DbContextOptions<DeclaredSharedDb> options) : DeclaredModel(options, "declared_shared");

internal sealed class DeclaredForeignDb(DbContextOptions<DeclaredForeignDb> options) : DeclaredModel(options, "declared_foreign");

internal sealed class DeclaredBoundedDb(DbContextOptions<DeclaredBoundedDb> options) : DeclaredModel(options, "declared_bounded", "character varying(8)");

internal sealed class DeclaredGuidsDb(DbContextOptions<DeclaredGuidsDb> options) : DeclaredModel(options, "declared_guids", guid: true);

internal sealed record StartTable(string Name, bool Guid = false);

/// <summary>One model per table its test names, so each case's Host maps its own.</summary>
internal sealed class DeclaredStartDb(DbContextOptions<DeclaredStartDb> options, StartTable table) : DeclaredModel(options, table.Name, guid: table.Guid)
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, TableKeyed>();

    public string Table => table.Name;

    private sealed class TableKeyed : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), ((DeclaredStartDb)context).Table, designTime);
    }
}

/// <summary>A migration written by hand, with no Designer: its target model maps nothing.</summary>
internal sealed class Undesigned : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.EnableDeclaredIsolation(TargetModel);
}

internal sealed class UndeclaredDb(DbContextOptions<UndeclaredDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Plan>(e => e.ToTable("undeclared_plans"));
}

internal sealed class NestedPlan
{
    public Guid Id { get; private set; }
    public string Tenant { get; private set; } = "";
    public NestedPlan? Parent { get; private set; }
}

internal sealed class NestedDb(DbContextOptions<NestedDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<NestedPlan>(e => e.HasScopeIsolation(p => p.Parent!.Tenant));
}

/// <summary>A string scope stored as a uuid, or a Guid's stored as text, by HasConversion&lt;T&gt;() alone.</summary>
internal sealed class ConvertedDb(DbContextOptions<ConvertedDb> options, bool storedAsGuid) : DbContext(options)
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, Keyed>();

    public bool StoredAsGuid => storedAsGuid;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        if (storedAsGuid)
        {
            modelBuilder.Entity<Plan>(e => { e.ToTable("converted_plans"); e.Property(p => p.Tenant).HasConversion<Guid>(); e.HasScopeIsolation(p => p.Tenant); });
        }
        else
        {
            modelBuilder.Entity<GuidPlan>(e => { e.ToTable("converted_plans"); e.Property(p => p.Tenant).HasConversion<string>(); e.HasScopeIsolation(p => p.Tenant); });
        }
    }

    private sealed class Keyed : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), ((ConvertedDb)context).StoredAsGuid, designTime);
    }
}

internal sealed class NumberedDb(DbContextOptions<NumberedDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<NumberedPlan>(e => e.HasScopeIsolation(p => p.Tenant));
}
