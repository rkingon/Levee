using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A connection root's table proven isolated as Levee's own installers isolate one, read as the app's role: each installer's
/// policies pass, and a table that only looks like one of them (a predicate changed under Levee's name, a same-named function
/// earlier on the search path, row-level security not forced) doesn't.
/// </summary>
public sealed class InboundRootIsolationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(RootIsolation? Isolation, string Problem)> ProveAsync(string table, string sql, string? searchPath = null)
    {
        var name = $"root_isolation_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        await using (var owner = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString))
        {
            await owner.OpenAsync(Ct);
            await using var command = new NpgsqlCommand($"{OxbowSql.Sql}\n{sql}\n{PostgresFixture.Grants}", owner);
            await command.ExecuteNonQueryAsync(Ct);
        }
        await using var db = new ParentWorkDb(new DbContextOptionsBuilder<ParentWorkDb>().UseNpgsql(app).Options);
        await db.Database.OpenConnectionAsync(Ct);
        if (searchPath is not null)
        {
            await db.Database.ExecuteSqlAsync($"select set_config('search_path', {searchPath}, false)", Ct);
        }
        return await InboundRootIsolation.ProveAsync(db, $"\"{table}\"", Ct);
    }

    public static TheoryData<string, string, string?> Installed() => new()
    {
        { $"create table lines (id uuid primary key, tenant text not null);\n{LeveeSchema.Isolation("lines", "tenant")}", "Scope", "tenant" },
        { $"create table lines (id uuid primary key, \"TenantId\" uuid not null);\n{LeveeSchema.Isolation("lines", "TenantId", "uuid")}", "Scope", "TenantId" },
        { $"create table lines (id uuid primary key, tenant text not null);\n{LeveeSchema.PartitionIsolation("lines", "tenant")}", "Partition", "tenant" },
        { $"create table lines (id uuid primary key, org text not null);\n{LeveeSchema.ParentIsolation("lines", "org")}", "Parent", "org" },
        { $"create table lines (id uuid primary key);\n{LeveeSchema.Shared("lines")}", "Platform", null },
    };

    [Theory]
    [MemberData(nameof(Installed))]
    public async Task Each_of_Levees_isolations_is_proven_with_the_column_that_names_its_owner(string sql, string level, string? column)
    {
        var (isolation, problem) = await ProveAsync("lines", sql);

        Assert.True(isolation is not null, problem);
        Assert.Equal((level, column), (isolation.Level.ToString(), isolation.Column));
    }

    public static TheoryData<string, string?, string> LooksLikeOne() => new()
    {
        {
            $"create table lines (id uuid primary key);\n{LeveeSchema.Shared("lines")}\n"
            + "drop policy levee_shared_write on lines;\ncreate policy levee_shared_write on lines for all using (true) with check (true);",
            null, "aren't the ones ShareAcrossScopes writes"
        },
        {
            $"create table lines (id uuid primary key, tenant text not null);\n{LeveeSchema.Isolation("lines", "tenant")}\n"
            + "drop policy levee_scope on lines;\ncreate policy levee_scope on lines using (public.levee_platform() or tenant is not null) with check (public.levee_platform() or tenant is not null);",
            null, "isn't the one EnableScopeIsolation or EnableScopePartitionIsolation writes"
        },
        {
            // Prints as levee_platform() where evil is first on the search path, the same text as Levee's own.
            $"create schema evil;\ncreate function evil.levee_platform() returns boolean language sql stable as $$ select true $$;\n"
            + "grant usage on schema evil to public;\ncreate table lines (id uuid primary key);\n"
            + $"{LeveeSchema.Shared("lines")}\ndrop policy levee_shared_write on lines;\n"
            + "create policy levee_shared_write on lines for all using (evil.levee_platform()) with check (evil.levee_platform());",
            "evil, public", "aren't the ones ShareAcrossScopes writes"
        },
        {
            $"create table lines (id uuid primary key, tenant text not null);\n{LeveeSchema.Isolation("lines", "tenant")}\nalter table lines no force row level security;",
            null, "its row-level security isn't on and forced"
        },
        {
            $"create table lines (id uuid primary key, tenant text not null);\n{LeveeSchema.Isolation("lines", "tenant")}\ncreate policy mine on lines for select using (true);",
            null, "its policies (levee_scope, mine) aren't one of Levee's isolations"
        },
    };

    [Theory]
    [MemberData(nameof(LooksLikeOne))]
    public async Task A_table_that_only_looks_isolated_as_Levees_is_no_isolation_a_delivery_is_bound_to(string sql, string? searchPath, string refused)
    {
        var (isolation, problem) = await ProveAsync("lines", sql, searchPath);

        Assert.Null(isolation);
        Assert.Contains(refused, problem, StringComparison.Ordinal);
    }
}
