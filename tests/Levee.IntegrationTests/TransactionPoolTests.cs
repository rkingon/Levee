using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using static Levee.IntegrationTests.LoginCeilingTests;

namespace Levee.IntegrationTests;

/// <summary>
/// <c>Postgres:Logins:&lt;login&gt;:PoolMode=Transaction</c>: a login reached through a pooler that hands its backend to
/// another client between transactions, where nothing a session holds is held. The app's operations go through it; what
/// holds a session (the signal listener, Oxbow's LISTEN, a drain's run, sign-in's locks) is refused on it, and the listener
/// is handed a data source of its own. No pooler stands in front of the fixture's Postgres, so these hold the route each
/// takes and what's refused; what a real pooler loses is the load tests' (benchmarks/Levee.LoadTests, through PgBouncer).
/// </summary>
public sealed class TransactionPoolTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Microsoft.Extensions.Hosting.Internal.HostingEnvironment Development = new() { EnvironmentName = Environments.Development };

    private static readonly Microsoft.Extensions.Hosting.Internal.HostingEnvironment Production = new() { EnvironmentName = Environments.Production };

    private static readonly (string, string?) AppPooled = ("Postgres:Logins:app:PoolMode", "Transaction");

    /// <summary>The app's own login reached at another spelling of the server's address, so its route isn't the listener's.</summary>
    private (string, string?)[] AppPooledElsewhere()
    {
        var host = new NpgsqlConnectionStringBuilder(postgres.Owner).Host;
        var other = host switch
        {
            "localhost" => "127.0.0.1",
            "127.0.0.1" => "localhost",
            _ => null,
        };
        if (other is null)
        {
            Assert.Skip($"no second spelling of {host} to tell the two routes apart");
        }
        return [AppPooled, ("Postgres:Logins:app:Host", other)];
    }

    private static (string, string?)[] Listen(string username = "app") =>
        [("Postgres:Logins:listen:Username", username), ("Postgres:Logins:listen:Password", username)];

    private static NpgsqlConnectionStringBuilder Of(NpgsqlDataSource source) => new(source.ConnectionString);

    [Fact]
    public async Task A_transaction_pool_resets_nothing_on_close_in_either_of_its_pools_and_a_session_pool_or_none_as_before()
    {
        await using var pooled = LeveeDataSource.Create(Settings(postgres, AppPooled), Development, "app");
        await using var session = LeveeDataSource.Create(Settings(postgres, ("Postgres:Logins:app:PoolMode", "session")), Development, "app");
        await using var plain = LeveeDataSource.Create(Settings(postgres), Development, "app");
        Assert.True(DatabaseTls.Made.TryGetValue(pooled, out var made));
        await using var beside = made.Beside.Value;

        Assert.True(Of(pooled).NoResetOnClose);
        Assert.True(Of(beside).NoResetOnClose);
        Assert.True(TransactionPools.Holds(pooled, out var login));
        Assert.Equal("app", login);
        Assert.True(TransactionPools.Holds(beside, out _));
        Assert.False(Of(session).NoResetOnClose);
        Assert.False(TransactionPools.Holds(session, out _));
        Assert.False(Of(plain).NoResetOnClose);
    }

    [Fact]
    public void A_pool_mode_that_isnt_one_and_a_logins_port_that_isnt_a_port_are_refused_naming_their_keys()
    {
        var mode = Assert.Throws<InvalidOperationException>(() =>
            LeveeDataSource.Create(Settings(postgres, ("Postgres:Logins:app:PoolMode", "statement")), Development, "app"));
        var port = Assert.Throws<InvalidOperationException>(() =>
            LeveeDataSource.Create(Settings(postgres, ("Postgres:Logins:app:Port", "pooler")), Development, "app"));

        Assert.Contains("Postgres:Logins:app:PoolMode (Postgres__Logins__app__PoolMode): 'statement' isn't a pool mode", mode.Message, StringComparison.Ordinal);
        Assert.Contains("Postgres:Logins:app:Port (Postgres__Logins__app__Port): 'pooler' isn't a port", port.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_logins_own_host_and_port_are_where_it_connects_and_every_other_login_keeps_the_servers()
    {
        var settings = Settings(postgres, ("Postgres:Logins:app:Host", "pooler.test"), ("Postgres:Logins:app:Port", "6432"));
        await using var app = LeveeDataSource.Create(settings, Development, "app");
        await using var drain = LeveeDataSource.Create(settings, Development, "drain");
        var server = new NpgsqlConnectionStringBuilder(postgres.Owner);

        Assert.Equal(("pooler.test", 6432), (Of(app).Host, Of(app).Port));
        Assert.Equal((server.Host, server.Port), (Of(drain).Host, Of(drain).Port));
    }

    private IHost Build(IConfiguration settings, Microsoft.Extensions.Hosting.Internal.HostingEnvironment environment, Func<IServiceProvider, NpgsqlDataSource>? listen = null,
        Action<LeveeDataSourceOptions>? app = null, Action<IServiceCollection>? more = null, Func<IServiceProvider, NpgsqlDataSource>? drain = null,
        string? context = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment.EnvironmentName });
        // Development validates every service as it builds, and this assembly's handlers need what these Hosts never compose.
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions()));
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => LeveeDataSource.Create(settings, environment, "app", app));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) =>
        {
            if (context is null)
            {
                o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>());
            }
            else
            {
                o.UseNpgsql(context);
            }
        });
        builder.Services.AddLeveeOperations(builder.Configuration, o =>
        {
            if (drain is not null)
            {
                o.Events(e => e.Drain($"d{Guid.CreateVersion7():N}", EventsFrom.Now, _ => new RecordingDrain(), d => d.DataSource = drain));
            }
        });
        if (listen is null)
        {
            builder.Services.AddLeveePostgres<SampleDbContext>();
        }
        else
        {
            builder.Services.AddLeveePostgres<SampleDbContext>(listen);
        }
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        if (more is null)
        {
            builder.Services.AddLeveeOxbow(postgres.JobsSource).AddLeveeJobs();
        }
        else
        {
            more(builder.Services);
        }
        return builder.Build();
    }

    private static async Task<IAsyncEnumerator<string>> WatchAsync(IHost host, string tenant, Member member, CancellationToken ct) =>
        (await host.Services.GetRequiredService<Dispatcher>().SubscribeAsync(new WatchSignals(tenant), member, ct)).Value.GetAsyncEnumerator(ct);

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static async Task<string> Next(IAsyncEnumerator<string> watch)
    {
        Assert.True(await watch.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct));
        return watch.Current;
    }

    [Fact]
    public async Task A_host_whose_app_login_is_a_transaction_pool_and_that_listens_on_it_is_refused_at_start()
    {
        using var host = Build(Settings(postgres, AppPooled), Development);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("Signals are listened for on SampleDbContext's own connection, the app login's, which Postgres:Logins:app:PoolMode declares a pooler in transaction mode",
            refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: listen on a login reached at Postgres itself, the same database: AddLeveePostgres<SampleDbContext>(listen: _ => LeveeDataSource.Create(",
            refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_context_on_a_connection_string_taking_a_held_transaction_pools_route_is_refused_as_a_listener_handed_it_would_be()
    {
        var settings = Settings(postgres, AppPooled);
        var route = new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = "app", Password = "app" }.ConnectionString;
        using var host = Build(settings, Development, more: services => services.AddLeveeOxbow(null, o => o.PollOnly = true).AddLeveeJobs(), context: route);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("Signals are listened for on SampleDbContext's own connection, the app login's, which Postgres:Logins:app:PoolMode declares a pooler in transaction mode",
            refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_watch_on_a_host_never_started_whose_listener_would_share_the_pool_is_answered_the_refusal()
    {
        using var host = Build(Settings(postgres, AppPooled), Development);
        var (tenant, ada) = NewTenant();
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        watching.CancelAfter(TimeSpan.FromSeconds(10));

        var failed = await Assert.ThrowsAsync<OperationFailedException>(async () => await (await WatchAsync(host, tenant, ada, watching.Token)).MoveNextAsync());

        Assert.Contains("SampleDbContext's own connection, the app login's", Assert.IsType<InvalidOperationException>(failed.InnerException).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_listener_of_its_own_hears_what_commits_on_the_pooled_login_and_nothing_that_rolls_back()
    {
        var name = $"listener-{Guid.CreateVersion7():N}";
        var settings = Settings(postgres, [.. AppPooledElsewhere(), .. Listen()]);
        using var host = Build(settings, Development, _ => LeveeDataSource.Create(settings, Development, "listen", o => o.Builder = b => b.ConnectionStringBuilder.ApplicationName = name));
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var watch = await WatchAsync(host, tenant, ada, watching.Token);

        Assert.Equal("ready", await Next(watch));
        Assert.False((await dispatcher.SendAsync(new SignalProbe(tenant, "rolled_back", Refuse: true), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new SignalProbe(tenant, "committed", Refuse: false), ada, Ct)).IsSuccess);

        Assert.Equal("committed", await Next(watch));
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var listening = new NpgsqlCommand("select count(*) from pg_stat_activity where application_name = $1 and query = 'listen levee_signals'", connection)
        {
            Parameters = { new() { Value = name } },
        };
        Assert.Equal(1L, await listening.ExecuteScalarAsync(Ct));
        await watching.CancelAsync();
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_listener_of_its_own_idle_past_its_rechecks_keeps_its_backend_and_hears_the_next_commit()
    {
        var name = $"listener-{Guid.CreateVersion7():N}";
        var settings = Settings(postgres, [.. AppPooledElsewhere(), .. Listen()]);
        using var host = Build(settings, Development, _ => LeveeDataSource.Create(settings, Development, "listen", o => o.Builder = b => b.ConnectionStringBuilder.ApplicationName = name));
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var watch = await WatchAsync(host, tenant, ada, watching.Token);
        Assert.Equal("ready", await Next(watch));
        var backend = await ListenerAsync(name);

        await Task.Delay(TimeSpan.FromSeconds(3.5), Ct);
        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new SignalProbe(tenant, "after_idling", Refuse: false), ada, Ct)).IsSuccess);

        Assert.Equal("after_idling", await Next(watch));
        Assert.Equal(backend, await ListenerAsync(name));
        await watching.CancelAsync();
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_listener_whose_connection_keeps_alive_keeps_it_alive_while_it_waits_and_hears_what_commits_as_it_does()
    {
        var name = $"listener-{Guid.CreateVersion7():N}";
        var settings = Settings(postgres, [.. AppPooledElsewhere(), .. Listen()]);
        using var host = Build(settings, Development, _ => LeveeDataSource.Create(settings, Development, "listen", o => o.Builder = b =>
        {
            b.ConnectionStringBuilder.ApplicationName = name;
            b.ConnectionStringBuilder.KeepAlive = 1;
        }));
        var hub = host.Services.GetRequiredService<SignalHub<SampleDbContext>>();
        // A keepalive that takes its time, so a commit lands while it's on the server.
        hub.KeepAliveStatement = "select pg_sleep(2)";
        var (tenant, ada) = NewTenant();
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var watch = await WatchAsync(host, tenant, ada, watching.Token);
        Assert.Equal("ready", await Next(watch));

        await KeepingAlive().WaitAsync(TimeSpan.FromSeconds(15), Ct);
        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new SignalProbe(tenant, "kept_alive", Refuse: false), ada, Ct)).IsSuccess);

        Assert.Equal("kept_alive", await Next(watch));
        await watching.CancelAsync();

        // The listener's own backend running its keepalive: sent to the server, not counted.
        async Task KeepingAlive()
        {
            await using var connection = new NpgsqlConnection(postgres.App);
            await connection.OpenAsync(Ct);
            await using var running = new NpgsqlCommand("select count(*) from pg_stat_activity where application_name = $1 and state = 'active' and query = 'select pg_sleep(2)'", connection)
            {
                Parameters = { new() { Value = name } },
            };
            while ((long)(await running.ExecuteScalarAsync(Ct))! == 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);
            }
        }
    }

    /// <summary>
    /// A wait that misses the cancellation landing as it begins (Npgsql's, now and then) returns only once its time is up: a
    /// listener whose connection keeps alive still waits a second at a time, so its Host stops within one, not the keepalive's.
    /// </summary>
    [Fact]
    public async Task A_listener_whose_connection_keeps_alive_stops_within_a_second_when_its_wait_misses_the_cancellation()
    {
        var settings = Settings(postgres, [.. AppPooledElsewhere(), .. Listen()]);
        var host = Build(settings, Development, _ => LeveeDataSource.Create(settings, Development, "listen", o => o.Builder = b => b.ConnectionStringBuilder.KeepAlive = 300));
        var waits = new List<TimeSpan>();
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Services.GetRequiredService<SignalHub<SampleDbContext>>().Wait = async (_, timeout, _) =>
        {
            lock (waits)
            {
                waits.Add(timeout);
            }
            waiting.TrySetResult();
            await Task.Delay(timeout, CancellationToken.None);
            return false;
        };
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var watch = await WatchAsync(host, tenant, ada, watching.Token);
        Assert.Equal("ready", await Next(watch));
        await Within(waiting.Task, "the listener's first wait");

        // A wait that missed its cancellation ends only when its time is up: one the keepalive's length would hold the stop past the guard.
        await ReleaseAsync(watching, watch, host, stop: true);

        lock (waits)
        {
            Assert.NotEmpty(waits);
            Assert.All(waits, w => Assert.Equal(TimeSpan.FromSeconds(1), w));
        }
    }

    private async Task<int> ListenerAsync(string name)
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var listener = new NpgsqlCommand("select pid from pg_stat_activity where application_name = $1 and query = 'listen levee_signals'", connection)
        {
            Parameters = { new() { Value = name } },
        };
        return Assert.IsType<int>(await listener.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public Task A_listener_of_its_own_reads_again_when_its_connection_comes_back() => ReadsAgainAsync(started: false);

    [Fact]
    public Task A_started_host_whose_listener_came_back_stops_and_is_let_go() => ReadsAgainAsync(started: true);

    private async Task ReadsAgainAsync(bool started)
    {
        var name = $"listener-{Guid.CreateVersion7():N}";
        var settings = Settings(postgres, [.. AppPooledElsewhere(), .. Listen()]);
        var host = Build(settings, Development, _ => LeveeDataSource.Create(settings, Development, "listen", o => o.Builder = b => b.ConnectionStringBuilder.ApplicationName = name));
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        IAsyncEnumerator<string>? watch = null;
        Exception? failed = null;
        try
        {
            if (started)
            {
                await Within(host.StartAsync(Ct), "starting the Host");
            }
            var (tenant, ada) = NewTenant();
            watch = await Within(WatchAsync(host, tenant, ada, watching.Token), "opening the watch");
            Assert.Equal("ready", await Next(watch));

            await Within(postgres.ExecuteAsync($"select pg_terminate_backend(pid) from pg_stat_activity where application_name = '{name}' and query = 'listen levee_signals'"),
                "ending the listener's backend");

            Assert.True(await watch.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15), Ct));
            Assert.Equal("*", watch.Current);
        }
        catch (Exception e)
        {
            failed = e;
            throw;
        }
        finally
        {
            try
            {
                await ReleaseAsync(watching, watch, host, stop: started);
            }
            // A step that failed above is what the test reports, not a release that then fails behind it.
            catch (Exception) when (failed is not null)
            {
            }
        }
    }

    private static async Task ReleaseAsync(CancellationTokenSource watching, IAsyncEnumerator<string>? watch, IHost host, bool stop)
    {
        await Within(watching.CancelAsync(), "cancelling the watch");
        if (watch is not null)
        {
            await Within(watch.DisposeAsync().AsTask(), "letting the watch go");
        }
        if (stop)
        {
            await Within(host.StopAsync(CancellationToken.None), "stopping the Host");
        }
        await Within(((IAsyncDisposable)host).DisposeAsync().AsTask(), "letting the Host go");
    }

    /// <summary>
    /// <paramref name="step"/>, failed naming <paramref name="what"/> once it has taken 30 seconds: a step that never ends
    /// would otherwise hold the run until its hang timeout, naming only the test.
    /// </summary>
    private static async Task Within(Task step, string what)
    {
        if (await Task.WhenAny(step, Task.Delay(TimeSpan.FromSeconds(30), Ct)) != step)
        {
            Assert.Fail($"{what} didn't end in 30 seconds");
        }
        await step;
    }

    private static async Task<T> Within<T>(Task<T> step, string what)
    {
        await Within((Task)step, what);
        return await step;
    }

    [Fact]
    public async Task A_listener_handed_a_data_source_that_is_itself_a_transaction_pool_is_refused_at_start()
    {
        var settings = Settings(postgres, [.. Listen(), ("Postgres:Logins:listen:PoolMode", "Transaction")]);
        using var host = Build(settings, Development, _ => LeveeDataSource.Create(settings, Development, "listen"));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("Signals are listened for on the data source AddLeveePostgres<SampleDbContext> was handed to listen on, the listen login's", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_listener_on_the_pooled_logins_own_route_is_refused_and_one_as_another_user_on_the_same_address_starts()
    {
        var shared = Settings(postgres, [AppPooled, .. Listen()]);
        using var sharing = Build(shared, Development, _ => LeveeDataSource.Create(shared, Development, "listen"));
        var apart = Settings(postgres, [AppPooled, .. Listen("jobs")]);
        using var separate = Build(apart, Development, _ => LeveeDataSource.Create(apart, Development, "listen"));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => sharing.StartAsync(Ct));
        await separate.StartAsync(Ct);

        Assert.Contains("the data source AddLeveePostgres<SampleDbContext> was handed to listen on, the app login's", refused.Message, StringComparison.Ordinal);
        await separate.StopAsync(Ct);
    }

    [Fact]
    public async Task A_listener_whose_settings_are_missing_is_refused_at_start_and_a_watch_on_a_host_never_started_is_answered_it()
    {
        var settings = Settings(postgres);
        using var started = Build(settings, Development, _ => LeveeDataSource.Create(settings, Development, "listen"));
        using var never = Build(settings, Development, _ => LeveeDataSource.Create(settings, Development, "listen"));
        var (tenant, ada) = NewTenant();
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        watching.CancelAfter(TimeSpan.FromSeconds(10));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => started.StartAsync(Ct));
        var failed = await Assert.ThrowsAsync<OperationFailedException>(async () => await (await WatchAsync(never, tenant, ada, watching.Token)).MoveNextAsync());

        Assert.Contains("The database's settings for the login listen aren't what LeveeDataSource.Create needs", refused.Message, StringComparison.Ordinal);
        Assert.Contains("The database's settings for the login listen", Assert.IsType<InvalidOperationException>(failed.InnerException).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_listeners_pool_of_one_is_refused_and_an_unpooled_one_stays_ready_while_it_listens()
    {
        var settings = Settings(postgres, Listen());
        using var single = Build(settings, Development, _ => LeveeDataSource.Create(settings, Development, "listen", o => o.Builder = b => b.ConnectionStringBuilder.MaxPoolSize = 1));
        using var unpooled = Build(settings, Development, _ => LeveeDataSource.Create(settings, Development, "listen",
            o => o.Builder = b => (b.ConnectionStringBuilder.Pooling, b.ConnectionStringBuilder.MaxPoolSize) = (false, 1)));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => single.StartAsync(Ct));
        await unpooled.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var watch = await WatchAsync(unpooled, tenant, ada, watching.Token);
        Assert.Equal("ready", await Next(watch));
        var report = await unpooled.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Ct);

        Assert.Contains("The data source AddLeveePostgres<SampleDbContext> was handed to listen on pools 1 connection", refused.Message, StringComparison.Ordinal);
        Assert.Equal(HealthStatus.Healthy, report.Entries["Levee: SampleDbContext's signal listener"].Status);
        await watching.CancelAsync();
        await unpooled.StopAsync(Ct);
    }

    [Fact]
    public async Task A_listener_made_again_for_the_apps_login_under_a_ceiling_is_refused_as_a_second_data_source_of_it()
    {
        var settings = Settings(postgres, ("Postgres:Logins:app:MaxConnections", "3"));
        using var host = Build(settings, Development, _ => LeveeDataSource.Create(settings, Development, "app"));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("Postgres:Logins:app:MaxConnections holds the app login to 3 connections in this process, but 2 data sources", refused.Message, StringComparison.Ordinal);
        Assert.Contains("SampleDbContext's signal listener", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_listener_is_judged_for_tls_on_its_own_whatever_verifies_the_apps_route()
    {
        var settings = Settings(postgres, [("Postgres:SslMode", "Prefer"), .. Listen()]);
        using var host = Build(settings, Production, _ => LeveeDataSource.Create(settings, Production, "listen"), app: o => o.VerifiedElsewhere = "the pooler's sidecar verifies it");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("SampleDbContext's signal listener: SSL Mode=Prefer", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SampleDbContext, the app's role", refused.Message, StringComparison.Ordinal);
    }

    private (string, string?)[] JobsLogin(bool pooled) =>
        [("Postgres:Logins:jobs:Username", "jobs"), ("Postgres:Logins:jobs:Password", "jobs"), ("Postgres:Logins:jobs:PoolMode", pooled ? "Transaction" : null)];

    private Action<IServiceCollection> Works(IConfiguration settings, bool pollOnly = false, string queue = "default") => services =>
        services.AddLeveeOxbow(_ => LeveeDataSource.Create(settings, Development, "jobs"), o =>
        {
            o.Queues[queue] = new QueueOptions { MaxWorkers = 1 };
            o.PollOnly = pollOnly;
        }).AddLeveeJobs();

    [Fact]
    public async Task Oxbow_working_the_queue_on_a_transaction_pool_is_refused_unless_it_polls_only()
    {
        var settings = Settings(postgres, JobsLogin(pooled: true));
        using var listening = Build(settings, Development, more: Works(settings));
        using var polling = Build(settings, Development, more: Works(settings, pollOnly: true));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => listening.StartAsync(Ct));
        await polling.StartAsync(Ct);

        Assert.Contains("Oxbow works the queue on the jobs login's data source, which Postgres:Logins:jobs:PoolMode declares a pooler in transaction mode", refused.Message, StringComparison.Ordinal);
        Assert.Contains("o => o.PollOnly = true", refused.Message, StringComparison.Ordinal);
        await polling.StopAsync(Ct);
    }

    [Fact]
    public async Task A_process_that_only_enqueues_on_a_pooled_app_login_starts()
    {
        var settings = Settings(postgres, [.. AppPooledElsewhere(), .. Listen()]);
        using var host = Build(settings, Development, _ => LeveeDataSource.Create(settings, Development, "listen"),
            more: services => services.AddLeveeOxbow(null).AddLeveeJobs());

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_drain_on_a_transaction_pool_is_refused_where_its_queue_is_worked_and_not_where_another_is()
    {
        var settings = Settings(postgres, [.. JobsLogin(pooled: false), ("Postgres:Logins:drain:PoolMode", "Transaction")]);
        Func<IServiceProvider, NpgsqlDataSource> drain = _ => LeveeDataSource.Create(settings, Development, "drain");
        using var working = Build(settings, Development, more: Works(settings), drain: drain);
        using var elsewhere = Build(settings, Development, more: Works(settings, queue: "mail"), drain: drain);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => working.StartAsync(Ct));
        await elsewhere.StartAsync(Ct);

        Assert.Contains("'s data source is the drain login's, which Postgres:Logins:drain:PoolMode declares a pooler in transaction mode, and this process works the drain's queue",
            refused.Message, StringComparison.Ordinal);
        await elsewhere.StopAsync(Ct);
    }
}
