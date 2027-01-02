using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>
/// <c>Postgres:Logins:&lt;login&gt;:MaxConnections</c>: the connections a process opens as a login, held to it across the pools
/// LeveeDataSource.Create makes for the login (the operations' and the one beside them), and across every holder of the
/// login's data source in a Host, which refuses to start holding two.
/// </summary>
public sealed class LoginCeilingTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Microsoft.Extensions.Hosting.Internal.HostingEnvironment Development = new() { EnvironmentName = Environments.Development };

    private static readonly Microsoft.Extensions.Hosting.Internal.HostingEnvironment Production = new() { EnvironmentName = Environments.Production };

    /// <summary>The settings LeveeDataSource.Create reads, for the fixture's server and its app and drain logins.</summary>
    internal static IConfiguration Settings(PostgresFixture postgres, params (string Key, string? Value)[] more)
    {
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner);
        var settings = new Dictionary<string, string?>
        {
            ["Postgres:Host"] = owner.Host,
            ["Postgres:Port"] = owner.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Postgres:Database"] = owner.Database,
            ["Postgres:RootCertificate"] = postgres.RootCertificate,
            ["Postgres:Logins:app:Username"] = "app",
            ["Postgres:Logins:app:Password"] = "app",
            ["Postgres:Logins:drain:Username"] = "drain",
            ["Postgres:Logins:drain:Password"] = "drain",
        };
        foreach (var (key, value) in more)
        {
            settings[key] = value;
        }
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    /// <summary>
    /// The sessions open as the pools named <paramref name="name"/> (each beside pool's name ends in its own suffix), as the
    /// app's role, on a connection of its own, reads the database's list of them.
    /// </summary>
    internal static async Task<long> SessionsAsync(PostgresFixture postgres, string name)
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("select count(*) from pg_stat_activity where application_name = $1 or application_name like $1 || ' %'", connection)
        {
            Parameters = { new() { Value = name } },
        };
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }

    private static int PoolOf(string connectionString) => new NpgsqlConnectionStringBuilder(connectionString).MaxPoolSize;

    [Fact]
    public async Task A_logins_ceiling_is_split_between_the_operations_pool_and_the_one_beside_whatever_the_apps_builder_set()
    {
        await using var source = LeveeDataSource.Create(Settings(postgres, ("Postgres:Logins:app:MaxConnections", "5")), Development, "app",
            o => o.Builder = b => (b.ConnectionStringBuilder.MaxPoolSize, b.ConnectionStringBuilder.MinPoolSize) = (50, 10));
        Assert.True(DatabaseTls.Made.TryGetValue(source, out var made));
        await using var beside = made.Beside.Value;

        Assert.Equal((4, 4), (PoolOf(source.ConnectionString), new NpgsqlConnectionStringBuilder(source.ConnectionString).MinPoolSize));
        Assert.Equal((1, 1), (PoolOf(beside.ConnectionString), new NpgsqlConnectionStringBuilder(beside.ConnectionString).MinPoolSize));
        await using var least = LeveeDataSource.Create(Settings(postgres, ("Postgres:Logins:app:MaxConnections", "3")), Development, "app");
        Assert.Equal(2, PoolOf(least.ConnectionString));
    }

    [Fact]
    public async Task Unset_a_logins_pools_are_as_npgsql_and_the_apps_builder_make_them()
    {
        await using var plain = LeveeDataSource.Create(Settings(postgres), Development, "app");
        await using var built = LeveeDataSource.Create(Settings(postgres), Development, "app", o => o.Builder = b => b.ConnectionStringBuilder.MaxPoolSize = 7);
        Assert.True(DatabaseTls.Made.TryGetValue(plain, out var made));
        await using var beside = made.Beside.Value;

        Assert.Equal((100, 100, 7), (PoolOf(plain.ConnectionString), PoolOf(beside.ConnectionString), PoolOf(built.ConnectionString)));
    }

    [Theory]
    [InlineData("2")]
    [InlineData("0")]
    [InlineData("ten")]
    public void A_ceiling_that_isnt_a_whole_number_from_3_is_refused_naming_its_key(string ceiling)
    {
        var refused = Assert.Throws<InvalidOperationException>(() =>
            LeveeDataSource.Create(Settings(postgres, ("Postgres:Logins:app:MaxConnections", ceiling)), Development, "app"));

        Assert.Contains($"Postgres:Logins:app:MaxConnections (Postgres__Logins__app__MaxConnections): '{ceiling}' isn't a ceiling", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_ceiling_over_an_unpooled_data_source_or_a_host_list_is_refused_and_a_twin_turned_unpooled_as_its_built()
    {
        var settings = Settings(postgres, ("Postgres:Logins:app:MaxConnections", "3"));
        var unpooled = Assert.Throws<InvalidOperationException>(() =>
            LeveeDataSource.Create(settings, Development, "app", o => o.Builder = b => b.ConnectionStringBuilder.Pooling = false));
        var single = Assert.Throws<InvalidOperationException>(() =>
            LeveeDataSource.Create(settings, Development, "app", o => o.Builder = b => b.ConnectionStringBuilder.MaxPoolSize = 1));
        var listed = Assert.Throws<InvalidOperationException>(() =>
            LeveeDataSource.Create(settings, Development, "app", o => o.Builder = b => b.ConnectionStringBuilder.Host += ",replica.test"));
        var built = 0;
        using var twin = LeveeDataSource.Create(settings, Development, "app", o => o.Builder = b => b.ConnectionStringBuilder.Pooling = built++ == 0);
        Assert.True(DatabaseTls.Made.TryGetValue(twin, out var made));
        var beside = Assert.Throws<InvalidOperationException>(() => made.Beside.Value);

        Assert.Contains("The app login's data source can't be held to Postgres:Logins:app:MaxConnections (3): Pooling is off", unpooled.Message, StringComparison.Ordinal);
        Assert.Contains("its Host is a list", listed.Message, StringComparison.Ordinal);
        Assert.Contains("its builder sets Maximum Pool Size 1", single.Message, StringComparison.Ordinal);
        Assert.Contains("The app login's data source, as built again beside an operation, can't be held", beside.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: where a login has a ceiling, leave Pooling on, the operations' pool at two or more, and Postgres:Host one host", unpooled.Message, StringComparison.Ordinal);
    }

    private IHost Drained(params (string Name, RecordingDrain Drain, Func<IServiceProvider, NpgsqlDataSource> Source)[] drains)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Events(e =>
        {
            foreach (var (name, drain, source) in drains)
            {
                e.Drain(name, EventsFrom.Now, _ => drain, d => d.DataSource = source);
            }
        }));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    private Func<IServiceProvider, NpgsqlDataSource> DrainLogin(string name, string? ceiling) => _ => LeveeDataSource.Create(
        Settings(postgres, ("Postgres:Logins:drain:MaxConnections", ceiling)), Production, "drain",
        o => o.Builder = b => b.ConnectionStringBuilder.ApplicationName = name);

    [Fact]
    public async Task Two_drains_each_making_a_data_source_of_a_login_held_to_a_ceiling_are_refused_at_start_naming_both()
    {
        var (first, second) = ($"d{Guid.CreateVersion7():N}", $"d{Guid.CreateVersion7():N}");
        using var host = Drained((first, new RecordingDrain(), DrainLogin("two", "3")), (second, new RecordingDrain(), DrainLogin("two", "3")));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("Postgres:Logins:drain:MaxConnections holds the drain login to 3 connections in this process, but 2 data sources", refused.Message, StringComparison.Ordinal);
        Assert.Contains($"the drain {first}'s data source, the drain {second}'s data source", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: make the login's data source once and hand that one to each", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A login named in another case reads the same settings, so it's the same login; one of its data sources made with no ceiling counts too.</summary>
    [Fact]
    public async Task A_logins_data_sources_are_counted_whatever_case_names_it_and_whichever_has_the_ceiling()
    {
        var (first, second) = ($"d{Guid.CreateVersion7():N}", $"d{Guid.CreateVersion7():N}");
        var unheld = LeveeDataSource.Create(Settings(postgres), Production, "Drain");
        using var host = Drained((first, new RecordingDrain(), _ => unheld), (second, new RecordingDrain(), DrainLogin("cased", "3")));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("holds the Drain login to 3 connections in this process, but 2 data sources", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_drains_each_making_a_data_source_of_a_login_with_no_ceiling_start_as_before()
    {
        using var host = Drained(($"d{Guid.CreateVersion7():N}", new RecordingDrain(), DrainLogin("unheld", null)),
            ($"d{Guid.CreateVersion7():N}", new RecordingDrain(), DrainLogin("unheld", null)));

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Two_drains_handed_one_data_source_of_a_login_take_turns_within_its_ceiling()
    {
        var application = $"c{Guid.CreateVersion7():N}";
        var (first, second) = (($"d{Guid.CreateVersion7():N}", new RecordingDrain()), ($"d{Guid.CreateVersion7():N}", new RecordingDrain()));
        await using var shared = (NpgsqlDataSource)DrainLogin(application, "3")(null!);
        using var host = Drained((first.Item1, first.Item2, _ => shared), (second.Item1, second.Item2, _ => shared));
        await host.StartAsync(Ct);
        var worker = host.Services.GetRequiredService<DrainEventsWorker>();
        await Task.WhenAll(worker.RunAsync(first.Item1, Ct), worker.RunAsync(second.Item1, Ct));
        var tenant = $"t{Guid.CreateVersion7():N}";
        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "taken in turns"), new Member($"ada@{tenant}", tenant), Ct);

        // Every connection the login's operations may hold, held: neither drain reads until one is let go.
        var held = new[] { await shared.OpenConnectionAsync(Ct), await shared.OpenConnectionAsync(Ct) };
        var runs = Task.WhenAll(worker.RunAsync(first.Item1, Ct), worker.RunAsync(second.Item1, Ct));
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Assert.False(runs.IsCompleted);
        Assert.Equal(2, await SessionsAsync(postgres, application));
        foreach (var connection in held)
        {
            await connection.DisposeAsync();
        }
        await runs;

        Assert.InRange(await SessionsAsync(postgres, application), 1, 2);
        Assert.Single(first.Item2.Events, e => e.Scope == tenant && e.Kind == "operation");
        Assert.Single(second.Item2.Events, e => e.Scope == tenant && e.Kind == "operation");
        await host.StopAsync(Ct);
    }

    /// <summary>A Host whose context is given its data source as each scope resolves it, from <paramref name="pick"/>.</summary>
    private IHost Chosen(Func<NpgsqlDataSource> pick, Logs? logs = null)
    {
        var builder = Host.CreateApplicationBuilder();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(pick()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    [Fact]
    public async Task A_data_source_chosen_per_call_is_refused_where_another_of_its_login_is_held_and_the_held_one_runs_on()
    {
        var settings = Settings(postgres, ("Postgres:Logins:app:MaxConnections", "3"));
        await using var first = LeveeDataSource.Create(settings, Production, "app");
        await using var second = LeveeDataSource.Create(settings, Production, "app");
        var pick = first;
        var logs = new Logs();
        using var host = Chosen(() => pick, logs);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = $"t{Guid.CreateVersion7():N}";
        var ada = new Member($"ada@{tenant}", tenant);

        Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "held"), ada, Ct)).IsSuccess);
        pick = second;
        Assert.False((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "other"), ada, Ct)).IsSuccess);
        pick = first;
        Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "held again"), ada, Ct)).IsSuccess);

        var refused = Assert.Single(logs.Entries, e => e.Exception is InvalidOperationException).Exception!;
        Assert.Contains("Postgres:Logins:app:MaxConnections holds the app login to 3 connections in this process, but 2 data sources", refused.Message, StringComparison.Ordinal);
        Assert.Contains("SampleDbContext's, chosen per call, and the one held before it", refused.Message, StringComparison.Ordinal);
        Assert.Equal(2, await postgres.CountAsync("select count(*) from notes where tenant = $1", tenant));
    }

    [Fact]
    public async Task A_hosts_start_refuses_a_data_source_its_own_check_is_given_after_another_of_the_login_is_held()
    {
        var settings = Settings(postgres, ("Postgres:Logins:app:MaxConnections", "3"));
        await using var first = LeveeDataSource.Create(settings, Production, "app");
        await using var second = LeveeDataSource.Create(settings, Production, "app");
        var resolved = 0;
        using var host = Chosen(() => Interlocked.Increment(ref resolved) % 2 == 1 ? first : second);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("but 2 data sources", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The signal listener's own connection, given another of the login's data sources than the one held: every watch is
    /// answered the refusal, rather than waiting on a listener that retries it. A watch of a tenant opens a unit of work to ask
    /// whether the tenant was ended, so one opened on that data source is refused there first, answered as any operation is.
    /// </summary>
    [Fact]
    public async Task A_watch_is_answered_the_refusal_of_a_listener_given_another_data_source_of_its_login()
    {
        var settings = Settings(postgres, ("Postgres:Logins:app:MaxConnections", "3"));
        await using var first = LeveeDataSource.Create(settings, Production, "app");
        await using var second = LeveeDataSource.Create(settings, Production, "app");
        var pick = first;
        var logs = new Logs();
        using var host = Chosen(() => pick, logs);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = $"t{Guid.CreateVersion7():N}";
        var ada = new Member($"ada@{tenant}", tenant);
        Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "held"), ada, Ct)).IsSuccess);
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        watching.CancelAfter(TimeSpan.FromSeconds(10));

        var opened = await dispatcher.SubscribeAsync(new WatchSignals(tenant), ada, watching.Token);
        pick = second;
        var failed = await Assert.ThrowsAsync<OperationFailedException>(async () => await opened.Value.GetAsyncEnumerator(watching.Token).MoveNextAsync());
        var refusedOpening = await dispatcher.SubscribeAsync(new WatchSignals(tenant), ada, watching.Token);

        var refused = Assert.IsType<InvalidOperationException>(failed.InnerException);
        Assert.Contains("SampleDbContext's, listening for signals, and the one held before it", refused.Message, StringComparison.Ordinal);
        Assert.Equal(LeveeErrors.Internal, refusedOpening.Error?.Code);
        Assert.Contains(logs.Entries, e => e.Exception is InvalidOperationException i
            && i.Message.Contains("SampleDbContext's, chosen per call, and the one held before it", StringComparison.Ordinal));
    }

    // A library's store, as sign-in's is: a context of its own whose connections open outside an operation.
    [SeparateContext("Levee.IdentityStandIn")]
    private sealed class StoreDb(DbContextOptions<StoreDb> options) : DbContext(options);

    [Fact]
    public async Task A_separate_contexts_data_source_chosen_per_call_is_refused_before_it_opens_where_another_of_its_login_is_held()
    {
        var settings = Settings(postgres, ("Postgres:Logins:app:MaxConnections", "3"));
        await using var first = LeveeDataSource.Create(settings, Production, "app");
        await using var second = LeveeDataSource.Create(settings, Production, "app");
        var pick = first;
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(first));
        builder.Services.AddLeveeSeparateContext<StoreDb>(o => o.UseNpgsql(pick));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        using var host = builder.Build();
        async Task OpenAsync()
        {
            await using var scope = host.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<StoreDb>();
            await store.Database.OpenConnectionAsync(Ct);
            await store.Database.CloseConnectionAsync();
        }
        await OpenAsync();
        pick = second;

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(OpenAsync);
        pick = first;
        await OpenAsync();

        Assert.Contains("StoreDb's, chosen per call, and the one held before it", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The app's login over an unverified mode, exempt by its reason; beside it, the same settings in a pool of Npgsql's own,
    /// which no reason exempts.
    /// </summary>
    private (NpgsqlDataSource Exempt, NpgsqlDataSource Unexempt) Twins()
    {
        var exempt = LeveeDataSource.Create(Settings(postgres, ("Postgres:SslMode", "Prefer")), Production, "app", o => o.VerifiedElsewhere = "a proxy beside the process");
        return (exempt, NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(exempt.ConnectionString) { Password = "app" }.ConnectionString));
    }

    /// <summary>
    /// A context's connection is the data source's that made it: one SetDbConnection puts in place, from a pool of identical
    /// settings, is that pool's, never its provider's, and takes neither its exemption nor its place under the ceiling.
    /// </summary>
    [Fact]
    public async Task A_contexts_connection_replaced_is_the_data_source_that_made_it_whatever_its_settings()
    {
        var (exempt, unexempt) = Twins();
        await using var _ = exempt;
        await using var __ = unexempt;
        await using var second = LeveeDataSource.Create(Settings(postgres, ("Postgres:SslMode", "Prefer")), Production, "app", o => o.VerifiedElsewhere = "a proxy beside the process");
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(exempt);
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql());
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleDbContext>();
        var tls = host.Services.GetRequiredService<TlsChecked>();
        Assert.Same(exempt, DatabaseTls.Of(db).Source);
        tls.Verify(db);

        db.Database.SetDbConnection(unexempt.CreateConnection(), contextOwnsConnection: true);
        Assert.Null(DatabaseTls.Of(db).Source);
        var refused = Assert.Throws<InvalidOperationException>(() => tls.Verify(db));
        Assert.Contains("SSL Mode=Prefer", refused.Message, StringComparison.Ordinal);

        db.Database.SetDbConnection(second.CreateConnection(), contextOwnsConnection: true);
        Assert.Same(second, DatabaseTls.Of(db).Source);
        db.Database.SetDbConnection(exempt.CreateConnection(), contextOwnsConnection: true);
        Assert.Same(exempt, DatabaseTls.Of(db).Source);
        tls.Verify(db);
        await using var other = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.App) { ApplicationName = "elsewhere" }.ConnectionString);
        db.Database.SetDbConnection(other);
        Assert.Null(DatabaseTls.Of(db).Source);
    }

    /// <summary>A write beside an operation's is from the twin of the data source that made the context's connection, or a clone of a connection no source of Levee's made.</summary>
    [Fact]
    public async Task A_write_beside_a_replaced_connection_is_from_its_own_data_sources_twin()
    {
        await using var first = LeveeDataSource.Create(Settings(postgres), Production, "app");
        await using var second = LeveeDataSource.Create(Settings(postgres), Production, "app");
        await using var raw = NpgsqlDataSource.Create(postgres.App);
        Assert.True(DatabaseTls.Made.TryGetValue(first, out var firsts));
        Assert.True(DatabaseTls.Made.TryGetValue(second, out var seconds));
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(first));
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleDbContext>();

        db.Database.SetDbConnection(second.CreateConnection(), contextOwnsConnection: true);
        await using (var beside = await PostgresUnitOfWork.BesideConnectionAsync(db, Ct))
        {
            Assert.Same(seconds.Beside.Value, DatabaseTls.MadeBy(beside));
        }
        db.Database.SetDbConnection(raw.CreateConnection(), contextOwnsConnection: true);
        await using (var cloned = await PostgresUnitOfWork.BesideConnectionAsync(db, Ct))
        {
            Assert.NotSame(firsts.Beside.Value, DatabaseTls.MadeBy(cloned));
            Assert.NotSame(seconds.Beside.Value, DatabaseTls.MadeBy(cloned));
            Assert.EndsWith("levee:beside", new NpgsqlConnectionStringBuilder(cloned.ConnectionString).ApplicationName, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A separate context's connection replaced, as it opens: from a second data source of a login held to a ceiling, refused
    /// as that source; from a pool of the exempt source's settings that no reason exempts, refused as unverified.
    /// </summary>
    [Fact]
    public async Task A_separate_contexts_connection_replaced_is_judged_and_held_as_the_data_source_that_made_it_before_it_opens()
    {
        var settings = Settings(postgres, ("Postgres:Logins:app:MaxConnections", "3"), ("Postgres:SslMode", "Prefer"));
        await using var first = LeveeDataSource.Create(settings, Production, "app", o => o.VerifiedElsewhere = "a proxy beside the process");
        await using var second = LeveeDataSource.Create(settings, Production, "app", o => o.VerifiedElsewhere = "a proxy beside the process");
        await using var unexempt = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(first.ConnectionString) { Password = "app" }.ConnectionString);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(first));
        builder.Services.AddLeveeSeparateContext<StoreDb>(o => o.UseNpgsql(first));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        using var host = builder.Build();
        async Task OpenAsync(Func<NpgsqlConnection>? replaced)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<StoreDb>();
            if (replaced is not null)
            {
                store.Database.SetDbConnection(replaced(), contextOwnsConnection: true);
            }
            await store.Database.OpenConnectionAsync(Ct);
            await store.Database.CloseConnectionAsync();
        }
        await OpenAsync(null);

        var held = await Assert.ThrowsAsync<InvalidOperationException>(() => OpenAsync(second.CreateConnection));
        var unverified = await Assert.ThrowsAsync<InvalidOperationException>(() => OpenAsync(unexempt.CreateConnection));
        await OpenAsync(first.CreateConnection);
        // EF's database creator opens an admin clone beside the context's own connection: that clone is the one judged.
        await using var scope = host.Services.CreateAsyncScope();
        var creator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Storage.IRelationalDatabaseCreator>(scope.ServiceProvider.GetRequiredService<StoreDb>());
        var admin = Assert.Throws<InvalidOperationException>(() => creator.Create());
        var adminAsync = await Assert.ThrowsAsync<InvalidOperationException>(() => creator.CreateAsync(Ct));

        Assert.Contains("StoreDb's, chosen per call, and the one held before it", held.Message, StringComparison.Ordinal);
        Assert.All(new[] { unverified, admin, adminAsync }, e => Assert.Contains("StoreDb: SSL Mode=Prefer", e.Message, StringComparison.Ordinal));
    }

    /// <summary>The signal listener's connection is judged as an operation's: a watch is answered the refusal of one no reason exempts, and runs on the exempt one.</summary>
    [Fact]
    public async Task A_watch_is_answered_the_refusal_of_a_listener_given_an_unverified_pool_of_the_exempt_sources_settings()
    {
        var (exempt, unexempt) = Twins();
        await using var _ = exempt;
        await using var __ = unexempt;
        var pick = exempt;
        using var host = Chosen(() => pick);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = $"t{Guid.CreateVersion7():N}";
        var ada = new Member($"ada@{tenant}", tenant);
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        watching.CancelAfter(TimeSpan.FromSeconds(10));
        var watch = (await dispatcher.SubscribeAsync(new WatchSignals(tenant), ada, watching.Token)).Value.GetAsyncEnumerator(watching.Token);
        Assert.True(await watch.MoveNextAsync());
        await watch.DisposeAsync();
        // Opened on the exempt pool, as a watch of a tenant opens a unit of work to ask whether the tenant was ended; listening on the other.
        var refusedPick = exempt;
        var logs = new Logs();
        using var refusedHost = Chosen(() => refusedPick, logs);
        var refusedDispatcher = refusedHost.Services.GetRequiredService<Dispatcher>();

        var refusedOpened = await refusedDispatcher.SubscribeAsync(new WatchSignals(tenant), ada, watching.Token);
        refusedPick = unexempt;
        var failed = await Assert.ThrowsAsync<OperationFailedException>(async () => await refusedOpened.Value.GetAsyncEnumerator(watching.Token).MoveNextAsync());
        var refusedOpening = await refusedDispatcher.SubscribeAsync(new WatchSignals(tenant), ada, watching.Token);

        Assert.Contains("SampleDbContext, listening for signals: SSL Mode=Prefer", Assert.IsType<InvalidOperationException>(failed.InnerException).Message, StringComparison.Ordinal);
        Assert.Equal(LeveeErrors.Internal, refusedOpening.Error?.Code);
        Assert.Contains(logs.Entries, e => e.Exception is InvalidOperationException i && i.Message.Contains("SSL Mode=Prefer", StringComparison.Ordinal));
    }

    /// <summary>
    /// The start's isolation check opens its context in a scope of its own: given a pool the TLS check, before it, didn't see,
    /// it's judged before it opens; given the exempt source in every scope, the Host starts.
    /// </summary>
    [Fact]
    public async Task A_hosts_isolation_check_given_an_unverified_pool_after_the_tls_check_passed_the_exempt_one_is_refused_before_it_opens()
    {
        var (exempt, unexempt) = Twins();
        await using var _ = exempt;
        await using var __ = unexempt;
        // The exempt source until the TLS check has passed it, which it says once; then the unexempt pool.
        var logs = new Logs();
        using var swapped = Chosen(() => logs.Entries.Any(e => e.Message.Contains("verified elsewhere", StringComparison.Ordinal)) ? unexempt : exempt, logs);
        using var held = Chosen(() => exempt);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => swapped.StartAsync(Ct));
        await held.StartAsync(Ct);

        Assert.Contains("SampleDbContext, the app's role: SSL Mode=Prefer", refused.Message, StringComparison.Ordinal);
        await held.StopAsync(Ct);
    }

    /// <summary>A watch already reading when its listener drops, and reconnects given another data source of the login, is answered the refusal too.</summary>
    [Fact]
    public async Task A_watch_already_reading_is_answered_the_refusal_of_its_listener_reconnecting_to_another_data_source()
    {
        var settings = Settings(postgres, ("Postgres:Logins:app:MaxConnections", "3"));
        var application = $"c{Guid.CreateVersion7():N}";
        await using var first = LeveeDataSource.Create(settings, Production, "app", o => o.Builder = b => b.ConnectionStringBuilder.ApplicationName = application);
        await using var second = LeveeDataSource.Create(settings, Production, "app");
        var pick = first;
        using var host = Chosen(() => pick);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = $"t{Guid.CreateVersion7():N}";
        var ada = new Member($"ada@{tenant}", tenant);
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        watching.CancelAfter(TimeSpan.FromSeconds(20));
        var watch = (await dispatcher.SubscribeAsync(new WatchSignals(tenant), ada, watching.Token)).Value.GetAsyncEnumerator(watching.Token);
        Assert.True(await watch.MoveNextAsync());
        pick = second;

        await postgres.ExecuteAsync($"select pg_terminate_backend(pid) from pg_stat_activity where application_name = '{application}' and query like 'listen %'");
        var refused = await Assert.ThrowsAnyAsync<Exception>(async () => await watch.MoveNextAsync());

        Assert.Contains("listening for signals, and the one held before it", refused.ToString(), StringComparison.Ordinal);
    }
}
