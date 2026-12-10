using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.IntegrationTests;

/// <summary><c>EnableScopePartitionReadOnly</c>: a partition's rows, read in every subscope of it and written by the platform alone, as the runtime role.</summary>
public sealed class PartitionReadOnlyTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<IHost> StartedAsync()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'plans'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table plans (id uuid primary key, tenant text not null, seats integer not null);
                {LeveeSchema.PartitionReadOnly("plans", "tenant")}
                insert into plans values ('00000000-0000-0000-0000-0000000000a1', 'acme', 5), ('00000000-0000-0000-0000-0000000000b1', 'globex', 9);
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<PlansDb>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<PlansDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        return builder.Build();
    }

    private static async Task<T> InAsync<T>(IHost host, WorkScope scope, Func<PlansDb, Task<T>> work)
    {
        await using var services = host.Services.CreateAsyncScope();
        var factory = services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
        await using var unit = await factory.BeginAsync(scope, new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        var answer = await work(services.ServiceProvider.GetRequiredService<PlansDb>());
        await unit.CommitAsync(Ct);
        return answer;
    }

    private static Task<long> SeatsAsync(IHost host, string? scope) => InAsync(host, new WorkScope(scope, ReadOnly: true), db => db.Database
        .SqlQueryRaw<long>("select coalesce(sum(seats), 0)::int8 as \"Value\" from plans").SingleAsync(Ct));

    [Fact]
    public async Task A_partition_reads_its_rows_in_every_subscope_and_another_partition_reads_none()
    {
        using var host = await StartedAsync();

        Assert.Equal(5, await SeatsAsync(host, "acme"));
        Assert.Equal(5, await SeatsAsync(host, WorkScope.Partitioned("acme", "live")));
        Assert.Equal(9, await SeatsAsync(host, WorkScope.Partitioned("globex", "test")));
        Assert.Equal(0, await SeatsAsync(host, "acmes"));
    }

    [Fact]
    public async Task A_partitions_operation_writes_none_of_its_own_rows_and_the_platform_writes_them()
    {
        using var host = await StartedAsync();
        var factory = host.Services.GetRequiredService<IUnitOfWorkFactory>();

        var inserted = await Assert.ThrowsAnyAsync<Exception>(() => InAsync(host, new WorkScope(WorkScope.Partitioned("acme", "live"), ReadOnly: false), db => db.Database
            .ExecuteSqlRawAsync("insert into plans values (gen_random_uuid(), 'acme', 50)", Ct)));
        var changed = await InAsync(host, new WorkScope("acme", ReadOnly: false), db => db.Database.ExecuteSqlRawAsync("update plans set seats = 50", Ct));
        var removed = await InAsync(host, new WorkScope("acme", ReadOnly: false), db => db.Database.ExecuteSqlRawAsync("delete from plans", Ct));
        var id = Guid.CreateVersion7();
        var platform = await InAsync(host, new WorkScope(null, ReadOnly: false), db => db.Database
            .ExecuteSqlAsync($"insert into plans values ({id}, 'initech', 3)", Ct));

        Assert.Equal(LeveeErrors.ScopeViolation, factory.Classify(inserted)?.Code);
        Assert.Equal((0, 0, 1), (changed, removed, platform));
        Assert.Equal(5, await SeatsAsync(host, "acme"));
        Assert.Equal(3, await SeatsAsync(host, WorkScope.Partitioned("initech", "live")));
    }

    [Fact]
    public async Task EFs_writes_of_a_row_the_partition_reads_change_nothing_a_tracked_one_answering_stale()
    {
        using var host = await StartedAsync();
        var factory = host.Services.GetRequiredService<IUnitOfWorkFactory>();
        var acme = new WorkScope(WorkScope.Partitioned("acme", "live"), ReadOnly: false);
        var id = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

        var updated = await InAsync(host, acme, db => db.Set<Plan>().ExecuteUpdateAsync(p => p.SetProperty(x => x.Seats, 50), Ct));
        var deleted = await InAsync(host, acme, db => db.Set<Plan>().ExecuteDeleteAsync(Ct));
        var tracked = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => InAsync(host, acme, async db =>
        {
            (await db.Set<Plan>().SingleAsync(p => p.Id == id, Ct)).Seats = 50;
            return 0;
        }));
        var removed = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => InAsync(host, acme, async db =>
        {
            db.Remove(await db.Set<Plan>().SingleAsync(p => p.Id == id, Ct));
            return 0;
        }));

        Assert.Equal((0, 0), (updated, deleted));
        Assert.Equal((ErrorKind.Conflict, LeveeErrors.Stale), (factory.Classify(tracked)?.Kind, factory.Classify(tracked)?.Code));
        Assert.Equal((ErrorKind.Conflict, LeveeErrors.Stale), (factory.Classify(removed)?.Kind, factory.Classify(removed)?.Code));
        Assert.Equal(5, await SeatsAsync(host, "acme"));
    }

    [Fact]
    public async Task A_partitions_writable_table_made_read_only_keeps_its_rows_and_one_with_a_policy_of_its_own_is_refused()
    {
        await postgres.ExecuteAsync($"""
            create table if not exists once_written (id uuid primary key, tenant text not null);
            {LeveeSchema.PartitionIsolation("once_written", "tenant")}
            insert into once_written values (gen_random_uuid(), 'acme');
            {LeveeSchema.PartitionReadOnly("once_written", "tenant")}
            """);
        using var host = await StartedAsync();

        var seen = await InAsync(host, new WorkScope(WorkScope.Partitioned("acme", "test"), ReadOnly: true), db => db.Database
            .SqlQueryRaw<long>("select count(*) as \"Value\" from once_written").SingleAsync(Ct));
        var changed = await InAsync(host, new WorkScope("acme", ReadOnly: false), db => db.Database.ExecuteSqlRawAsync("delete from once_written", Ct));
        var custom = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => postgres.ExecuteAsync($"""
            create table if not exists own_read (id uuid primary key, tenant text not null);
            alter table own_read enable row level security;
            create policy anyone on own_read for select using (true);
            {LeveeSchema.PartitionReadOnly("own_read", "tenant")}
            """));

        Assert.Equal((1, 0), (seen, changed));
        Assert.Contains("has policies of its own (anyone)", custom.MessageText, StringComparison.Ordinal);
        Assert.Equal("levee_partition_read,levee_partition_write",
            await postgres.TextAsync("select string_agg(polname::text, ',' order by polname) from pg_policy where polrelid = 'once_written'::regclass"));
    }

    [Fact]
    public async Task The_runtime_roles_grants_run_again_keep_it_reachable_and_the_Host_starts_over_it()
    {
        using var host = await StartedAsync();
        await postgres.ExecuteAsync(PostgresFixture.Grants);

        Assert.Equal(5, await SeatsAsync(host, "acme"));
        await using var scope = host.Services.CreateAsyncScope();
        Assert.Empty(await new IsolationAtStart<PlansDb>().ProblemsAsync(scope.ServiceProvider, Ct));
    }

    private sealed class PlansDb(DbContextOptions<PlansDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Plan>(e =>
        {
            e.ToTable("plans");
            e.Property(p => p.Id).HasColumnName("id");
            e.Property(p => p.Tenant).HasColumnName("tenant");
            e.Property(p => p.Seats).HasColumnName("seats");
        });
    }

    private sealed class Plan
    {
        public Guid Id { get; init; }

        public string Tenant { get; init; } = "";

        public int Seats { get; set; }
    }
}
