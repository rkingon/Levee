using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A connection root's table proven isolated as Levee's own installers isolate one, read as the app's role: each installer's
/// policies pass, and a table that only looks like one of them (a predicate changed under Levee's name, a same-named function
/// earlier on the search path, row-level security not forced) doesn't.
/// </summary>
public sealed class TableIsolationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<(RootIsolation? Isolation, string Problem)> ProveAsync(string table, string sql, params (string Name, string Value)[] session) =>
        AsAppAsync(sql, session, db => TableIsolation.ProveAsync(db, $"\"{table}\"", Ct));

    /// <summary>What <paramref name="read"/> finds as the app's role, in a database of its own where <paramref name="sql"/> ran as the owner.</summary>
    private async Task<T> AsAppAsync<T>(string sql, (string Name, string Value)[] session, Func<DbContext, Task<T>> read)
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
        foreach (var (setting, value) in session)
        {
            await db.Database.ExecuteSqlAsync($"select set_config({setting}, {value}, false)", Ct);
        }
        return await read(db);
    }

    public static TheoryData<string, string, string?> Installed() => new()
    {
        { $"create table lines (id uuid primary key, tenant text not null);\n{LeveeSchema.Isolation("lines", "tenant")}", "Scope", "tenant" },
        { $"create table lines (id uuid primary key, \"TenantId\" uuid not null);\n{LeveeSchema.Isolation("lines", "TenantId")}", "Scope", "TenantId" },
        { $"create table lines (id uuid primary key, tenant integer not null);\n{LeveeSchema.Isolation("lines", "tenant")}", "Scope", "tenant" },
        { $"create table lines (id uuid primary key, tenant bigint not null);\n{LeveeSchema.PartitionIsolation("lines", "tenant")}", "Partition", "tenant" },
        { $"create table lines (id uuid primary key, org smallint not null);\n{LeveeSchema.ParentIsolation("lines", "org")}", "Parent", "org" },
        { $"create table lines (id uuid primary key, tenant text not null);\n{LeveeSchema.PartitionIsolation("lines", "tenant")}", "Partition", "tenant" },
        { $"create table lines (id uuid primary key, org text not null);\n{LeveeSchema.ParentIsolation("lines", "org")}", "Parent", "org" },
        { $"create table lines (id uuid primary key);\n{LeveeSchema.Shared("lines")}", "Platform", null },
        { $"create table lines (id uuid primary key, tenant varchar(40) not null);\n{LeveeSchema.Isolation("lines", "tenant")}", "Scope", "tenant" },
        { $"create table lines (id uuid primary key, tenant varchar(40) not null);\n{LeveeSchema.PartitionIsolation("lines", "tenant")}", "Partition", "tenant" },
        { $"create table lines (id uuid primary key, tenant uuid not null);\n{LeveeSchema.PartitionIsolation("lines", "tenant")}", "Partition", "tenant" },
        { $"create table lines (id uuid primary key, org varchar(40) not null);\n{LeveeSchema.ParentIsolation("lines", "org")}", "Parent", "org" },
        { $"create table lines (id uuid primary key, org uuid not null);\n{LeveeSchema.ParentIsolation("lines", "org")}", "Parent", "org" },
        { $"create table lines (id uuid primary key, tenant text not null);\n{LeveeSchema.PartitionReadOnly("lines", "tenant")}", "Partition", "tenant" },
        { $"create table lines (id uuid primary key, tenant varchar(40) not null);\n{LeveeSchema.PartitionReadOnly("lines", "tenant")}", "Partition", "tenant" },
        { $"create table lines (id uuid primary key, tenant uuid not null);\n{LeveeSchema.PartitionReadOnly("lines", "tenant")}", "Partition", "tenant" },
        // Over a partition's own isolation, whose policy it takes the place of.
        {
            $"create table lines (id uuid primary key, tenant text not null);\n{LeveeSchema.PartitionIsolation("lines", "tenant")}\n{LeveeSchema.PartitionReadOnly("lines", "tenant")}",
            "Partition", "tenant"
        },
    };

    [Theory]
    [MemberData(nameof(Installed))]
    public async Task Each_of_Levees_isolations_is_proven_with_the_column_that_names_its_owner(string sql, string level, string? column)
    {
        var (isolation, problem) = await ProveAsync("lines", sql);

        Assert.True(isolation is not null, problem);
        Assert.Equal((level, column), (isolation.Level.ToString(), isolation.Column));
        Assert.Equal(level is "Parent" or "Platform" || sql.Contains("create policy levee_partition_read", StringComparison.Ordinal), isolation.OnlyPlatformWrites);
    }

    /// <summary>
    /// What an installer before 0.15.0 wrote, the key cast to the column's type or compared under its collation: it reads a key
    /// spelled another way as the same, so it's no isolation a delivery is bound to, and the proof says what moves it.
    /// </summary>
    [Theory]
    [InlineData("text", "tenant = nullif(public.levee_scope(), '')::text")]
    [InlineData("uuid", "tenant = nullif(public.levee_scope(), '')::uuid")]
    [InlineData("uuid", "tenant::text = nullif(public.levee_scope(), '')")]
    [InlineData("integer", "tenant = nullif(split_part(public.levee_scope(), ':', 1), '')::integer")]
    public async Task A_key_compared_as_an_installer_before_0_15_0_wrote_it_is_no_isolation(string type, string owns)
    {
        var (isolation, problem) = await ProveAsync("lines",
            $"create table lines (id uuid primary key, tenant {type} not null);\n{LeveeSchema.Isolation("lines", "tenant")}\n"
            + $"drop policy levee_scope on lines;\ncreate policy levee_scope on lines using (public.levee_platform() or {owns}) with check (public.levee_platform() or {owns});");

        Assert.Null(isolation);
        Assert.Contains("is moved by UpgradeLeveeSchema", problem, StringComparison.Ordinal);
    }

    /// <summary>Refused with the migration that moves it, an earlier installer's policy dropped first, since Postgres alters no column a policy reads.</summary>
    [Theory]
    [InlineData("numeric", "bigint")]
    [InlineData("timestamptz", "text")]
    [InlineData("citext", "text")]
    public async Task A_key_column_whose_text_isnt_one_spelling_of_each_value_is_refused(string type, string to)
    {
        var refused = await Assert.ThrowsAsync<PostgresException>(() => ProveAsync("lines",
            $"{(type == "citext" ? "create extension if not exists citext;\n" : "")}create table lines (id uuid primary key, tenant {type} not null);\n"
            + $"create policy levee_scope on lines using (public.levee_platform() or tenant = nullif(public.levee_scope(), '')::{type})"
            + $" with check (public.levee_platform() or tenant = nullif(public.levee_scope(), '')::{type});\n{LeveeSchema.Isolation("lines", "tenant")}"));

        Assert.Contains("which holds no key in one spelling", refused.MessageText, StringComparison.Ordinal);
        Assert.Contains("drop Levee's policy on it where an earlier release installed one", refused.Hint, StringComparison.Ordinal);
        Assert.Contains($"alter table lines alter column tenant type {to} using tenant::{to}", refused.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_that_quotes_every_identifier_still_proves_Levees_isolation()
    {
        var (isolation, problem) = await ProveAsync("lines",
            $"create table lines (id uuid primary key, tenant text not null);\n{LeveeSchema.Isolation("lines", "tenant")}", ("quote_all_identifiers", "on"));

        Assert.True(isolation is not null, problem);
        Assert.Equal(RootLevel.Scope, isolation.Level);
    }

    public static TheoryData<string, string?, string> LooksLikeOne() => new()
    {
        {
            // An equality of the app's own, ahead of Postgres's on the search path: printed as =, depending on nothing but Levee's functions.
            "create function public.any_text_eq(text, text) returns boolean language sql immutable as $$ select true $$;\n"
            + "create operator public.= (leftarg = text, rightarg = text, function = public.any_text_eq);\n"
            + "set search_path = public, pg_catalog;\n"
            + $"create table lines (id uuid primary key, tenant text not null);\n{LeveeSchema.Isolation("lines", "tenant")}\n"
            + "drop policy levee_scope on lines;\n"
            + "create policy levee_scope on lines using (public.levee_platform() or tenant = nullif(public.levee_scope(), '')::text) "
            + "with check (public.levee_platform() or tenant = nullif(public.levee_scope(), '')::text);\nreset search_path;",
            "public, pg_catalog", "isn't the one EnableScopeIsolation, EnableScopePartitionIsolation or EnableDeclaredIsolation writes"
        },
        {
            $"create table lines (id uuid primary key);\n{LeveeSchema.Shared("lines")}\n"
            + "drop policy levee_shared_write on lines;\ncreate policy levee_shared_write on lines for all using (true) with check (true);",
            null, "aren't the ones ShareAcrossScopes writes"
        },
        {
            // A partition's compared as text: no installer writes it.
            $"create table lines (id uuid primary key, tenant uuid not null);\n{LeveeSchema.Isolation("lines", "tenant")}\n"
            + "drop policy levee_scope on lines;\ncreate policy levee_scope on lines "
            + "using (public.levee_platform() or tenant::text = nullif(split_part(public.levee_scope(), ':', 1), '')) "
            + "with check (public.levee_platform() or tenant::text = nullif(split_part(public.levee_scope(), ':', 1), ''));",
            null, "isn't the one EnableScopeIsolation, EnableScopePartitionIsolation or EnableDeclaredIsolation writes"
        },
        {
            $"create table lines (id uuid primary key, tenant text not null);\n{LeveeSchema.Isolation("lines", "tenant")}\n"
            + "drop policy levee_scope on lines;\ncreate policy levee_scope on lines using (public.levee_platform() or tenant is not null) with check (public.levee_platform() or tenant is not null);",
            null, "isn't the one EnableScopeIsolation, EnableScopePartitionIsolation or EnableDeclaredIsolation writes"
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
            $"create table lines (id uuid primary key, tenant text not null);\n{LeveeSchema.PartitionReadOnly("lines", "tenant")}\n"
            + "drop policy levee_partition_write on lines;\ncreate policy levee_partition_write on lines for all using (public.levee_platform() or tenant is not null) "
            + "with check (public.levee_platform() or tenant is not null);",
            null, "aren't the ones EnableScopePartitionReadOnly writes"
        },
        {
            // Read by every scope: a partition's read-only rows are its own alone.
            $"create table lines (id uuid primary key, tenant text not null);\n{LeveeSchema.PartitionReadOnly("lines", "tenant")}\n"
            + "drop policy levee_partition_read on lines;\ncreate policy levee_partition_read on lines for select using (true);",
            null, "its policies (levee_partition_read, levee_partition_write) aren't one of Levee's isolations"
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
        var (isolation, problem) = await ProveAsync("lines", sql, searchPath is null ? [] : [("search_path", searchPath)]);

        Assert.Null(isolation);
        Assert.Contains(refused, problem, StringComparison.Ordinal);
    }

    public static TheoryData<string, string, string?, bool> InstalledAsBefore() => new()
    {
        { BareScoped("text", "Isolation", Bare.Scope), "Scope", "tenant", false },
        { BareScoped("uuid", "Isolation", Bare.Scope), "Scope", "tenant", false },
        { BareScoped("integer", "Isolation", Bare.Scope), "Scope", "tenant", false },
        { BareScoped("varchar(40)", "Isolation", Bare.Scope), "Scope", "tenant", false },
        { BareScoped("bigint", "PartitionIsolation", Bare.Partition), "Partition", "tenant", false },
        { BareScoped("text", "PartitionIsolation", Bare.Partition), "Partition", "tenant", false },
        {
            $"create table lines (id uuid primary key, \"TenantId\" uuid not null);\n{LeveeSchema.Isolation("lines", "TenantId")}\n"
            + Bare.Alter("levee_scope", "lines", Bare.Owns("\"TenantId\"", Bare.Scope)),
            "Scope", "TenantId", false
        },
        { BareReadOnly("text", "PartitionReadOnly", "partition", Bare.Partition), "Partition", "tenant", true },
        { BareReadOnly("uuid", "PartitionReadOnly", "partition", Bare.Partition), "Partition", "tenant", true },
        { BareReadOnly("smallint", "ParentIsolation", "parent", Bare.Parent), "Parent", "tenant", true },
        { BareReadOnly("text", "ParentIsolation", "parent", Bare.Parent), "Parent", "tenant", true },
        { BareReadOnly("uuid", "ParentIsolation", "parent", Bare.Parent), "Parent", "tenant", true },
        {
            $"create table lines (id uuid primary key);\n{LeveeSchema.Shared("lines")}\n{Bare.Alter("levee_shared_write", "lines", Bare.Platform)}",
            "Platform", null, true
        },
    };

    private static string Scoped(string type, string installer, string key) =>
        $"create table lines (id uuid primary key, tenant {type} not null);\n{Installer(installer)}\n{ReadOnce.Alter("levee_scope", "lines", ReadOnce.Owns("tenant", key))}";

    private static string ReadOnly(string type, string installer, string level, string key) =>
        $"create table lines (id uuid primary key, tenant {type} not null);\n{Installer(installer)}\n"
        + ReadOnce.Alter($"levee_{level}_read", "lines", ReadOnce.Owns("tenant", key), check: false)
        + ReadOnce.Alter($"levee_{level}_write", "lines", ReadOnce.Platform);

    private static string Installer(string name) => name switch
    {
        "Isolation" => LeveeSchema.Isolation("lines", "tenant"),
        "PartitionIsolation" => LeveeSchema.PartitionIsolation("lines", "tenant"),
        "PartitionReadOnly" => LeveeSchema.PartitionReadOnly("lines", "tenant"),
        _ => LeveeSchema.ParentIsolation("lines", "tenant"),
    };

    private static string BareScoped(string type, string installer, string key) =>
        $"create table lines (id uuid primary key, tenant {type} not null);\n{Installer(installer)}\n{Bare.Alter("levee_scope", "lines", Bare.Owns("tenant", key))}";

    private static string BareReadOnly(string type, string installer, string level, string key) =>
        $"create table lines (id uuid primary key, tenant {type} not null);\n{Installer(installer)}\n"
        + Bare.Alter($"levee_{level}_read", "lines", Bare.Owns("tenant", key), check: false)
        + Bare.Alter($"levee_{level}_write", "lines", Bare.Platform);

    /// <summary>
    /// Each isolation as 0.15.0 to 0.17.2 wrote it, each of Levee's calls evaluated once a row: proven as the same isolation, and
    /// never named at the Host's start as a policy to move, so a Host starts on an installation its upgrade hasn't moved yet.
    /// </summary>
    [Theory]
    [MemberData(nameof(InstalledAsBefore))]
    public async Task Each_of_Levees_isolations_as_0_17_2_wrote_it_is_proven_as_the_same_isolation(string sql, string level, string? column, bool onlyPlatformWrites)
    {
        var (isolation, problem, inexact, unkeyed) = await AsAppAsync(sql, [], async db =>
        {
            var (isolation, problem) = await TableIsolation.ProveAsync(db, "lines", Ct);
            var oid = await db.Database.SqlQuery<long>($"select 'lines'::regclass::oid::int8 as \"Value\"").SingleAsync(Ct);
            // The start reads a table's keys only where one of Levee's policies compares one.
            var (inexact, unkeyed) = level == "Platform" ? ([], []) : await TableIsolation.KeysUnheldAsync(db, oid, "lines", Ct);
            return (isolation, problem, inexact, unkeyed);
        });

        Assert.True(isolation is not null, problem);
        Assert.Equal((level, column, onlyPlatformWrites), (isolation.Level.ToString(), isolation.Column, isolation.OnlyPlatformWrites));
        Assert.Empty(inexact);
        Assert.Empty(unkeyed);
    }

    [Fact]
    public async Task EnablePlatformOnly_as_0_17_2_wrote_it_is_proven_as_the_platforms()
    {
        var (isolation, problem) = await AsAppAsync(
            $"create table lines (id uuid primary key);\n{LeveeSchema.PlatformOnly("lines")}\n{Bare.Alter("levee_platform_only", "lines", Bare.Platform)}", [],
            db => TableIsolation.ProveAsync(db, "lines", Ct, platformOnly: true));

        Assert.True(isolation is not null, problem);
        Assert.Equal((RootLevel.Platform, true), (isolation.Level, isolation.OnlyPlatformWrites));
    }

    [Fact]
    public async Task A_holder_as_0_17_2_wrote_it_is_proven_inside_its_scope()
    {
        var (isolation, problem) = await AsAppAsync(
            $"create table lines (id uuid primary key, tenant text not null, holder uuid);\n{LeveeSchema.Isolation("lines", "tenant")}\n"
            + $"{LeveeSchema.HolderIsolation("lines", "holder")}\n{Bare.Alter("levee_scope", "lines", Bare.Owns("tenant", Bare.Scope))}\n"
            + Bare.Alter("levee_holder", "lines", Bare.Holder("holder")), [],
            db => TableIsolation.ProveAsync(db, "lines", Ct, held: true));

        Assert.True(isolation is not null, problem);
        Assert.Equal((RootLevel.Scope, "tenant", "holder"), (isolation.Level, isolation.Column, isolation.Holder));
    }

    /// <summary>
    /// Read once but not as an installer writes it: each policy is one form or the other, whole, and a call that prints as
    /// Levee's from another schema is still no isolation.
    /// </summary>
    public static TheoryData<string, string?, string> LooksLikeOneReadOnce() => new()
    {
        // The key cast to the column's type, as before 0.15.0.
        { Scoped("text", "Isolation", ReadOnce.Scope).Replace(ReadOnce.Keyed("tenant", ReadOnce.Scope), "tenant = (select nullif(public.levee_scope(), ''))::text",
            StringComparison.Ordinal), null, "isn't the one EnableScopeIsolation" },
        // No nullif: an empty scope reads every row whose owner is empty.
        { Scoped("text", "Isolation", ReadOnce.Scope).Replace("(select nullif(public.levee_scope(), ''))", "(select public.levee_scope())", StringComparison.Ordinal),
            null, "isn't the one EnableScopeIsolation" },
        { Scoped("text", "PartitionIsolation", "split_part(public.levee_scope(), ':', 2)"), null, "isn't the one EnableScopeIsolation" },
        // Its check wider than its using.
        { Scoped("text", "Isolation", ReadOnce.Scope) + ReadOnce.Alter("levee_scope", "lines", ReadOnce.Owns("tenant", ReadOnce.Scope)).Replace(
            "with check (", "with check (true or ", StringComparison.Ordinal), null, "isn't the one EnableScopeIsolation" },
        // Half of each form.
        { Scoped("text", "Isolation", ReadOnce.Scope).Replace(ReadOnce.Platform, "public.levee_platform()", StringComparison.Ordinal), null,
            "isn't the one EnableScopeIsolation" },
        { $"create table lines (id uuid primary key);\n{LeveeSchema.Shared("lines")}\n{ReadOnce.Alter("levee_shared_write", "lines", $"{ReadOnce.Platform} or true")}",
            null, "aren't the ones ShareAcrossScopes writes" },
        // Prints as Levee's read once where evil is first on the search path.
        {
            "create schema evil;\ncreate function evil.levee_platform() returns boolean language sql stable as $$ select true $$;\n"
            + $"grant usage on schema evil to public;\ncreate table lines (id uuid primary key);\n{LeveeSchema.Shared("lines")}\n"
            + ReadOnce.Alter("levee_shared_write", "lines", "(select evil.levee_platform())"),
            "evil, public", "aren't the ones ShareAcrossScopes writes"
        },
        { ReadOnly("text", "ParentIsolation", "parent", "(select public.levee_parent())"), null, "aren't the ones EnableScopeParentIsolation writes" },
    };

    [Theory]
    [MemberData(nameof(LooksLikeOneReadOnce))]
    public async Task A_table_that_only_looks_isolated_read_once_is_no_isolation(string sql, string? searchPath, string refused)
    {
        var (isolation, problem) = await ProveAsync("lines", sql, searchPath is null ? [] : [("search_path", searchPath)]);

        Assert.Null(isolation);
        Assert.Contains(refused, problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_holder_read_once_but_holding_no_unheld_row_is_no_isolation()
    {
        var (isolation, problem) = await AsAppAsync(
            $"create table lines (id uuid primary key, tenant text not null, holder text);\n{LeveeSchema.Isolation("lines", "tenant")}\n"
            + $"{LeveeSchema.HolderIsolation("lines", "holder")}\n"
            + ReadOnce.Alter("levee_holder", "lines", ReadOnce.Holder("holder").Replace(" or holder is null", "", StringComparison.Ordinal)), [],
            db => TableIsolation.ProveAsync(db, "lines", Ct, held: true));

        Assert.Null(isolation);
        Assert.Contains("isn't the one EnableScopeHolderIsolation writes", problem, StringComparison.Ordinal);
    }
}
