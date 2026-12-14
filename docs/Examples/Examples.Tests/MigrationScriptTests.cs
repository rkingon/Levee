using Examples.Adapters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Examples.Tests;

/// <summary>
/// The app's migrations as <c>dotnet ef migrations script --idempotent</c> prints them, for a deploy that applies a script rather
/// than running them: each migration's SQL inside PL/pgSQL, guarded by the history, applied by the owner and applied again.
/// </summary>
public sealed class MigrationScriptTests
{
    private const string BeforeLeads = "20261213002025_SignOnDomains";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_idempotent_script_makes_a_fresh_database_and_changes_nothing_run_again()
    {
        await using var container = await StartedAsync();
        var owner = container.GetConnectionString();

        await RunAsync(owner, Script());
        await RunAsync(owner, Script());

        Assert.Equal(Migrations.Count, await ScalarAsync(owner, "select count(*)::int from \"__EFMigrationsHistory\""));
        Assert.Equal("api_key:examplesk_ registered_client:examples_ third_party_client:examplesc_",
            await ScalarAsync(owner, "select string_agg(kind || ':' || lead, ' ' order by kind) from levee_credential_lead"));
    }

    /// <summary>A database an earlier deploy's script made, with the app's rows in it: the migrations since apply over it, twice, keeping them.</summary>
    [Fact]
    public async Task The_idempotent_script_brings_a_populated_database_up_to_date_and_keeps_its_rows()
    {
        await using var container = await StartedAsync();
        var owner = container.GetConnectionString();
        await RunAsync(owner, Script(BeforeLeads));
        await RunAsync(owner, """
            begin;
            select set_config('levee.scope', 'acme:live', true), set_config('levee.subject', 'ada', true);
            insert into notes ("Id", "Tenant", "Text", "CreatedAt") values (gen_random_uuid(), 'acme:live', 'kept', now());
            select levee_audit_write(gen_random_uuid(), 'acme:live', 'ada', 'notes.create', '{}'::jsonb);
            commit;
            """);

        await RunAsync(owner, Script());
        await RunAsync(owner, Script());

        Assert.Equal(Migrations.Count, await ScalarAsync(owner, "select count(*)::int from \"__EFMigrationsHistory\""));
        Assert.Equal("kept", await ScalarAsync(owner, "select string_agg(\"Text\", ' ') from notes"));
        Assert.Equal(3, await ScalarAsync(owner, "select count(*)::int from levee_credential_lead"));
    }

    private static IReadOnlyCollection<string> Migrations
    {
        get
        {
            using var db = Design();
            return [.. db.Database.GetMigrations()];
        }
    }

    private static AppDbContext Design() => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost").Options);

    private static string Script(string? to = null)
    {
        using var db = Design();
        return db.GetService<IMigrator>().GenerateScript(toMigration: to, options: MigrationsSqlGenerationOptions.Idempotent);
    }

    private static async Task<Testcontainers.PostgreSql.PostgreSqlContainer> StartedAsync()
    {
        var container = new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine").Build();
        await container.StartAsync(Ct);
        return container;
    }

    private static async Task RunAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<object?> ScalarAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }
}
