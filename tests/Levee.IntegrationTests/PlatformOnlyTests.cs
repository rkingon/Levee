using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.IntegrationTests;

/// <summary><c>EnablePlatformOnly</c>: a table no tenant reaches, read and written by platform operations alone, as the runtime role.</summary>
public sealed class PlatformOnlyTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<IHost> StartedAsync()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'staff_secrets'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table staff_secrets (id uuid primary key, tenant text not null, secret text not null);
                {LeveeSchema.PlatformOnly("staff_secrets")}
                insert into staff_secrets values ('00000000-0000-0000-0000-0000000000a1', 'acme', 'kept');
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<StaffSecretsDb>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<StaffSecretsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        // Its first operation runs the isolation check, which takes the table as one of Levee's: forced, with its policy, and granted.
        return builder.Build();
    }

    private static async Task<T> InAsync<T>(IHost host, WorkScope scope, Func<StaffSecretsDb, Task<T>> work)
    {
        await using var services = host.Services.CreateAsyncScope();
        var factory = services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
        await using var unit = await factory.BeginAsync(scope, new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        var answer = await work(services.ServiceProvider.GetRequiredService<StaffSecretsDb>());
        await unit.CommitAsync(Ct);
        return answer;
    }

    [Fact]
    public async Task A_tenants_operation_reads_no_row_and_writes_none()
    {
        using var host = await StartedAsync();

        var seen = await InAsync(host, new WorkScope("acme", ReadOnly: true), db => db.Database
            .SqlQueryRaw<long>("select count(*) as \"Value\" from staff_secrets").SingleAsync(Ct));
        var written = await Assert.ThrowsAnyAsync<Exception>(() => InAsync(host, new WorkScope("acme", ReadOnly: false), db => db.Database
            .ExecuteSqlRawAsync("insert into staff_secrets values (gen_random_uuid(), 'acme', 'mine')", Ct)));
        var changed = await InAsync(host, new WorkScope("acme", ReadOnly: false), db => db.Database
            .ExecuteSqlRawAsync("update staff_secrets set secret = 'mine'", Ct));

        Assert.Equal(0, seen);
        Assert.Equal(LeveeErrors.ScopeViolation, host.Services.GetRequiredService<IUnitOfWorkFactory>().Classify(written)?.Code);
        Assert.Equal(0, changed);
        Assert.Equal("kept", await postgres.TextAsync("select secret from staff_secrets where id = '00000000-0000-0000-0000-0000000000a1'"));
    }

    [Fact]
    public async Task A_platform_operation_reads_and_writes_it()
    {
        using var host = await StartedAsync();
        var id = Guid.CreateVersion7();

        var added = await InAsync(host, new WorkScope(null, ReadOnly: false), db => db.Database
            .ExecuteSqlAsync($"insert into staff_secrets values ({id}, 'acme', 'platform')", Ct));
        var seen = await InAsync(host, new WorkScope(null, ReadOnly: true), db => db.Database
            .SqlQueryRaw<long>("select count(*) as \"Value\" from staff_secrets").SingleAsync(Ct));

        Assert.Equal(1, added);
        Assert.True(seen >= 2);
    }

    [Fact]
    public async Task A_shared_table_made_the_platforms_alone_is_read_by_no_tenant_and_one_with_a_policy_of_its_own_is_refused()
    {
        await postgres.ExecuteAsync($"""
            create table if not exists once_shared (id uuid primary key, label text not null);
            {LeveeSchema.Shared("once_shared")}
            insert into once_shared values (gen_random_uuid(), 'kept');
            {LeveeSchema.PlatformOnly("once_shared")}
            """);
        using var host = await StartedAsync();

        var seen = await InAsync(host, new WorkScope("acme", ReadOnly: true), db => db.Database
            .SqlQueryRaw<long>("select count(*) as \"Value\" from once_shared").SingleAsync(Ct));
        var custom = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => postgres.ExecuteAsync($"""
            create table if not exists own_policy (id uuid primary key);
            alter table own_policy enable row level security;
            create policy anyone on own_policy using (true);
            {LeveeSchema.PlatformOnly("own_policy")}
            """));

        Assert.Equal(0, seen);
        Assert.Contains("has policies of its own (anyone)", custom.MessageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_table_made_the_platforms_alone_moves_every_kept_read_on()
    {
        await postgres.ExecuteAsync($"""
            create table if not exists once_read (id uuid primary key, tenant text not null);
            {LeveeSchema.PartitionReadOnly("once_read", "tenant")}
            """);
        const string Generation = "select coalesce(sum(writes), 0)::int8 from levee_read_generation where partition = ''";
        var before = await postgres.CountAsync(Generation);

        await postgres.ExecuteAsync(LeveeSchema.PlatformOnly("once_read"));

        Assert.True(await postgres.CountAsync(Generation) > before);
    }

    private sealed class StaffSecretsDb(DbContextOptions<StaffSecretsDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<StaffSecret>(e =>
        {
            e.ToTable("staff_secrets");
            e.Property(s => s.Id).HasColumnName("id");
            e.Property(s => s.Tenant).HasColumnName("tenant");
            e.Property(s => s.Secret).HasColumnName("secret");
        });
    }

    private sealed record StaffSecret(Guid Id, string Tenant, string Secret);
}
