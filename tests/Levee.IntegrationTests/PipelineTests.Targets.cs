using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;
using Sample.Domain;

namespace Levee.IntegrationTests;

public sealed partial class PipelineTests
{
    [Fact]
    public async Task A_database_start_cant_reach_fails_the_hosts_start()
    {
        var nowhere = new NpgsqlConnectionStringBuilder(postgres.App) { Host = "127.0.0.1", Port = 1, Timeout = 2 }.ConnectionString;

        var refused = await Refusal<MapsNothingDb>(nowhere, oxbow: false);

        Assert.Contains("MapsNothingDb's database couldn't be checked as the Host started", refused, StringComparison.Ordinal);
        Assert.Contains("Fix: start the Host once its database is reachable and migrated", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_doesnt_start_on_what_another_host_in_the_process_passed()
    {
        // Oxbow's tables are left to the Host that registers Oxbow: the same model and database passed by one is the other's to check.
        Assert.Null(await RefusalOrNull<MapsNothingDb>(postgres.App));

        Assert.Contains("Oxbow's tables are installed but the app doesn't register Oxbow", await Refusal<MapsNothingDb>(postgres.App, oxbow: false),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Targets_whose_names_would_join_alike_are_checked_each_on_its_own()
    {
        // ("app", "x:a,public") and ("app:x", "a,public") join alike with ':' between them; the second bypasses row-level security.
        await postgres.ExecuteAsync("""create role "app:x" login password 'x' bypassrls; grant app to "app:x";""");
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddScoped<ChosenSchema>();
        builder.Services.AddDbContext<MapsNothingDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<ChosenSchema>().Name == "per_call_a"
            ? new NpgsqlConnectionStringBuilder(postgres.App) { SearchPath = "x:a,public" }.ConnectionString
            : new NpgsqlConnectionStringBuilder(postgres.App) { Username = "app:x", Password = "x", SearchPath = "a,public" }.ConnectionString));
        builder.Services.AddLeveePostgres<MapsNothingDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        await host.StartAsync(Ct);
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ChosenSchema>().Name = "colliding";
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>().BeginAsync(new WorkScope("acme", ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        });
        await host.StopAsync(Ct);

        Assert.Contains("app:x bypasses row-level security", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_target_chosen_per_call_is_checked_by_its_first_operation_after_the_host_started()
    {
        await postgres.ExecuteAsync("""
            create schema per_call_a; create schema per_call_b;
            grant usage on schema per_call_a, per_call_b to app;
            create table per_call_a.things (id uuid primary key, tenant text not null);
            grant select on per_call_a.things to app;
            """ + LeveeSchema.Isolation("per_call_a.things", "tenant"));
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddScoped<ChosenSchema>();
        builder.Services.AddDbContext<ThingsDb>((sp, o) => o.UseNpgsql(
            new NpgsqlConnectionStringBuilder(postgres.App) { SearchPath = sp.GetRequiredService<ChosenSchema>().Name }.ConnectionString));
        builder.Services.AddLeveePostgres<ThingsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        // Start reaches per_call_a, the connection's own; per_call_b only a call chooses, so its first operation checks it.
        await host.StartAsync(Ct);
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ChosenSchema>().Name = "per_call_b";
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>().BeginAsync(new WorkScope("acme", ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        });
        await host.StopAsync(Ct);

        Assert.Contains("things: doesn't exist yet", refused.Message, StringComparison.Ordinal);
    }

    private sealed class ChosenSchema
    {
        public string Name { get; set; } = "per_call_a";
    }

    [Fact]
    public async Task A_second_server_with_the_same_names_is_checked_on_its_own()
    {
        const string Table = "create table twin_things (id uuid primary key, tenant text not null);";
        await postgres.ExecuteAsync(Table + LeveeSchema.Isolation("twin_things", "tenant") + "grant select on twin_things to app;");
        using var tls = PostgresTls.Make();
        await using var twin = tls.Serve(new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine")).Build();
        await twin.StartAsync(Ct);
        await using (var owner = new NpgsqlConnection(tls.Verified(twin.GetConnectionString())))
        {
            await owner.OpenAsync(Ct);
            // The same database, role and search path as the fixture's; the table without its policy.
            await using var create = new NpgsqlCommand("create role app login password 'app' nosuperuser nobypassrls;" + LeveeSchema.Sql + Table
                + LeveeSchema.Grants("app"), owner);
            await create.ExecuteNonQueryAsync(Ct);
        }
        var twinApp = new NpgsqlConnectionStringBuilder(tls.Verified(twin.GetConnectionString())) { Username = "app", Password = "app" }.ConnectionString;

        Assert.Null(await RefusalOrNull<TwinDb>(postgres.App));
        Assert.Contains("twin_things: no forced row-level security", await Refusal<TwinDb>(twinApp), StringComparison.Ordinal);
    }

    private sealed class TwinDb(DbContextOptions<TwinDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToTable("twin_things");
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }

    private sealed class ThingsDb(DbContextOptions<ThingsDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToTable("things");
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }
}
