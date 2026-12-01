using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>A tenant's connection, shared by every mode of the tenant: its table isolated by the scope's partition.</summary>
internal sealed class TenantLink
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }
}

internal sealed class TenantLinksDb(DbContextOptions<TenantLinksDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<TenantLink>(e =>
        {
            e.ToTable("tenant_links");
            e.Property(l => l.Id).HasColumnName("id");
            e.Property(l => l.Tenant).HasColumnName("tenant");
        });
    }
}

/// <summary>A table isolated by the scope's partition, and the roles Levee makes, as the app's own role reaches them.</summary>
public sealed class PartitionIsolationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Once per database: a table every mode of a tenant shares, and one held to the exact scope beside it.</summary>
    private async Task TablesAsync()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'tenant_links'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table tenant_links (id uuid primary key, tenant text not null);
                {LeveeSchema.PartitionIsolation("tenant_links", "tenant")}
                create table mode_links (id uuid primary key, scope text not null);
                {LeveeSchema.Isolation("mode_links", "scope")}
                """);
        }
    }

    private async Task<object?> AsAppAsync(string scope, string sql, bool platform = false)
    {
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var transaction = await app.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("select set_config('levee.scope', $1, true), set_config('levee.platform', $2, true)", app, transaction))
        {
            set.Parameters.Add(new NpgsqlParameter { Value = scope });
            set.Parameters.Add(new NpgsqlParameter { Value = platform ? "on" : "" });
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var run = new NpgsqlCommand(sql, app, transaction);
        var answer = await run.ExecuteScalarAsync(Ct);
        await transaction.CommitAsync(Ct);
        return answer;
    }

    private static string NewTenant() => $"t{Guid.CreateVersion7():N}";

    [Fact]
    public async Task Every_subscope_of_a_partition_reads_and_writes_its_rows_and_no_other_scope_reaches_them()
    {
        await TablesAsync();
        var (tenant, other) = (NewTenant(), NewTenant());
        var (live, test) = (WorkScope.Partitioned(tenant, "live"), WorkScope.Partitioned(tenant, "test"));

        await AsAppAsync(live, $"insert into tenant_links values (gen_random_uuid(), '{tenant}')");
        await AsAppAsync(test, $"insert into tenant_links values (gen_random_uuid(), '{tenant}')");

        string Count() => $"select count(*) from tenant_links where tenant = '{tenant}'";
        Assert.Equal(2L, await AsAppAsync(live, Count()));
        Assert.Equal(2L, await AsAppAsync(test, Count()));
        Assert.Equal(2L, await AsAppAsync(tenant, Count()));
        Assert.Equal(0L, await AsAppAsync(WorkScope.Partitioned(other, "live"), Count()));
        Assert.Equal(0L, await AsAppAsync("", Count()));
        Assert.Equal(2L, await AsAppAsync("", Count(), platform: true));
        var stray = await Assert.ThrowsAsync<PostgresException>(() =>
            AsAppAsync(WorkScope.Partitioned(other, "live"), $"insert into tenant_links values (gen_random_uuid(), '{tenant}')"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, stray.SqlState);
        var moved = await AsAppAsync(live, $"update tenant_links set tenant = '{other}' where tenant = '{tenant}'").ContinueWith(t => t.Exception?.InnerException);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, Assert.IsType<PostgresException>(moved).SqlState);
    }

    /// <summary>What the partition doesn't hold, the exact scope still does: a row of a tenant's live mode is no row of its test mode.</summary>
    [Fact]
    public async Task A_table_isolated_by_the_exact_scope_keeps_each_subscope_apart()
    {
        await TablesAsync();
        var tenant = NewTenant();
        var (live, test) = (WorkScope.Partitioned(tenant, "live"), WorkScope.Partitioned(tenant, "test"));

        await AsAppAsync(live, $"insert into mode_links values (gen_random_uuid(), '{live}')");

        Assert.Equal(1L, await AsAppAsync(live, $"select count(*) from mode_links where scope = '{live}'"));
        Assert.Equal(0L, await AsAppAsync(test, $"select count(*) from mode_links where scope = '{live}'"));
    }

    [Fact]
    public async Task A_partitioned_table_is_granted_as_its_policy_is_made_and_the_hosts_start_holds_it()
    {
        await TablesAsync();
        var tenant = NewTenant();
        await AsAppAsync(WorkScope.Partitioned(tenant, "live"), $"insert into tenant_links values (gen_random_uuid(), '{tenant}')");
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddDbContext<TenantLinksDb>(o => o.UseNpgsql(postgres.App));
        // No catalog: its versioned operations name roots this context doesn't map, which start would refuse first.
        builder.Services.AddLeveePostgres<TenantLinksDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        using var host = builder.Build();

        await host.StartAsync(Ct);
        await using var scope = host.Services.CreateAsyncScope();
        await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
            .BeginAsync(new WorkScope(WorkScope.Partitioned(tenant, "test"), ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        var seen = await scope.ServiceProvider.GetRequiredService<TenantLinksDb>().Set<TenantLink>().CountAsync(Ct);
        await host.StopAsync(Ct);

        Assert.Equal(1, seen);
        foreach (var privilege in new[] { "select", "insert", "update", "delete" })
        {
            Assert.Equal("True", await postgres.TextAsync("select has_table_privilege('app', 'tenant_links', $1)", privilege));
        }
        Assert.Equal("False", await postgres.TextAsync("select has_table_privilege('app', 'tenant_links', 'truncate')"));
    }

    [Fact]
    public async Task Levees_roles_are_made_once_held_to_what_its_grants_accept_and_never_the_owner()
    {
        var (fresh, raised) = ($"r{Guid.CreateVersion7():N}"[..20], $"r{Guid.CreateVersion7():N}"[..20]);
        await postgres.ExecuteAsync($"create role {raised} login createdb createrole bypassrls");

        await postgres.ExecuteAsync(LeveeSchema.Roles(fresh, raised));
        await postgres.ExecuteAsync(LeveeSchema.Roles(fresh, raised));

        foreach (var role in new[] { fresh, raised })
        {
            Assert.Equal("t|f|f|f|f|f", await postgres.TextAsync(
                "select concat_ws('|', rolcanlogin, rolsuper, rolbypassrls, rolcreaterole, rolcreatedb, rolreplication) from pg_roles where rolname = $1", role));
        }
        Assert.Equal("False", await postgres.TextAsync("select has_schema_privilege('public', 'public', 'create')"));
        Assert.Equal("False", await postgres.TextAsync("select has_database_privilege('public', current_database(), 'temporary')"));
        var owner = await postgres.TextAsync("select current_user");
        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.Roles(owner)));
        Assert.Contains("is the owner", refused.MessageText, StringComparison.Ordinal);
        Assert.Equal("True", await postgres.TextAsync("select rolsuper from pg_roles where rolname = current_user"));
        // Levee's grants accept what Roles made: run and rolled back, so the fixture's runtime role stays the one registered.
        await using var connection = new NpgsqlConnection(postgres.Owner);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var grants = new NpgsqlCommand(LeveeSchema.Grants(fresh), connection, tx))
        {
            await grants.ExecuteNonQueryAsync(Ct);
        }
        await tx.RollbackAsync(Ct);
    }
}
