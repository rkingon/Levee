using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

public sealed partial class ReleaseUpgradeTests
{
    /// <summary>
    /// A 0.31.0 installation with rows already in a table, upgraded as a deploy upgrades it, then given the table's search by a
    /// migration: every row is found as the app's role, and the installation is what a fresh one given the same search is.
    /// </summary>
    [Fact]
    public async Task A_0_31_0_installation_with_rows_upgraded_and_given_a_search_finds_them_and_is_what_a_fresh_one_is()
    {
        string Tables()
        {
            using var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options);
            return $"""
                {SearchTests.Migration(null, db)}
                {LeveeSchema.Isolation("contacts", "Tenant")}
                {LeveeSchema.Isolation("contact_cards", "Tenant")}
                """;
        }
        IModel model;
        using (var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options))
        {
            model = db.GetService<IDesignTimeModel>().Model;
        }
        const string Rows = """
            begin;
            select set_config('levee.platform', 'on', true);
            insert into contacts ("Id", "Tenant", "Name", "Active") select gen_random_uuid(), 't' || (g % 3), 'Upgraded Person' || g, true from generate_series(1, 300) g;
            commit;
            """;
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.31.0");
        var upgraded = await InstalledAsync("search",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(upgraded, Tables() + PostgresFixture.Grants + Rows);
        await OwnerAsync(upgraded, PostgresFixture.SchemaUpgrade);
        await OwnerAsync(upgraded, OxbowSql.Create("public"));
        await OwnerAsync(upgraded, LeveeSchema.DeclaredSearch(model));
        await OwnerAsync(upgraded, LeveeSchema.FillSearch());
        await OwnerAsync(upgraded, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        var fresh = await InstalledAsync("searchfresh", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await OwnerAsync(fresh, Tables() + Rows + LeveeSchema.DeclaredSearch(model) + LeveeSchema.FillSearch() + PostgresFixture.Grants);

        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(upgraded).Database }.ConnectionString;
        await using (var connection = new NpgsqlConnection(app))
        {
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using (var scope = new NpgsqlCommand("select set_config('levee.scope', 't1', true)", connection, tx))
            {
                await scope.ExecuteNonQueryAsync(Ct);
            }
            await using var search = new NpgsqlCommand("select count(*) from levee_search('contacts', 'upgraded', 1000)", connection, tx);
            Assert.Equal(100L, await search.ExecuteScalarAsync(Ct));
        }
        // Generations are numbered as each database made them: the catalogs are compared with their numbers taken out.
        static IEnumerable<string> Unnumbered(IEnumerable<string> lines) =>
            lines.Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"levee_search_\d+_", "levee_search_N_"));
        var made = Unnumbered(await CatalogAsync(fresh)).ToHashSet(StringComparer.Ordinal);
        var brought = Unnumbered(await CatalogAsync(upgraded)).ToHashSet(StringComparer.Ordinal);
        Assert.Equal("", string.Join("\n", made.Except(brought)));
        Assert.Equal("", string.Join("\n", brought.Except(made)));
    }

    /// <summary>
    /// A database holding search as a 0.32.0 development build installed it (<c>Upgrades/0.32.0-dev/search.sql</c>: a search that took
    /// no strictness, granted to the app's role), its migration replayed by this release, or its schema upgraded: none of that
    /// build's functions is left, the app's role searches, asking a strictness or not, before the grants run again and after, and
    /// the installation is what a fresh one given the same search is. Run again, it changes nothing.
    /// </summary>
    [Theory]
    [InlineData("declared")]
    [InlineData("upgraded")]
    public async Task A_database_holding_an_earlier_0_32_0_build_of_search_replayed_or_upgraded_is_what_this_release_installs(string by)
    {
        string Tables()
        {
            using var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options);
            return $"""
                {SearchTests.Migration(null, db)}
                {LeveeSchema.Isolation("contacts", "Tenant")}
                {LeveeSchema.Isolation("contact_cards", "Tenant")}
                """;
        }
        IModel model;
        using (var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options))
        {
            model = db.GetService<IDesignTimeModel>().Model;
        }
        const string Rows = """
            begin;
            select set_config('levee.platform', 'on', true);
            insert into contacts ("Id", "Tenant", "Name", "Active") select gen_random_uuid(), 't' || (g % 3), 'Earlier Person' || g, true from generate_series(1, 300) g;
            commit;
            """;
        var earlier = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.32.0-dev", "search.sql"), Ct);
        var installed = await InstalledAsync("searchdev", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        // Its search installed once the grants had run, as a migration after the first deploy's: it grants its own search to the role.
        await OwnerAsync(installed, Tables() + PostgresFixture.Grants + earlier + Rows);
        const string Old = """
            select count(*) from pg_proc p where p.pronamespace = 'public'::regnamespace and p.proname like 'levee\_search%'
              and (p.oid::regprocedure::text in ('levee_search(regclass,text,integer)', 'levee_search_uuid(text,text,integer)', 'levee_search_text(text,text,integer)',
                     'levee_search_smallint(text,text,integer)', 'levee_search_integer(text,text,integer)', 'levee_search_bigint(text,text,integer)')
                   or (p.proname like 'levee\_search\_%\_find' and p.pronargs = 7))
            """;
        Assert.Equal(8L, await ScalarAsync(installed, Old));
        Assert.True(await ScalarAsync(installed, "select count(*) from pg_proc where has_function_privilege('app', oid, 'EXECUTE') and oid = 'levee_search(regclass,text,integer)'::regprocedure") == 1);

        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(installed).Database }.ConnectionString;
        async Task SearchesAsync()
        {
            Assert.Equal(0L, await ScalarAsync(installed, Old));
            await using var connection = new NpgsqlConnection(app);
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using var search = new NpgsqlCommand("""
                select set_config('levee.scope', 't1', true),
                  (select count(*) from levee_search('contacts', 'earlier', 1000)),
                  (select count(*) from levee_search('contacts', 'earlir', 1000, 'none')),
                  (select count(*) from levee_search_uuid('contacts', 'earlir', 1000, 'forgiven')),
                  -- This release's code: ties by the highest key first.
                  (select key from levee_search_uuid('contacts', 'earlier', 1) where key is not null) = (select "Id" from contacts order by "Id" desc limit 1)
                """, connection, tx);
            await using var reader = await search.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct));
            Assert.Equal((100L, 0L, 100L, true), (reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetBoolean(4)));
        }
        // A Host of this release names what its migration must install, not a grant it lacks.
        var unheld = Assert.Single(await ContactsProblemsAsync(app), p => p.Contains("search", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("contacts: installed by an earlier build of Levee", unheld, StringComparison.Ordinal);
        Assert.Contains("Fix: migrationBuilder.EnableDeclaredSearch(TargetModel)", unheld, StringComparison.Ordinal);
        var deploy = by == "declared" ? LeveeSchema.DeclaredSearch(model) : PostgresFixture.SchemaUpgrade;
        await OwnerAsync(installed, deploy);
        await SearchesAsync();
        await OwnerAsync(installed, LeveeSchema.FillSearch() + PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await SearchesAsync();
        Assert.DoesNotContain(await ContactsProblemsAsync(app), p => p.Contains("search", StringComparison.OrdinalIgnoreCase));
        var once = await CatalogAsync(installed);
        await OwnerAsync(installed, deploy + LeveeSchema.FillSearch() + PostgresFixture.Grants);
        await SearchesAsync();

        var fresh = await InstalledAsync("searchdevfresh", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await OwnerAsync(fresh, Tables() + Rows + LeveeSchema.DeclaredSearch(model) + LeveeSchema.FillSearch() + PostgresFixture.Grants);
        static IEnumerable<string> Unnumbered(IEnumerable<string> lines) =>
            lines.Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"levee_search_\d+_", "levee_search_N_"));
        var made = Unnumbered(await CatalogAsync(fresh)).ToHashSet(StringComparer.Ordinal);
        var brought = Unnumbered(await CatalogAsync(installed)).ToHashSet(StringComparer.Ordinal);
        Assert.Equal("", string.Join("\n", made.Except(brought)));
        Assert.Equal("", string.Join("\n", brought.Except(made)));
        Assert.True(once.SetEquals(await CatalogAsync(installed)), "the replay changed the catalog");
    }

    /// <summary>
    /// An app of 0.32.0 with a search as that release installed it (<c>Upgrades/0.32.0/search.sql</c>), its schema upgraded or its
    /// migration replayed: the app's role finds its rows before and after, and the installation is what a fresh one is.
    /// </summary>
    [Theory]
    [InlineData("declared")]
    [InlineData("upgraded")]
    public async Task A_0_32_0_installation_with_a_search_replayed_or_upgraded_answers_throughout_and_is_what_a_fresh_one_is(string by)
    {
        using var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options);
        var model = db.GetService<IDesignTimeModel>().Model;
        var tables = $"""
            {SearchTests.Migration(null, db)}
            {LeveeSchema.Isolation("contacts", "Tenant")}
            {LeveeSchema.Isolation("contact_cards", "Tenant")}
            """;
        const string Rows = """
            begin;
            select set_config('levee.platform', 'on', true);
            insert into contacts ("Id", "Tenant", "Name", "Active") select gen_random_uuid(), 't' || (g % 3), 'Earlier Person' || g, true from generate_series(1, 300) g;
            commit;
            """;
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.32.0");
        var installed = await InstalledAsync("searchshipped",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct), await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(installed, tables + Rows + await File.ReadAllTextAsync(Path.Combine(upgrades, "search.sql"), Ct)
            + await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));

        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(installed).Database }.ConnectionString;
        async Task SearchesAsync()
        {
            await using var connection = new NpgsqlConnection(app);
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using var search = new NpgsqlCommand("""
                select set_config('levee.scope', 't1', true),
                  (select count(*) from levee_search_uuid('contacts', 'earlir', 1000, 'none')),
                  (select count(*) from levee_search_uuid('contacts', 'earlir', 1000, 'forgiven'))
                """, connection, tx);
            await using var reader = await search.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct));
            Assert.Equal((0L, 100L), (reader.GetInt64(1), reader.GetInt64(2)));
        }
        await SearchesAsync();
        var upgrade = PostgresFixture.SchemaUpgrade + (by == "declared" ? LeveeSchema.DeclaredSearch(model) : "");
        await OwnerAsync(installed, upgrade);
        await SearchesAsync();
        // As the Tool runs them after the migrations.
        await OwnerAsync(installed, OxbowSql.Create("public"));
        await OwnerAsync(installed, PostgresFixture.Modules + "\n" + PostgresFixture.Grants + LeveeSchema.FillSearch());
        await SearchesAsync();
        Assert.DoesNotContain(await ContactsProblemsAsync(app), p => p.Contains("search", StringComparison.OrdinalIgnoreCase));

        var fresh = await InstalledAsync("searchshippedfresh", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await OwnerAsync(fresh, tables + Rows + LeveeSchema.DeclaredSearch(model) + LeveeSchema.FillSearch() + PostgresFixture.Grants);
        var (made, brought) = (await CatalogAsync(fresh), await CatalogAsync(installed));
        Assert.Equal("", string.Join("\n", made.Except(brought)));
        Assert.Equal("", string.Join("\n", brought.Except(made)));
    }

    /// <summary>
    /// A database holding search as the build before this one installed it (<c>Upgrades/0.32.0-dev/search-capped.sql</c>: the same
    /// signatures, a thousand candidates at most, ties by the lowest key), with more tied rows than a migration fills: its
    /// declaration changed and replayed, the generation that answers while its replacement fills ranks as this release does, ties
    /// by the highest key and past a thousand; as it does once the schema is upgraded.
    /// </summary>
    [Theory]
    [InlineData("redeclared")]
    [InlineData("upgraded")]
    public async Task A_database_holding_the_capped_0_32_0_build_answers_as_this_release_while_a_replacement_fills_or_once_upgraded(string by)
    {
        string Tables()
        {
            using var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options);
            return $"""
                {SearchTests.Migration(null, db)}
                {LeveeSchema.Isolation("contacts", "Tenant")}
                {LeveeSchema.Isolation("contact_cards", "Tenant")}
                """;
        }
        const string Rows = """
            begin;
            select set_config('levee.platform', 'on', true);
            insert into contacts ("Id", "Tenant", "Name", "Active") select gen_random_uuid(), 't1', 'Tied Person', true from generate_series(1, 10500) g;
            commit;
            """;
        var capped = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.32.0-dev", "search-capped.sql"), Ct);
        var installed = await InstalledAsync("searchcapped", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await OwnerAsync(installed, Tables() + PostgresFixture.Grants + capped + Rows);
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(installed).Database }.ConnectionString;
        async Task<(bool Highest, long Answered)> SearchAsync()
        {
            await using var connection = new NpgsqlConnection(app);
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using var search = new NpgsqlCommand("""
                select set_config('levee.scope', 't1', true),
                  (select key from levee_search_uuid('contacts', 'tied', 1) where key is not null) = (select "Id" from contacts order by "Id" desc limit 1),
                  (select count(*) from levee_search('contacts', 'tied', 5000) where key is not null)
                """, connection, tx);
            await using var reader = await search.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct));
            return (reader.GetBoolean(1), reader.GetInt64(2));
        }
        Assert.Equal((false, 1000L), await SearchAsync());

        IModel redeclared;
        using (var db = new ContactsWithoutNoteDb(new DbContextOptionsBuilder<ContactsWithoutNoteDb>().UseNpgsql("Host=localhost").Options))
        {
            redeclared = db.GetService<IDesignTimeModel>().Model;
        }
        await OwnerAsync(installed, by == "redeclared" ? LeveeSchema.DeclaredSearch(redeclared) : PostgresFixture.SchemaUpgrade);

        Assert.Equal(by == "redeclared" ? 1L : 0L, await ScalarAsync(installed, "select count(*) from levee_search_index where relation = 'contacts'::regclass and state = 'filling'"));
        Assert.Equal((true, 5000L), await SearchAsync());
    }

    /// <summary>
    /// A database whose search a 0.32.0 build before the fill analyzed filled (<c>Upgrades/0.32.0-unanalyzed/search.sql</c>, then
    /// its fill), its tables never analyzed: its migration replayed by this release, or its schema upgraded, analyzes them at
    /// once, each table's statistics its size.
    /// </summary>
    [Theory]
    [InlineData("declared")]
    [InlineData("upgraded")]
    public async Task A_database_an_earlier_0_32_0_build_filled_unanalyzed_is_analyzed_by_its_replay_or_upgrade(string by)
    {
        string Tables()
        {
            using var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options);
            return $"""
                {SearchTests.Migration(null, db)}
                {LeveeSchema.Isolation("contacts", "Tenant")}
                {LeveeSchema.Isolation("contact_cards", "Tenant")}
                """;
        }
        IModel model;
        using (var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options))
        {
            model = db.GetService<IDesignTimeModel>().Model;
        }
        // Too many to fill in the migration: left filling, then filled by that build's own fill.
        const string Rows = """
            begin;
            select set_config('levee.platform', 'on', true);
            insert into contacts ("Id", "Tenant", "Name", "Email", "Active") select gen_random_uuid(), 't' || (g % 3), 'Unanalyzed Person' || g, 'u' || g || '@example.com', true from generate_series(1, 12000) g;
            commit;
            """;
        var earlier = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.32.0-unanalyzed", "search.sql"), Ct);
        var installed = await InstalledAsync($"unanalyzed{by[0]}", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await OwnerAsync(installed, Tables() + PostgresFixture.Grants + Rows + earlier);
        await OwnerAsync(installed, """
            do $$ declare t text; begin
              for t in select c.relname from pg_class c where c.relname ~ '^levee_search_[0-9]+_(keys|terms|words|loose)$' loop
                execute format('alter table %I set (autovacuum_enabled = off)', t);
              end loop;
            end $$;
            """);
        await OwnerAsync(installed, LeveeSchema.FillSearch());
        Assert.Equal(1L, await ScalarAsync(installed, "select count(*) from levee_search_index where relation = 'contacts'::regclass and state = 'ready'"));
        Assert.NotEqual("", await SearchAnalyzeTests.UnanalyzedAsync(installed, "contacts"));

        await OwnerAsync(installed, by == "declared" ? LeveeSchema.DeclaredSearch(model) : PostgresFixture.SchemaUpgrade);

        Assert.Equal("", await SearchAnalyzeTests.UnanalyzedAsync(installed, "contacts"));
    }

    /// <summary>
    /// A fill of that earlier build still running as this release's upgrade replaces its batch, waiting on a row an open
    /// transaction holds: let go, the same fill ends, its search ready and analyzed, never spinning on a step its own code doesn't take.
    /// </summary>
    [Fact]
    public async Task A_fill_of_an_earlier_0_32_0_build_running_across_this_releases_upgrade_ends_ready_and_analyzed()
    {
        string Tables()
        {
            using var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options);
            return $"""
                {SearchTests.Migration(null, db)}
                {LeveeSchema.Isolation("contacts", "Tenant")}
                {LeveeSchema.Isolation("contact_cards", "Tenant")}
                """;
        }
        const string Rows = """
            begin;
            select set_config('levee.platform', 'on', true);
            insert into contacts ("Id", "Tenant", "Name", "Active") select gen_random_uuid(), 't' || (g % 3), 'Running Person' || g, true from generate_series(1, 12000) g;
            commit;
            """;
        var earlier = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.32.0-unanalyzed", "search.sql"), Ct);
        var installed = await InstalledAsync("unanalyzedrun", LeveeSchema.Create("public") + "\n" + OxbowSql.Create("public"), PostgresFixture.Modules + "\n" + PostgresFixture.Grants);
        await OwnerAsync(installed, Tables() + PostgresFixture.Grants + Rows + earlier);
        await OwnerAsync(installed, """
            do $$ declare t text; begin
              for t in select c.relname from pg_class c where c.relname ~ '^levee_search_[0-9]+_(keys|terms|words|loose)$' loop
                execute format('alter table %I set (autovacuum_enabled = off)', t);
              end loop;
            end $$;
            """);
        var held = await ScalarTextAsync(installed, """select set_config('levee.platform', 'on', false), (select "Id"::text from contacts order by "Id" desc limit 1)""");
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(installed).Database }.ConnectionString;
        await using var holder = new NpgsqlConnection(app);
        await holder.OpenAsync(Ct);
        await using var hold = await holder.BeginTransactionAsync(Ct);
        await using (var lockRow = new NpgsqlCommand($"""select set_config('levee.platform', 'on', true); select 1 from contacts where "Id" = '{held}' for update""", holder, hold))
        {
            await lockRow.ExecuteNonQueryAsync(Ct);
        }
        var filling = OwnerAsync(installed, LeveeSchema.FillSearch());
        var until = DateTime.UtcNow.AddSeconds(60);
        while (await ScalarAsync(installed, $"select count(*) from levee_search_index where relation = 'contacts'::regclass and swept and passed = array['{held}']") == 0)
        {
            Assert.True(DateTime.UtcNow < until && !filling.IsCompleted,
                $"the earlier build's fill never reached the held row ({(filling.IsFaulted ? filling.Exception!.InnerException!.Message : "still running")})");
            await Task.Delay(50, Ct);
        }

        // An upgrade, not the declaration replayed: its policy check would wait on the open transaction this holds.
        await OwnerAsync(installed, PostgresFixture.SchemaUpgrade).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        await hold.CommitAsync(Ct);
        await filling.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        Assert.Equal(1L, await ScalarAsync(installed, "select count(*) from levee_search_index where relation = 'contacts'::regclass and state = 'ready'"));
        Assert.Equal("", await SearchAnalyzeTests.UnanalyzedAsync(installed, "contacts"));
    }

    private static async Task<string> ScalarTextAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        await reader.ReadAsync(Ct);
        return reader.GetString(1);
    }

    /// <summary>
    /// A 0.32.0 installation, its schema upgraded alone or its migration replayed alone: the matching of words typed joined or split
    /// comes in place, the old code answering until then, through the function and its typed wrapper as a 0.32.0 Host calls them, with
    /// and without a strictness. Nothing is filled again: the same generation, its definition and its words; and kept reads move on.
    /// </summary>
    [Theory]
    [InlineData("declared")]
    [InlineData("upgraded")]
    public async Task A_0_32_0_installation_finds_words_joined_or_split_once_upgraded_or_replayed_with_nothing_filled_again(string by)
    {
        using var db = new ContactsDb(new DbContextOptionsBuilder<ContactsDb>().UseNpgsql("Host=localhost").Options);
        var model = db.GetService<IDesignTimeModel>().Model;
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.32.0");
        var installed = await InstalledAsync("searchjoined",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct), await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        await OwnerAsync(installed, $"""
            {SearchTests.Migration(null, db)}
            {LeveeSchema.Isolation("contacts", "Tenant")}
            {LeveeSchema.Isolation("contact_cards", "Tenant")}
            begin;
            select set_config('levee.platform', 'on', true);
            insert into contacts ("Id", "Tenant", "Name", "Company", "Active") values
              (gen_random_uuid(), 't1', 'Ada Lovelace', 'Gold Field', true), (gen_random_uuid(), 't1', 'Bo Diaz', 'Studio54 Records', true),
              (gen_random_uuid(), 't2', 'Cy Young', 'Gold Field', true);
            commit;
            {await File.ReadAllTextAsync(Path.Combine(upgrades, "search.sql"), Ct)}
            {await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct)}
            """);
        var app = new NpgsqlConnectionStringBuilder(postgres.App) { Database = new NpgsqlConnectionStringBuilder(installed).Database }.ConnectionString;
        async Task<List<long>> FoundAsync(string text)
        {
            var counts = new List<long>();
            foreach (var (function, typos) in new[] { ("levee_search", null), ("levee_search_uuid", null), ("levee_search_uuid", "none"), ("levee_search", "forgiven") })
            {
                counts.Add((await SearchProof.DirectAsync(app, "contacts", "t1", text, function: function, typos: typos)).Count(h => h.Key is not null));
            }
            return counts;
        }
        var generation = await SearchProof.TextAsync(installed, "select id from levee_search_index where relation = 'contacts'::regclass");
        // Every generation there, the contacts' with its definition, and each word it holds: none made, none filled again.
        var stored = $"""
            select (select string_agg(i.id || ':' || i.state, ',' order by i.id) from levee_search_index i) || '|'
              || (select i.definition from levee_search_index i where i.id = {generation}) || '|'
              || (select string_agg(t.term || ':' || t.field || ':' || t.key, ',' order by t.term, t.field, t.key) from levee_search_{generation}_terms t)
            """;
        var before = await SearchProof.TextAsync(installed, stored);
        const string Reads = "select coalesce(sum(writes), 0) from levee_read_generation where partition = ''";
        var reads = await SearchProof.ScalarAsync(installed, Reads);

        Assert.Equal([0L, 0L, 0L, 0L], await FoundAsync("goldfield"));
        Assert.Equal([0L, 0L, 0L, 0L], await FoundAsync("studio 54"));

        await OwnerAsync(installed, by == "declared" ? LeveeSchema.DeclaredSearch(model) : PostgresFixture.SchemaUpgrade);

        // As a 0.32.0 Host still running calls it, before the grants run again.
        Assert.Equal([1L, 1L, 1L, 1L], await FoundAsync("goldfield"));
        Assert.Equal([1L, 1L, 1L, 1L], await FoundAsync("studio 54"));
        Assert.Equal(before, await SearchProof.TextAsync(installed, stored));
        Assert.True(await SearchProof.ScalarAsync(installed, Reads) > reads, "kept reads weren't moved on");
    }

    private static async Task<IReadOnlyList<string>> ContactsProblemsAsync(string app)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddDbContext<ContactsDb>(o => o.UseNpgsql(app));
        builder.Services.AddLeveePostgres<ContactsDb>();
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        return await new IsolationAtStart<ContactsDb>().ProblemsAsync(scope.ServiceProvider, Ct);
    }
}
