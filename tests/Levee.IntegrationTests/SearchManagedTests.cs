using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A managed database's shape: the schema's owner is no superuser, so row-level security binds it as it binds the app's role,
/// and an extension is the database's to have or an administrator's to provide.
/// </summary>
public sealed class SearchManagedTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IModel Model()
    {
        using var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options);
        return db.GetService<IDesignTimeModel>().Model;
    }

    private static string Tables()
    {
        using var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options);
        return $"""
            {SearchTests.Migration(null, db)}
            {LeveeSchema.Isolation("contacts", "Tenant")}
            {LeveeSchema.Isolation("contact_cards", "Tenant")}
            """;
    }

    /// <summary>A database of its own, its schema's owner a role that's no superuser: the owner's connection string and the app's.</summary>
    private async Task<(string Owner, string App, string Master, string Role)> ManagedAsync(bool owns = true, string encoding = "UTF8", string? locale = null)
    {
        var (name, role) = ($"search_{Guid.CreateVersion7():N}", $"owner_{Guid.CreateVersion7():N}"[..30]);
        await postgres.ExecuteAsync($"create role {role} login password 'owner' nosuperuser nobypassrls nocreaterole nocreatedb");
        var options = locale is null ? "" : $" template template0 encoding '{encoding}' locale '{locale}'";
        await postgres.ExecuteAsync(owns ? $"create database {name} owner {role}{options}" : $"create database {name}{options}");
        var master = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        if (!owns)
        {
            await PostgresFixture.ExecuteOnAsync(master, $"grant create, usage on schema public to {role}");
        }
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name, Username = role, Password = "owner" }.ConnectionString;
        await PostgresFixture.ExecuteOnAsync(owner, $"{LeveeSchema.Sql}\n{Tables()}\n{LeveeSchema.Grants("app")}");
        return (owner, new NpgsqlConnectionStringBuilder(postgres.App) { Database = name }.ConnectionString, master, role);
    }

    private static async Task<long> ScalarAsync(string connection, string sql)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, c);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<long> HitsAsync(string app, string scope, string text)
    {
        await using var c = new NpgsqlConnection(app);
        await c.OpenAsync(Ct);
        await using var tx = await c.BeginTransactionAsync(Ct);
        await using var set = new NpgsqlCommand($"select set_config('levee.scope', '{scope}', true)", c, tx);
        await set.ExecuteNonQueryAsync(Ct);
        await using var search = new NpgsqlCommand($"select count(*) from levee_search('contacts', '{text}', 1000)", c, tx);
        return (long)(await search.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>
    /// The owner sees no row of a forced table outside a scope, so a fill that read as it is would find nothing: the fill reads
    /// every scope's rows, and each is found in its own scope.
    /// </summary>
    [Fact]
    public async Task An_owner_that_isnt_a_superuser_makes_the_extension_and_fills_every_scopes_rows_it_cant_see_unasked()
    {
        var (owner, app, _, _) = await ManagedAsync();
        await PostgresFixture.ExecuteOnAsync(owner, """
            begin;
            select set_config('levee.platform', 'on', true);
            insert into contacts ("Id", "Tenant", "Name", "Active") values (gen_random_uuid(), 'acme', 'Hidden Ferreira', true), (gen_random_uuid(), 'globex', 'Hidden Ferreira', true);
            commit;
            """);
        Assert.Equal(0, await ScalarAsync(owner, "select count(*) from contacts"));

        await PostgresFixture.ExecuteOnAsync(owner, new Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL")
            .EnableDeclaredSearch(Model()).Operations.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation>().Single().Sql);
        await PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.Grants("app"));

        Assert.Equal(1, await ScalarAsync(owner, "select count(*) from pg_extension where extname = 'fuzzystrmatch'"));
        Assert.Equal(1, await HitsAsync(app, "acme", "ferreira"));
        Assert.Equal(1, await HitsAsync(app, "globex", "ferreira"));
        Assert.Equal(1, await HitsAsync(app, "acme", "ferriera"));
    }

    /// <summary>
    /// A managed host's owner of the app's tables, neither a superuser nor the database's owner, fills a table too large for its
    /// migration and analyzes what it filled, and the app's role can run none of what does it.
    /// </summary>
    [Fact]
    public async Task An_owner_that_neither_is_a_superuser_nor_owns_the_database_analyzes_what_its_fill_filled()
    {
        var (owner, app, master, _) = await ManagedAsync(owns: false);
        await PostgresFixture.ExecuteOnAsync(master, "create extension fuzzystrmatch");
        await PostgresFixture.ExecuteOnAsync(owner, """
            begin;
            select set_config('levee.platform', 'on', true);
            insert into contacts ("Id", "Tenant", "Name", "Email", "Active") select gen_random_uuid(), 't' || (g % 5), 'Managed Person' || g, 'm' || g || '@example.com', true from generate_series(1, 12000) g;
            commit;
            """);
        await PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.DeclaredSearch(Model()) + LeveeSchema.Grants("app"));

        await PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.FillSearch());

        Assert.Equal(1, await ScalarAsync(owner, "select count(*) from levee_search_index where relation = 'contacts'::regclass and state = 'ready'"));
        Assert.Equal("", await SearchAnalyzeTests.UnanalyzedAsync(owner, "contacts"));
        Assert.Equal(0, await ScalarAsync(app, "select count(*) from pg_proc where proname in ('levee_search_analyze', 'levee_search_stale') and has_function_privilege(oid, 'execute')"));
        Assert.Equal(1, await HitsAsync(app, "t1", "person11996"));
    }

    [Fact]
    public async Task An_extension_an_administrator_provided_in_another_schema_is_taken_where_it_is()
    {
        var (owner, app, master, role) = await ManagedAsync(owns: false);
        await PostgresFixture.ExecuteOnAsync(master, $"""
            create schema provided;
            create extension fuzzystrmatch schema provided;
            grant usage on schema provided to {role};
            """);

        await PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.DeclaredSearch(Model()) + LeveeSchema.Grants("app"));
        await PostgresFixture.ExecuteOnAsync(owner, """
            begin;
            select set_config('levee.platform', 'on', true);
            insert into contacts ("Id", "Tenant", "Name", "Active") values (gen_random_uuid(), 'acme', 'Provided Lindqvist', true);
            commit;
            """);

        Assert.Equal(1, await ScalarAsync(master, "select count(*) from pg_proc where proname = 'levee_search_near' and prosrc like '%provided.levenshtein_less_equal%'"));
        Assert.Equal(1, await HitsAsync(app, "acme", "lindqvsit"));
    }

    [Fact]
    public async Task An_extension_the_owner_can_neither_make_nor_reach_is_named_with_its_fix()
    {
        var (owner, _, master, role) = await ManagedAsync(owns: false);

        var unmade = await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.DeclaredSearch(Model())));
        Assert.Contains("fuzzystrmatch", unmade.MessageText, StringComparison.Ordinal);
        Assert.StartsWith("Fix:", unmade.Hint, StringComparison.Ordinal);

        await PostgresFixture.ExecuteOnAsync(master, "create schema hidden; create extension fuzzystrmatch schema hidden;");
        var unreached = await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.DeclaredSearch(Model())));
        Assert.Contains("hidden", unreached.MessageText, StringComparison.Ordinal);
        Assert.Contains($"grant usage on schema hidden", unreached.Hint, StringComparison.Ordinal);
        Assert.Contains(role, unreached.Hint, StringComparison.Ordinal);
    }

    private static Task AddAsync(string owner, string values) => PostgresFixture.ExecuteOnAsync(owner, $"""
        begin;
        select set_config('levee.platform', 'on', true);
        insert into contacts ("Id", "Tenant", "Name", "Active", "Phone") values {values};
        commit;
        """);

    /// <summary>
    /// In a database whose locale is C, which knows no letter or digit past ASCII, a search classifies, folds and forgives as in
    /// any other: Cyrillic and Greek are letters with their case, and a digit of any script is a digit, never forgiven.
    /// </summary>
    [Fact]
    public async Task A_database_whose_locale_is_c_is_searched_by_unicodes_letters_digits_and_case()
    {
        var (owner, app, _, _) = await ManagedAsync(locale: "C");
        await PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.DeclaredSearch(Model()) + LeveeSchema.Grants("app"));
        await AddAsync(owner, """
            (gen_random_uuid(), 'acme', 'Иван Петров', true, null), (gen_random_uuid(), 'acme', 'Σοφία Δήμου', true, null),
            (gen_random_uuid(), 'acme', 'Arabic ١٢٣٤', true, '٤١٥ ٥٥٥ ٠١٢٣'), (gen_random_uuid(), 'acme', 'ΟΣΚΑΡΣ', true, null)
            """);

        Assert.Equal(1, await HitsAsync(app, "acme", "ИВАН"));
        Assert.Equal(1, await HitsAsync(app, "acme", "иавн петров"));
        Assert.Equal(1, await HitsAsync(app, "acme", "ΣΟΦΙΑ"));
        // A sigma typed last is the sigma inside the word stored, which ICU would otherwise lower as a final one.
        Assert.Equal(1, await HitsAsync(app, "acme", "ΟΣ"));
        Assert.Equal(1, await HitsAsync(app, "acme", "١٢٣٤"));
        Assert.Equal(0, await HitsAsync(app, "acme", "١٢٣٥"));
        Assert.Equal(1, await HitsAsync(app, "acme", "٥٥٥ ٠١٢٣"));
    }

    [Fact]
    public async Task A_server_without_icus_root_collation_is_refused_with_its_fix()
    {
        var (owner, _, master, _) = await ManagedAsync();
        await PostgresFixture.ExecuteOnAsync(master, """drop collation pg_catalog."und-x-icu";""");

        var refused = await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.DeclaredSearch(Model())));

        Assert.Contains("und-x-icu", refused.MessageText, StringComparison.Ordinal);
        Assert.StartsWith("Fix:", refused.Hint, StringComparison.Ordinal);
    }

    /// <summary>
    /// A generation folded under another version of ICU (the server upgraded under it) is replaced by a new one the next upgrade
    /// fills; run again, the upgrade changes nothing.
    /// </summary>
    [Fact]
    public async Task An_upgrade_fills_again_a_search_folded_under_another_version_of_icu_and_then_changes_nothing()
    {
        var (owner, app, _, _) = await ManagedAsync();
        await PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.DeclaredSearch(Model()) + LeveeSchema.Grants("app"));
        await AddAsync(owner, "(gen_random_uuid(), 'acme', 'Refolded Okonkwo', true, null)");
        var before = await ScalarAsync(owner, "select id from levee_search_index where relation = 'contacts'::regclass");
        await PostgresFixture.ExecuteOnAsync(owner, "update levee_search_index set folding = '0.0' where relation = 'contacts'::regclass");

        await PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.Upgrade());
        var after = await ScalarAsync(owner, "select id from levee_search_index where relation = 'contacts'::regclass and state = 'ready'");
        await PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.Upgrade());

        Assert.NotEqual(before, after);
        Assert.Equal(1, await ScalarAsync(owner, "select count(*) from levee_search_index where relation = 'contacts'::regclass"));
        Assert.Equal(after, await ScalarAsync(owner, "select id from levee_search_index where relation = 'contacts'::regclass"));
        Assert.Equal(1, await HitsAsync(app, "acme", "okonkow"));
    }

    /// <summary>
    /// Levee's text reaches every database, its search's included where none is declared: a LATIN1 one takes the schema and
    /// its upgrade, twice, and refuses a search declared in it with its fix rather than with a character it can't hold.
    /// </summary>
    [Fact]
    public async Task A_latin1_database_takes_levees_schema_and_upgrade_and_refuses_a_search_with_its_fix()
    {
        var (owner, _, _, _) = await ManagedAsync(encoding: "LATIN1", locale: "C");

        await PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.Upgrade() + LeveeSchema.Upgrade());
        var refused = await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.ExecuteOnAsync(owner, LeveeSchema.DeclaredSearch(Model())));

        Assert.Contains("UTF8", refused.MessageText, StringComparison.Ordinal);
        Assert.StartsWith("Fix:", refused.Hint, StringComparison.Ordinal);
    }
}
