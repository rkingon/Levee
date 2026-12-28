using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>A Tool's owner work through Levee's public API alone: Levee's schema and Oxbow's, then the two roles' grants.</summary>
public sealed class JobsSchemaTests
{
    [Fact]
    public async Task A_database_set_up_through_the_public_schemas_starts_a_Host_that_enqueues()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tls = PostgresTls.Make();
        await using var container = tls.Serve(new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine")).Build();
        await container.StartAsync(ct);
        async Task AsOwner(string sql)
        {
            await using var connection = new NpgsqlConnection(tls.Verified(container.GetConnectionString()));
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(ct);
        }
        await AsOwner("create role app login password 'app' nosuperuser nobypassrls nocreatedb nocreaterole; "
            + "create role jobs login password 'jobs' nosuperuser nobypassrls nocreatedb nocreaterole; revoke create on schema public from public;");
        await AsOwner(LeveeSchema.Create() + "\n" + LeveeJobsSchema.Create() + "\n" + SampleDbContext.Sql + PostgresFixture.SampleHeld);
        // An upgrade runs again over what's there, then the grants: Levee's first, which reset the app's role, Oxbow's after.
        await AsOwner(PostgresFixture.SchemaUpgrade + "\n" + LeveeJobsSchema.Upgrade());
        await AsOwner($"begin;\n{PostgresFixture.Modules}\n{LeveeSchema.Grants("app")}\n{LeveeJobsSchema.Grants("app", "jobs")}\ncommit;");
        var (app, jobs) = (new NpgsqlConnectionStringBuilder(tls.Verified(container.GetConnectionString())) { Username = "app", Password = "app" }.ConnectionString,
            new NpgsqlConnectionStringBuilder(tls.Verified(container.GetConnectionString())) { Username = "jobs", Password = "jobs" }.ConnectionString);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(app));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs)).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        using var host = builder.Build();

        await host.StartAsync(ct);
        var queued = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNoteLater("acme", "later"), new Member("ada@acme", "acme"), ct);
        await host.StopAsync(ct);

        Assert.True(queued.IsSuccess, queued.Error?.Message);
        await using var owner = new NpgsqlConnection(tls.Verified(container.GetConnectionString()));
        await owner.OpenAsync(ct);
        await using var count = new NpgsqlCommand("select count(*) from oxbow_job", owner);
        Assert.Equal(1L, await count.ExecuteScalarAsync(ct));
    }

    [Fact]
    public async Task Grants_refuse_a_role_that_isnt_a_login_of_its_own_before_granting_anything()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tls = PostgresTls.Make();
        await using var container = tls.Serve(new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine")).Build();
        await container.StartAsync(ct);
        await using var connection = new NpgsqlConnection(tls.Verified(container.GetConnectionString()));
        await connection.OpenAsync(ct);
        await using (var setup = new NpgsqlCommand("create role app login password 'app'; create role queue_group nologin;\n" + LeveeSchema.Create() + "\n" + LeveeJobsSchema.Create(), connection))
        {
            await setup.ExecuteNonQueryAsync(ct);
        }
        await using var grants = new NpgsqlCommand(LeveeJobsSchema.Grants("app", "queue_group"), connection);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => grants.ExecuteNonQueryAsync(ct));

        Assert.Equal("The jobs role queue_group isn't a login role here", refused.MessageText);
        await using var granted = new NpgsqlCommand("select count(*) from pg_policy where polname = 'levee_oxbow_worker'", connection);
        Assert.Equal(0L, await granted.ExecuteScalarAsync(ct));
    }

    [Theory]
    [InlineData("app", "public")]
    [InlineData("public", "jobs")]
    [InlineData("current_user", "jobs")]
    [InlineData("app", "session_user")]
    [InlineData("app", "pg_read_all_data")]
    [InlineData("app", "app")]
    [InlineData("App", "jobs")]
    [InlineData("app", "jobs; drop table notes")]
    public void Grants_name_two_roles_as_Postgres_writes_them_unquoted(string app, string jobs) =>
        Assert.Throws<ArgumentException>(() => LeveeJobsSchema.Grants(app, jobs));
}
