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
        await using var container = new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine").Build();
        await container.StartAsync(ct);
        async Task AsOwner(string sql)
        {
            await using var connection = new NpgsqlConnection(container.GetConnectionString());
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(ct);
        }
        await AsOwner("create role app login password 'app' nosuperuser nobypassrls nocreatedb nocreaterole; "
            + "create role jobs login password 'jobs' nosuperuser nobypassrls nocreatedb nocreaterole; revoke create on schema public from public;");
        await AsOwner(LeveeSchema.Create() + "\n" + LeveeJobsSchema.Create() + "\n" + SampleDbContext.Sql);
        // An upgrade runs again over what's there, then the grants: Levee's first, which reset the app's role, Oxbow's after.
        await AsOwner(LeveeSchema.Upgrade() + "\n" + LeveeJobsSchema.Upgrade());
        await AsOwner($"begin;\n{LeveeSchema.Grants("app")}\n{LeveeJobsSchema.Grants("app", "jobs")}\ncommit;");
        var (app, jobs) = (new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Username = "app", Password = "app" }.ConnectionString,
            new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Username = "jobs", Password = "jobs" }.ConnectionString);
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
        await using var owner = new NpgsqlConnection(container.GetConnectionString());
        await owner.OpenAsync(ct);
        await using var count = new NpgsqlCommand("select count(*) from oxbow_job", owner);
        Assert.Equal(1L, await count.ExecuteScalarAsync(ct));
    }

    [Theory]
    [InlineData("app", "app")]
    [InlineData("App", "jobs")]
    [InlineData("app", "jobs; drop table notes")]
    public void Grants_name_two_roles_as_Postgres_writes_them_unquoted(string app, string jobs) =>
        Assert.Throws<ArgumentException>(() => LeveeJobsSchema.Grants(app, jobs));
}
