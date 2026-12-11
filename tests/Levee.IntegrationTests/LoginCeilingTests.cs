using Levee.EntityFrameworkCore;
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
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        var oxbow = builder.Services.AddLeveeOxbow(postgres.JobsSource).AddLeveeJobs();
        foreach (var (name, drain, source) in drains)
        {
            oxbow.AddLeveeEvents(name, EventsFrom.Now, _ => drain, o => o.DataSource = source);
        }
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
    /// answered the refusal, rather than waiting on a listener that retries it.
    /// </summary>
    [Fact]
    public async Task A_watch_is_answered_the_refusal_of_a_listener_given_another_data_source_of_its_login()
    {
        var settings = Settings(postgres, ("Postgres:Logins:app:MaxConnections", "3"));
        await using var first = LeveeDataSource.Create(settings, Production, "app");
        await using var second = LeveeDataSource.Create(settings, Production, "app");
        var pick = first;
        using var host = Chosen(() => pick);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = $"t{Guid.CreateVersion7():N}";
        var ada = new Member($"ada@{tenant}", tenant);
        Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "held"), ada, Ct)).IsSuccess);
        pick = second;

        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        watching.CancelAfter(TimeSpan.FromSeconds(10));
        var failed = await Assert.ThrowsAsync<OperationFailedException>(async () =>
        {
            var watch = (await dispatcher.SubscribeAsync(new WatchSignals(tenant), ada, watching.Token)).Value.GetAsyncEnumerator(watching.Token);
            await watch.MoveNextAsync();
        });
        var refused = Assert.IsType<InvalidOperationException>(failed.InnerException);

        Assert.Contains("SampleDbContext's, listening for signals, and the one held before it", refused.Message, StringComparison.Ordinal);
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

    /// <summary>A context's connection replaced by one its data source didn't make is no longer that source's: its TLS and its writes beside are the connection's own.</summary>
    [Fact]
    public async Task A_contexts_connection_replaced_is_never_taken_for_its_providers_data_source()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => LeveeDataSource.Create(Settings(postgres), Production, "app"));
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql());
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleDbContext>();
        Assert.Same(host.Services.GetRequiredService<NpgsqlDataSource>(), DatabaseTls.Of(db).Source);

        await using var other = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.App) { ApplicationName = "elsewhere" }.ConnectionString);
        db.Database.SetDbConnection(other);

        Assert.Null(DatabaseTls.Of(db).Source);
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
