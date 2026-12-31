using System.Diagnostics;
using System.Globalization;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Testcontainers.PostgreSql;

namespace Levee.Benchmarks;

public sealed class BenchCustomer
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; init; }

    public string? Company { get; init; }

    public string? Email { get; init; }

    public string? Phone { get; init; }
}

/// <summary>The same rows, unsearched: what a write costs without Levee's search, and what a search written by hand reads.</summary>
public sealed class BenchPlainCustomer
{
    public Guid Id { get; init; }

    public required string Tenant { get; init; }

    public required string Name { get; init; }

    public string? Company { get; init; }

    public string? Email { get; init; }

    public string? Phone { get; init; }
}

/// <param name="Cap">Measure only where an app's filter keeps few or none of what a search matches.</param>
/// <param name="Only">Of those, only the cases whose label holds this.</param>
/// <param name="Runs">Of those, the runs after the first.</param>
/// <param name="Vacuum">Whether a database already filled is analyzed again before it's measured.</param>
/// <param name="Before">A database of the same rows whose search functions are an earlier build's: measured in turn with this one.</param>
public sealed record SearchBenchOptions(bool Cap, string? Only, int Runs, bool Vacuum, string? Before = null);

public sealed class SearchBenchDb(DbContextOptions<SearchBenchDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<BenchCustomer>(e =>
        {
            e.ToTable("customers");
            e.HasKey(c => c.Id);
            e.HasIndex(c => c.Tenant);
            e.HasSearch(s => s.Words(c => c.Name, c => c.Company).Email(c => c.Email).Phone(c => c.Phone));
        });
        modelBuilder.Entity<BenchPlainCustomer>(e =>
        {
            e.ToTable("customers_plain");
            e.HasKey(c => c.Id);
            e.HasIndex(c => c.Tenant);
        });
    }
}

/// <summary>
/// Record search against what an app writes by hand, each the whole EF statement as the app's least-privilege role under
/// the table's scope policy: a tenant of 500 rows and one of 500,000 in a table of a million. Then what it adds to a write.
/// <c>dotnet run -c Release --project benchmarks/Levee.Benchmarks -- search [postgres:16-alpine]</c>.
/// </summary>
public static class SearchBenchmark
{
    private const int Runs = 15;

    /// <param name="image">The Postgres image a container is started from for the run.</param>
    /// <param name="at">A server of the caller's own to run on instead (its master's connection string), kept between runs: a
    /// database already filled there is measured again without being made again.</param>
    public static async Task RunAsync(string image, string? at = null, SearchBenchOptions? options = null)
    {
        options ??= new SearchBenchOptions(false, null, 7, true);
        await using var postgres = at is null ? new PostgreSqlBuilder(image).WithCommand("-c", "fsync=off", "-c", "shared_buffers=512MB")
            .WithCreateParameterModifier(p => p.HostConfig!.ShmSize = 512L * 1024 * 1024).Build() : null;
        if (postgres is not null)
        {
            await postgres.StartAsync();
        }
        var server = new NpgsqlConnectionStringBuilder(at ?? postgres!.GetConnectionString());
        // Development: the container speaks no TLS, and what's measured is the search, not the handshake.
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Postgres:Host"] = server.Host,
            ["Postgres:Port"] = server.Port.ToString(CultureInfo.InvariantCulture),
            ["Postgres:Database"] = server.Database,
            ["Postgres:SslMode"] = "Disable",
            ["Postgres:Logins:master:Username"] = server.Username,
            ["Postgres:Logins:master:Password"] = server.Password,
            ["Postgres:Logins:owner:Username"] = "owner",
            ["Postgres:Logins:owner:Password"] = "owner",
            ["Postgres:Logins:app:Username"] = "app",
            ["Postgres:Logins:app:Password"] = "app",
        });
        await using var master = LeveeDataSource.Create(builder.Configuration, builder.Environment, "master");
        await using var owner = LeveeDataSource.Create(builder.Configuration, builder.Environment, "owner");
        await using var app = LeveeDataSource.Create(builder.Configuration, builder.Environment, "app");
        await using (var probe = await master.OpenConnectionAsync())
        await using (var made = new NpgsqlCommand("select to_regclass('public.customers') is not null", probe))
        {
            if ((bool)(await made.ExecuteScalarAsync())!)
            {
                Console.WriteLine($"{image}: measuring what's there, Levee's search functions brought up to this build");
                await using (var model = new SearchBenchDb(new DbContextOptionsBuilder<SearchBenchDb>().UseNpgsql(owner).Options))
                {
                    var install = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL").EnableDeclaredSearch(model.GetService<IDesignTimeModel>().Model);
                    await ExecAsync(owner, string.Join("\n", install.Operations.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation>().Select(o => o.Sql)));
                }
                await ExecAsync(owner, LeveeSchema.FillSearch());
                if (options.Vacuum)
                {
                    await ExecAsync(master, "vacuum analyze");
                }
                await MeasureAsync(image, owner, app, options);
                return;
            }
        }
        // A managed database's shape: a master that isn't the schema's owner, an owner that isn't a superuser, and the app's role.
        await ExecAsync(master, """
            create role owner login password 'owner' nosuperuser nobypassrls nocreaterole nocreatedb;
            create role app login password 'app' nosuperuser nobypassrls nocreaterole nocreatedb;
            grant create on database postgres to owner;
            grant create, usage on schema public to owner;
            revoke create on schema public from public;
            create extension if not exists pg_trgm;
            """);
        await using (var model = new SearchBenchDb(new DbContextOptionsBuilder<SearchBenchDb>().UseNpgsql(owner).Options))
        {
            var designed = model.GetService<IDesignTimeModel>().Model;
            var operations = model.GetService<IMigrationsModelDiffer>().GetDifferences(null, designed.GetRelationalModel());
            var tables = string.Join("\n", model.GetService<IMigrationsSqlGenerator>().Generate(operations, designed).Select(c => c.CommandText));
            await ExecAsync(owner, $"""
                {LeveeSchema.Sql}
                {tables}
                {LeveeSchema.Isolation("customers", "Tenant")}
                {LeveeSchema.Isolation("customers_plain", "Tenant")}
                {LeveeSchema.Grants("app")}
                """);
            Console.WriteLine($"{image}: generating a million rows");
            await ExecAsync(owner, Rows);
            var installed = Stopwatch.StartNew();
            var install = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL").EnableDeclaredSearch(designed);
            await ExecAsync(owner, string.Join("\n", install.Operations.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation>().Select(o => o.Sql)));
            await ExecAsync(owner, LeveeSchema.FillSearch());
            Console.WriteLine($"installed and filled a million rows in {installed.Elapsed.TotalSeconds:F0} s");
            // The hand-written alternative's index: trigrams of the name, under the same policy.
            await ExecAsync(owner, """create index customers_plain_name_trgm on customers_plain using gin ("Name" gin_trgm_ops)""");
            // A statement of its own: Postgres runs no VACUUM inside a batch.
            await ExecAsync(master, "vacuum analyze");
            await ExecAsync(owner, "create table customers_trgm (like customers_plain including all); create index on customers_trgm using gin (\"Name\" gin_trgm_ops);"
                + LeveeSchema.Isolation("customers_trgm", "Tenant") + LeveeSchema.Grants("app"));
        }
        await MeasureAsync(image, owner, app, options);
    }

    private static async Task MeasureAsync(string image, NpgsqlDataSource owner, NpgsqlDataSource app, SearchBenchOptions options)
    {
        if (options.Before is { } before)
        {
            await MeasureAgainstAsync(image, app, before, options);
            return;
        }
        if (options.Cap)
        {
            await MeasureCapAsync(image, app, options);
            return;
        }

        var cases = new (string Label, string Tenant, string Text, bool Filtered)[]
        {
            ("small tenant, typo `jonh smth`", "t7", "jonh smth", false),
            ("small tenant, prefix `jo`", "t7", "jo", false),
            ("500k tenant, typo `jonh smth`", "big", "jonh smth", false),
            ("500k tenant, common name `john smith`", "big", "john smith", false),
            ("500k tenant, 2-letter prefix `jo`", "big", "jo", false),
            ("500k tenant, one word typo `micheal`", "big", "micheal", false),
            ("500k tenant, `john smith`, selective app filter", "big", "john smith", true),
            ("500k tenant, phone `(555) 0001234`", "big", "(555) 0001234", false),
            ("100k-word tenant, typo `jonh smth`", "wide", "jonh smth", false),
            ("100k-word tenant, one word typo `micheal`", "wide", "micheal", false),
        };
        Console.WriteLine();
        Console.WriteLine($"| Read ({image}) | Levee search | rows | ILIKE by hand | ILIKE, tenant named | trigram by hand | trigram, tenant named |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|");
        foreach (var (label, tenant, text, filtered) in cases)
        {
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var (search, rows) = await TimeAsync(app, tenant, async db =>
            {
                var set = db.Set<BenchCustomer>().AsNoTracking();
                var page = await (filtered ? set.Where(c => c.Email!.StartsWith("user1")) : set).SearchAsync(text, 20, CancellationToken.None);
                return page.Rows.Count;
            });
            async Task<TimeSpan> IlikeAsync(bool named) => (await TimeAsync(app, tenant, async db =>
            {
                var set = db.Set<BenchPlainCustomer>().AsNoTracking();
                if (named)
                {
                    set = set.Where(c => c.Tenant == tenant);
                }
                foreach (var w in words)
                {
                    var pattern = $"%{w}%";
                    set = set.Where(c => EF.Functions.ILike(c.Name, pattern) || EF.Functions.ILike(c.Company!, pattern));
                }
                if (filtered)
                {
                    set = set.Where(c => c.Email!.StartsWith("user1"));
                }
                return (await set.OrderBy(c => c.Name).ThenBy(c => c.Id).Take(20).ToListAsync()).Count;
            })).Median;
            async Task<TimeSpan> TrigramAsync(bool named) => (await TimeAsync(app, tenant, async db =>
            {
                var set = (named
                    ? db.Set<BenchPlainCustomer>().FromSql($"""select * from customers_plain where "Tenant" = {tenant} and {text} <% "Name" order by {text} <<-> "Name", "Id" """)
                    : db.Set<BenchPlainCustomer>().FromSql($"""select * from customers_plain where {text} <% "Name" order by {text} <<-> "Name", "Id" """)).AsNoTracking();
                if (filtered)
                {
                    set = set.Where(c => c.Email!.StartsWith("user1"));
                }
                return (await set.Take(20).ToListAsync()).Count;
            })).Median;
            var (ilike, ilikeNamed, trigram, trigramNamed) = (await IlikeAsync(false), await IlikeAsync(true), await TrigramAsync(false), await TrigramAsync(true));
            Console.WriteLine($"| {label} | {Ms(search)} | {rows} | {Ms(ilike)} | {Ms(ilikeNamed)} | {Ms(trigram)} | {Ms(trigramNamed)} |");
        }

        Console.WriteLine();
        Console.WriteLine($"| Write ({image}) | searched | unsearched | unsearched with a trigram index |");
        Console.WriteLine("|---|---:|---:|---:|");
        var single = new List<string>();
        var bulk = new List<string>();
        foreach (var table in new[] { "customers", "customers_plain", "customers_trgm" })
        {
            var one = await WriteAsync(app, $"""insert into {table} ("Id", "Tenant", "Name", "Company", "Email", "Phone") values (gen_random_uuid(), 'big', 'Zyxwq Qwerty', 'Acme Motors', 'z@example.com', '+1 555 000 1111')""", 200);
            var many = await WriteAsync(app, $"""
                insert into {table} ("Id", "Tenant", "Name", "Company", "Email", "Phone")
                select gen_random_uuid(), 'big', 'Bulk' || g || ' Person' || (g % 100), 'Co' || (g % 50) || ' LLC', 'b' || g || '@example.com', '+1 555 ' || g
                from generate_series(1, 10000) g
                """, 5);
            single.Add(Ms(one));
            bulk.Add(Ms(many));
        }
        Console.WriteLine($"| one row inserted | {string.Join(" | ", single)} |");
        Console.WriteLine($"| 10,000 rows in one statement | {string.Join(" | ", bulk)} |");
    }

    /// <summary>
    /// Levee's search alone where the app's filter keeps few or none of what it matches: the first run (a connection of its own,
    /// nothing of it planned or cached by the search before) and the median after.
    /// </summary>
    private static async Task MeasureCapAsync(string image, NpgsqlDataSource app, SearchBenchOptions options)
    {
        var only = options.Only;
        var cases = new (string Label, string Tenant, string Text, string Filter)[]
        {
            ("500k tenant, typo `jonh smth`", "big", "jonh smth", "none"),
            ("500k tenant, 2-letter prefix `jo`", "big", "jo", "none"),
            ("500k tenant, `jo`, a filter keeping 1%", "big", "jo", "1%"),
            ("500k tenant, `jo`, a filter keeping none", "big", "jo", "nothing"),
            ("100,000 matching `zulu`, a filter keeping none", "same", "zulu", "nothing"),
            ("100,000 matching prefix `zu`, a filter keeping none", "same", "zu", "nothing"),
            ("500,000 matching `member`, a filter keeping none", "same", "member", "nothing"),
            ("500,000 matching prefix `me`, a filter keeping none", "same", "me", "nothing"),
        };
        Console.WriteLine();
        Console.WriteLine($"| Read ({image}) | first run | warm | rows | truncated |");
        Console.WriteLine("|---|---:|---:|---:|---|");
        foreach (var (label, tenant, text, filter) in cases)
        {
            if (only is not null && !label.Contains(only, StringComparison.Ordinal))
            {
                continue;
            }
            var truncated = false;
            var (first, warm, rows) = await TimeFirstAsync(app, tenant, options.Runs, async db =>
            {
                var set = db.Set<BenchCustomer>().AsNoTracking();
                var page = await (filter switch
                {
                    "1%" => set.Where(c => c.Email!.EndsWith("00@example.com")),
                    "nothing" => set.Where(c => c.Email == "nobody"),
                    _ => set,
                }).SearchAsync(text, 20, CancellationToken.None);
                truncated = page.Truncated;
                return page.Rows.Count;
            });
            Console.WriteLine($"| {label} | {Ms(first)} | {Ms(warm)} | {rows} | {truncated} |");
        }
    }

    /// <summary>
    /// The same reads of the same rows on this build and on an earlier one, run in turn (which goes first alternating), so the
    /// machine's load falls on both alike: the median of each, and how far this build's is from the earlier's.
    /// </summary>
    private static async Task MeasureAgainstAsync(string image, NpgsqlDataSource app, string before, SearchBenchOptions options)
    {
        var settings = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        var at = new NpgsqlConnectionStringBuilder(before);
        settings.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Postgres:Host"] = at.Host,
            ["Postgres:Port"] = at.Port.ToString(CultureInfo.InvariantCulture),
            ["Postgres:Database"] = at.Database,
            ["Postgres:SslMode"] = "Disable",
            ["Postgres:Logins:app:Username"] = "app",
            ["Postgres:Logins:app:Password"] = "app",
        });
        await using var earlier = LeveeDataSource.Create(settings.Configuration, settings.Environment, "app");
        var cases = new (string Label, string Text, string Filter)[]
        {
            ("one word `smith`", "smith", "none"),
            ("two words `john smith`", "john smith", "none"),
            ("a typo `jonh smth`", "jonh smth", "none"),
            ("two-letter prefix `jo`", "jo", "none"),
            ("a long word splitting nowhere `bakemarotesi`", "bakemarotesi", "none"),
            ("eight words, some joined to a name, `jo ba ke ma ro te si na`", "jo ba ke ma ro te si na", "none"),
            ("eight words joining nothing `john smith maria garcia jose brown david martinez`", "john smith maria garcia jose brown david martinez", "none"),
            ("a word of two common ones `johnsmith`", "johnsmith", "none"),
            ("as it's typed `johnsmi`", "johnsmi", "none"),
            ("two words of one, a common name `jo nathan`", "jo nathan", "none"),
            ("`johnsmith`, a filter keeping none", "johnsmith", "nothing"),
        };
        Console.WriteLine();
        Console.WriteLine($"| Read, 500k tenant ({image}) | earlier build | this build | change | rows |");
        Console.WriteLine("|---|---:|---:|---:|---:|");
        foreach (var (label, text, filter) in cases)
        {
            if (options.Only is { } only && !label.Contains(only, StringComparison.Ordinal))
            {
                continue;
            }
            var (then, now) = (new List<TimeSpan>(), new List<TimeSpan>());
            var rows = (0, 0);
            async Task<int> ReadAsync(SearchBenchDb db)
            {
                var set = db.Set<BenchCustomer>().AsNoTracking();
                var page = await (filter == "nothing" ? set.Where(c => c.Email == "nobody") : set).SearchAsync(text, 20, CancellationToken.None);
                return page.Rows.Count;
            }
            for (var i = 0; i < options.Runs + 2; i++)
            {
                foreach (var thisBuild in i % 2 == 0 ? new[] { false, true } : [true, false])
                {
                    var (took, found) = await TimeOnceAsync(thisBuild ? app : earlier, "big", ReadAsync);
                    if (i >= 2)
                    {
                        (thisBuild ? now : then).Add(took);
                    }
                    rows = thisBuild ? (rows.Item1, found) : (found, rows.Item2);
                }
            }
            var (a, b) = (Median(then), Median(now));
            var change = Math.Round((b.TotalMilliseconds / a.TotalMilliseconds - 1) * 100);
            Console.WriteLine($"| {label} | {Ms(a)} | {Ms(b)} | {change:+0;-0;0}% | {rows.Item1}, {rows.Item2} |");
        }

        static TimeSpan Median(List<TimeSpan> times) => times.Order().ElementAt(times.Count / 2);
    }

    private static async Task<(TimeSpan Took, int Rows)> TimeOnceAsync(NpgsqlDataSource app, string tenant, Func<SearchBenchDb, Task<int>> read)
    {
        await using var db = new SearchBenchDb(new DbContextOptionsBuilder<SearchBenchDb>().UseNpgsql(app).Options);
        using var guard = LeveeOwner.Run();
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
        await db.Database.ExecuteSqlRawAsync("set transaction read only");
        await db.Database.ExecuteSqlAsync($"select set_config('levee.scope', {tenant}, true)");
        var watch = Stopwatch.StartNew();
        var rows = await read(db);
        watch.Stop();
        await tx.CommitAsync();
        return (watch.Elapsed, rows);
    }

    private static async Task<(TimeSpan First, TimeSpan Median, int Rows)> TimeFirstAsync(NpgsqlDataSource app, string tenant, int runs, Func<SearchBenchDb, Task<int>> read)
    {
        var times = new List<TimeSpan>();
        var rows = 0;
        for (var i = 0; i <= runs; i++)
        {
            await using var db = new SearchBenchDb(new DbContextOptionsBuilder<SearchBenchDb>().UseNpgsql(app).Options);
            using var guard = LeveeOwner.Run();
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
            await db.Database.ExecuteSqlRawAsync("set transaction read only");
            await db.Database.ExecuteSqlAsync($"select set_config('levee.scope', {tenant}, true)");
            var watch = Stopwatch.StartNew();
            rows = await read(db);
            watch.Stop();
            await tx.CommitAsync();
            times.Add(watch.Elapsed);
        }
        var warm = times.Skip(1).Order().ToList();
        return (times[0], warm[warm.Count / 2], rows);
    }

    private static string Ms(TimeSpan t) => $"{t.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture)} ms";

    /// <summary>The median of <see cref="Runs"/> runs after two to warm up: a read-only transaction in <paramref name="tenant"/>'s scope, as an operation's.</summary>
    private static async Task<(TimeSpan Median, int Rows)> TimeAsync(NpgsqlDataSource app, string tenant, Func<SearchBenchDb, Task<int>> read)
    {
        var times = new List<TimeSpan>();
        var rows = 0;
        await using var db = new SearchBenchDb(new DbContextOptionsBuilder<SearchBenchDb>().UseNpgsql(app).Options);
        for (var i = 0; i < Runs + 2; i++)
        {
            using var guard = LeveeOwner.Run();
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
            await db.Database.ExecuteSqlRawAsync("set transaction read only");
            await db.Database.ExecuteSqlAsync($"select set_config('levee.scope', {tenant}, true)");
            var watch = Stopwatch.StartNew();
            rows = await read(db);
            watch.Stop();
            await tx.CommitAsync();
            if (i >= 2)
            {
                times.Add(watch.Elapsed);
            }
        }
        return (times.Order().ElementAt(times.Count / 2), rows);
    }

    private static async Task<TimeSpan> WriteAsync(NpgsqlDataSource app, string sql, int runs)
    {
        var times = new List<TimeSpan>();
        await using var connection = await app.OpenConnectionAsync();
        for (var i = 0; i < runs + 2; i++)
        {
            var watch = Stopwatch.StartNew();
            await using (var tx = await connection.BeginTransactionAsync())
            {
                await using (var scope = new NpgsqlCommand("select set_config('levee.scope', 'big', true)", connection, tx))
                {
                    await scope.ExecuteNonQueryAsync();
                }
                await using (var write = new NpgsqlCommand(sql, connection, tx))
                {
                    await write.ExecuteNonQueryAsync();
                }
                // Rolled back, so a run leaves the tables as it found them: the triggers' work is done all the same.
                await tx.RollbackAsync();
            }
            watch.Stop();
            if (i >= 2)
            {
                times.Add(watch.Elapsed);
            }
        }
        return times.Order().ElementAt(times.Count / 2);
    }

    private static async Task ExecAsync(NpgsqlDataSource source, string sql)
    {
        await using var connection = await source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 3600 };
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// A million people: a tenant of 500,000 (<c>big</c>) and a thousand of 500 (<c>t0</c>..<c>t999</c>), named from a made-up
    /// vocabulary of 3,000 first names and 60,000 last names, skewed so some are common, with real common names mixed in; and a
    /// tenant of 100,000 (<c>wide</c>) named from about 100,000 distinct words.
    /// </summary>
    private const string Rows = """
        set levee.platform = 'on';
        create temp table syl as select s from unnest(array['ba','be','bi','bo','ka','ke','ki','ko','ma','me','mi','mo','na','ne','ni','no','ra','re','ri','ro','sa','se','si','so','ta','te','ti','to','la','le','li','lo','da','de','di','do','va','ve','vi','vo','an','en','in','on','ar','er','ir','or','el','al','ul','is','us','os']) s;
        create temp table firsts as select row_number() over () n, w from (
          select distinct a.s || b.s || coalesce(c.s, '') w from syl a, syl b, (select s from syl union all select null) c order by 1 limit 3000) x;
        create temp table lasts as select row_number() over () n, w from (select w from (
          select distinct a.s || b.s || c.s || coalesce(d.s, '') w from syl a, syl b, syl c, (select s from syl union all select null) d) y order by md5(w) limit 60000) x;
        create temp table comps as select row_number() over () n, w from (select distinct initcap(a.s || b.s) || ' '
          || (array['Inc', 'LLC', 'Motors', 'Holdings', 'Group', 'F-150 Parts', 'Logistics'])[1 + (abs(hashtext(a.s || b.s)) % 7)] w from syl a, syl b) x;
        create index on firsts (n); create index on lasts (n); create index on comps (n);
        insert into customers_plain ("Id", "Tenant", "Name", "Company", "Email", "Phone")
        select gen_random_uuid(), case when g.g <= 500000 then 'big' else 't' || (g.g % 1000) end,
          case when abs(hashtext(g.g::text || 'f')) % 10 = 0
               then (array['John', 'Jose', 'José', 'Michael', 'Maria', 'David', 'James', 'Jon', 'Joan', 'Joe', 'Johnny', 'Jonathan'])[1 + abs(hashtext(g.g::text)) % 12]
               else initcap(f.w) end
          || ' ' ||
          case when abs(hashtext(g.g::text || 'l')) % 20 = 0
               then (array['Smith', 'O''Brien', 'Johnson', 'Brown', 'Garcia', 'Martinez'])[1 + abs(hashtext(g.g::text)) % 6]
               else initcap(l.w) end,
          c.w, 'user' || g.g || '@example.com', '+1 (555) ' || lpad((g.g % 10000000)::text, 7, '0')
        from (select g, 1 + floor(power(random(), 2.2) * 2999)::int fn, 1 + floor(power(random(), 1.6) * 59999)::int ln, 1 + floor(random() * 2900)::int cn
              from generate_series(1, 1000000) g) g
        join firsts f on f.n = g.fn join lasts l on l.n = g.ln join comps c on c.n = g.cn;
        -- A tenant of 100,000 rows whose names draw on about 100,000 distinct words, so a search reads a large vocabulary.
        insert into customers_plain ("Id", "Tenant", "Name", "Company", "Email", "Phone")
        select gen_random_uuid(), 'wide',
          initcap(translate(substr(md5('w' || (g % 100000)), 1, 5 + g % 4), '0123456789', 'aeioubkmrt')) || ' '
            || initcap(translate(substr(md5('w' || ((g * 7919) % 100000)), 1, 5 + (g * 7919) % 4), '0123456789', 'aeioubkmrt')),
          null, 'wide' || g || '@example.com', null
        from generate_series(1, 100000) g;
        insert into customers select * from customers_plain;
        -- Searched alone, so what's by hand reads the same table as before: a tenant of 500,000 rows sharing one word, a fifth of
        -- them another, for a filter that keeps nothing of what a search matches.
        insert into customers ("Id", "Tenant", "Name", "Company", "Email", "Phone")
        select gen_random_uuid(), 'same', 'Member K' || g, case when g % 5 = 0 then 'Zulu Holdings' end, 'same' || g || '@example.com', null
        from generate_series(1, 500000) g;
        """;
}
