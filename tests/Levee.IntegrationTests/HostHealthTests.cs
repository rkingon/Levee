using System.Net;
using System.Net.Sockets;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// A Host's readiness, as each role it connects as finds the database now: failing as a role's connection goes, ready again as
/// it comes back, with no restart; the queue's grants as the jobs role holds them, its producers and leader as Oxbow reports them;
/// liveness never asking.
/// </summary>
public sealed class HostHealthTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Queue = "Levee: Oxbow's queue";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Started(WebApplication App, HttpClient Http, string Owner) : IAsyncDisposable
    {
        public HealthCheckService Checks => App.Services.GetRequiredService<HealthCheckService>();

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.StopAsync(CancellationToken.None);
            await App.DisposeAsync();
        }
    }

    /// <summary>A database of its own (Levee's schema, the sample's, Oxbow's where it's asked for, and the roles' grants), so what a test revokes is its alone.</summary>
    private async Task<(string App, string Jobs, string Owner)> DatabaseAsync(bool oxbow = true)
    {
        var name = $"health_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        if (oxbow)
        {
            await PostgresFixture.ExecuteOnAsync(owner, $"{OxbowSql.Sql}\n{LeveeSchema.ProcessJobTable()}\n{PostgresFixture.Grants}");
        }
        return (app, new NpgsqlConnectionStringBuilder(app) { Username = "jobs", Password = "jobs" }.ConnectionString, owner);
    }

    private static async Task<Started> StartAsync(string app, string owner, string? jobs = null, bool work = true, Action<IServiceCollection>? services = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        if (jobs is not null)
        {
            builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs), o =>
                {
                    if (work)
                    {
                        o.Queues["default"] = new QueueOptions { MaxWorkers = 1 };
                    }
                })
                .AddLeveeJobs();
            builder.Services.AddScoped<IJobPrincipals, RestoreMembers>();
        }
        services?.Invoke(builder.Services);
        var host = builder.Build();
        host.MapLeveeHealth().AllowAnonymous();
        await host.StartAsync(Ct);
        return new(host, new HttpClient(host.GetTestServer().CreateHandler()) { BaseAddress = new Uri("https://localhost/") }, owner);
    }

    private static async Task<(HttpStatusCode Status, string Body)> GetAsync(Started host, string path)
    {
        using var answered = await host.Http.GetAsync(path, Ct);
        return (answered.StatusCode, await answered.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>Probes until it answers <paramref name="status"/>: a pool finds its dead connections, and an elector its turn, as they're used.</summary>
    private static async Task<HealthReport> UntilAsync(Started host, HealthStatus status, string entry, TimeSpan? within = null)
    {
        var deadline = DateTime.UtcNow + (within ?? TimeSpan.FromSeconds(30));
        while (true)
        {
            var report = await host.Checks.CheckHealthAsync(Ct);
            if (report.Entries[entry].Status == status || DateTime.UtcNow > deadline)
            {
                Assert.Equal(status, report.Entries[entry].Status);
                return report;
            }
            await Task.Delay(200, Ct);
        }
    }

    private static Task OwnerAsync(Started host, string sql) => PostgresFixture.ExecuteOnAsync(host.Owner, sql);

    private static async Task<T> ScalarAsync<T>(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task Readiness_fails_while_the_apps_role_cant_reach_the_database_and_recovers_without_a_restart_while_liveness_never_asks()
    {
        var (app, _, owner) = await DatabaseAsync(oxbow: false);
        await using var forwarder = TcpForwarder.To(app);
        await using var host = await StartAsync(forwarder.Through(app), owner);

        Assert.Equal((HttpStatusCode.OK, "Healthy"), await GetAsync(host, "health/ready"));

        forwarder.Cut();
        await UntilAsync(host, HealthStatus.Unhealthy, "Levee: SampleDbContext, the app's role");
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "Unhealthy"), await GetAsync(host, "health/ready"));
        Assert.Equal((HttpStatusCode.OK, "Healthy"), await GetAsync(host, "health/live"));

        forwarder.Restore();
        await UntilAsync(host, HealthStatus.Healthy, "Levee: SampleDbContext, the app's role");
        Assert.Equal((HttpStatusCode.OK, "Healthy"), await GetAsync(host, "health/ready"));
    }

    [Fact]
    public async Task The_jobs_roles_connection_and_the_queue_it_works_fail_readiness_as_it_goes_and_recover_as_it_returns()
    {
        var (app, jobs, owner) = await DatabaseAsync();
        await using var forwarder = TcpForwarder.To(jobs);
        await using var host = await StartAsync(app, owner, forwarder.Through(jobs));
        await UntilAsync(host, HealthStatus.Healthy, Queue);

        forwarder.Cut();
        var down = await UntilAsync(host, HealthStatus.Unhealthy, Queue);
        Assert.Equal(HealthStatus.Unhealthy, down.Entries["Levee: Oxbow's data source, the jobs role's"].Status);
        Assert.Equal(HealthStatus.Healthy, down.Entries["Levee: SampleDbContext, the app's role"].Status);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "Unhealthy"), await GetAsync(host, "health/ready"));

        forwarder.Restore();
        await UntilAsync(host, HealthStatus.Healthy, Queue);
        Assert.Equal((HttpStatusCode.OK, "Healthy"), await GetAsync(host, "health/ready"));
    }

    [Fact]
    public async Task A_grant_a_producers_fetch_needs_revoked_as_it_runs_fails_readiness_with_the_leader_and_the_queue_row_fresh_and_its_return_recovers_it()
    {
        var (app, jobs, owner) = await DatabaseAsync();
        await using var host = await StartAsync(app, owner, jobs);
        await UntilAsync(host, HealthStatus.Healthy, Queue);

        await OwnerAsync(host, "revoke update on oxbow_rate_limit from jobs");
        var refused = await UntilAsync(host, HealthStatus.Unhealthy, Queue);
        Assert.Contains("UPDATE on public.oxbow_rate_limit", refused.Entries[Queue].Description, StringComparison.Ordinal);

        await OwnerAsync(host, "grant update on oxbow_rate_limit to jobs");
        await UntilAsync(host, HealthStatus.Healthy, Queue);
    }

    [Fact]
    public async Task The_worker_policy_gone_fails_readiness_and_the_grants_run_again_recover_it()
    {
        var (app, jobs, owner) = await DatabaseAsync();
        await using var host = await StartAsync(app, owner, jobs);
        await UntilAsync(host, HealthStatus.Healthy, Queue);

        await OwnerAsync(host, "drop policy levee_oxbow_worker on oxbow_job");
        var refused = await UntilAsync(host, HealthStatus.Unhealthy, Queue);
        Assert.StartsWith("No levee_oxbow_worker policy names the jobs role", refused.Entries[Queue].Description, StringComparison.Ordinal);

        await OwnerAsync(host, PostgresFixture.Grants);
        await UntilAsync(host, HealthStatus.Healthy, Queue);
    }

    private static void NoProcessing(IServiceCollection services) =>
        services.Remove(services.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.FullName == "Oxbow.Processing.OxbowHostedService"));

    private static async Task<OxbowProcessorStatus> StatusAsync(Started host) =>
        await host.App.Services.GetRequiredService<IOxbowProcessor>().GetStatusAsync(Ct);

    private static async Task LedAsync(params Started[] hosts)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        foreach (var host in hosts)
        {
            while ((await StatusAsync(host)).Leader != LeaderPresence.Present)
            {
                Assert.True(DateTime.UtcNow < deadline, "No leader was elected.");
                await Task.Delay(200, Ct);
            }
        }
    }

    [Fact]
    public async Task Two_replicas_working_one_queue_are_both_ready_the_follower_too()
    {
        var (app, jobs, owner) = await DatabaseAsync();
        await using var first = await StartAsync(app, owner, jobs);
        await using var second = await StartAsync(app, owner, jobs);
        await LedAsync(first, second);

        await UntilAsync(first, HealthStatus.Healthy, Queue);
        await UntilAsync(second, HealthStatus.Healthy, Queue);

        Assert.Equal(1L, await ScalarAsync<long>(owner, "select count(*) from oxbow_leader where expires_at > now()"));
    }

    [Fact]
    public async Task A_replica_whose_producers_stopped_is_unready_while_another_keeps_the_queues_row_fresh()
    {
        var (app, jobs, owner) = await DatabaseAsync();
        await using var stopping = await StartAsync(app, owner, jobs);
        await UntilAsync(stopping, HealthStatus.Healthy, Queue);
        // Oxbow's own stop, the Host's services kept, so the stopped replica still answers its probes.
        await stopping.App.Services.GetServices<IHostedService>().Single(s => s.GetType().FullName == "Oxbow.Processing.OxbowHostedService").StopAsync(Ct);
        await PostgresFixture.ExecuteOnAsync(owner, "update oxbow_queue set updated_at = now() - interval '1 hour' where name = 'default'");

        await using var working = await StartAsync(app, owner, jobs);
        await UntilAsync(working, HealthStatus.Healthy, Queue);

        Assert.True(await ScalarAsync<bool>(owner, "select updated_at > now() - interval '1 minute' from oxbow_queue where name = 'default'"));
        var stopped = (await stopping.Checks.CheckHealthAsync(Ct)).Entries[Queue];
        Assert.Equal(HealthStatus.Unhealthy, stopped.Status);
        Assert.Equal("Oxbow reports this process's producers for default stopped: the Host, or Oxbow, has been asked to stop.", stopped.Description);
    }

    [Fact]
    public async Task A_host_that_starts_stopping_is_unready_at_once()
    {
        var (app, jobs, owner) = await DatabaseAsync();
        await using var host = await StartAsync(app, owner, jobs);
        await UntilAsync(host, HealthStatus.Healthy, Queue);

        // Started without RunAsync, the host only signals its stop, and its services still answer.
        host.App.Lifetime.StopApplication();

        Assert.Equal(HealthStatus.Unhealthy, (await host.Checks.CheckHealthAsync(Ct)).Entries[Queue].Status);
    }

    [Fact]
    public async Task Losing_the_queues_leader_is_degraded_and_readiness_recovers_when_Oxbow_reports_it_present_again()
    {
        var (app, jobs, owner) = await DatabaseAsync();
        await using var host = await StartAsync(app, owner, jobs);
        await LedAsync(host);
        await UntilAsync(host, HealthStatus.Healthy, Queue);

        // A SHARE lock blocks every election and renewal, while the lease stays readable.
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await using (var locking = new NpgsqlCommand("lock table oxbow_leader in share mode", connection, transaction))
            {
                await locking.ExecuteNonQueryAsync(Ct);
            }

            await UntilAsync(host, HealthStatus.Degraded, Queue, TimeSpan.FromSeconds(60));
            Assert.Equal((HttpStatusCode.OK, "Degraded"), await GetAsync(host, "health/ready"));

            await transaction.RollbackAsync(Ct);
        }

        await LedAsync(host);
        await UntilAsync(host, HealthStatus.Healthy, Queue);
    }

    [Fact]
    public async Task Producers_of_a_processor_never_launched_are_unready()
    {
        var (app, jobs, owner) = await DatabaseAsync();
        await using var host = await StartAsync(app, owner, jobs, services: NoProcessing);

        var starting = (await host.Checks.CheckHealthAsync(Ct)).Entries[Queue];

        Assert.Equal(HealthStatus.Unhealthy, starting.Status);
        Assert.StartsWith("This process's producers for default aren't fetching yet", starting.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_faulted_producer_is_judged_before_a_stopped_or_starting_one_or_the_leader_and_carries_its_fault()
    {
        var (app, jobs, owner) = await DatabaseAsync();
        var fault = new InvalidOperationException("the fetch loop ended");
        await using var host = await StartAsync(app, owner, jobs, services: s => s.Replace(ServiceDescriptor.Singleton<IOxbowProcessor>(new Reported(new OxbowProcessorStatus(
            [
                new ProducerStatus("a", ProducerState.Starting),
                new ProducerStatus("b", ProducerState.Faulted, fault),
                new ProducerStatus("c", ProducerState.Stopped),
                new ProducerStatus("d", ProducerState.Faulted, new TimeoutException()),
            ], LeaderPresence.Absent)))));

        var faulted = (await host.Checks.CheckHealthAsync(Ct)).Entries[Queue];

        Assert.Equal(HealthStatus.Unhealthy, faulted.Status);
        Assert.Equal("This process's producers for b, d have faulted (the first, b, on InvalidOperationException): they fetch no more until the process restarts.", faulted.Description);
        Assert.Same(fault, faulted.Exception);
    }

    [Fact]
    public async Task Running_producers_with_the_leader_absent_are_degraded_and_with_it_unknown_healthy()
    {
        var (app, jobs, owner) = await DatabaseAsync();
        var reported = new Reported(new OxbowProcessorStatus([new ProducerStatus("default", ProducerState.Running)], LeaderPresence.Absent));
        await using var host = await StartAsync(app, owner, jobs, services: s => s.Replace(ServiceDescriptor.Singleton<IOxbowProcessor>(reported)));

        Assert.Equal(HealthStatus.Degraded, (await host.Checks.CheckHealthAsync(Ct)).Entries[Queue].Status);
        reported.Status = reported.Status with { Leader = LeaderPresence.Unknown };
        Assert.Equal(HealthStatus.Healthy, (await host.Checks.CheckHealthAsync(Ct)).Entries[Queue].Status);
    }

    [Fact]
    public async Task A_stopped_producer_is_judged_before_a_starting_one_naming_every_queue_stopped()
    {
        var (app, jobs, owner) = await DatabaseAsync();
        await using var host = await StartAsync(app, owner, jobs, services: s => s.Replace(ServiceDescriptor.Singleton<IOxbowProcessor>(new Reported(new OxbowProcessorStatus(
            [
                new ProducerStatus("a", ProducerState.Starting),
                new ProducerStatus("b", ProducerState.Stopped),
                new ProducerStatus("c", ProducerState.Running),
                new ProducerStatus("d", ProducerState.Stopped),
            ], LeaderPresence.Present)))));

        var stopped = (await host.Checks.CheckHealthAsync(Ct)).Entries[Queue];

        Assert.Equal(HealthStatus.Unhealthy, stopped.Status);
        Assert.StartsWith("Oxbow reports this process's producers for b, d stopped", stopped.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_revoked_grant_is_named_without_asking_oxbow_and_oxbows_status_unread_is_the_queue_not_reached()
    {
        var (app, jobs, owner) = await DatabaseAsync();
        var failure = new NpgsqlException("the leader's table isn't read");
        var reported = new Reported(new OxbowProcessorStatus([], LeaderPresence.Present)) { Failure = failure };
        await using var host = await StartAsync(app, owner, jobs, services: s => s.Replace(ServiceDescriptor.Singleton<IOxbowProcessor>(reported)));

        await OwnerAsync(host, "revoke select on oxbow_leader from jobs");
        var refused = (await host.Checks.CheckHealthAsync(Ct)).Entries[Queue];
        Assert.Equal(HealthStatus.Unhealthy, refused.Status);
        Assert.Contains("SELECT on public.oxbow_leader", refused.Description, StringComparison.Ordinal);
        Assert.Equal(0, reported.Asked);

        await OwnerAsync(host, "grant select on oxbow_leader to jobs");
        var unread = (await host.Checks.CheckHealthAsync(Ct)).Entries[Queue];
        Assert.Equal(HealthStatus.Unhealthy, unread.Status);
        Assert.Equal("Oxbow's queue isn't reached as the jobs role (NpgsqlException).", unread.Description);
        Assert.Same(failure, unread.Exception);
    }

    private sealed class Reported(OxbowProcessorStatus status) : IOxbowProcessor
    {
        public OxbowProcessorStatus Status { get; set; } = status;

        public Exception? Failure { get; init; }

        public int Asked { get; private set; }

        public ValueTask<OxbowProcessorStatus> GetStatusAsync(CancellationToken cancellationToken = default)
        {
            Asked++;
            return Failure is null ? ValueTask.FromResult(Status) : ValueTask.FromException<OxbowProcessorStatus>(Failure);
        }
    }

    [Fact]
    public async Task A_process_that_only_enqueues_has_no_queue_check_and_its_role_is_probed_as_any_other()
    {
        var (app, _, owner) = await DatabaseAsync();
        await using var host = await StartAsync(app, owner, services: s => s.AddLeveeOxbow(null).AddLeveeJobs());

        var report = await host.Checks.CheckHealthAsync(Ct);

        Assert.DoesNotContain(Queue, report.Entries.Keys);
        Assert.Equal(HealthStatus.Healthy, report.Entries["Levee: Oxbow's data source, the app's role's"].Status);
    }

    [Fact]
    public async Task An_apps_own_check_runs_in_readiness_not_liveness_and_a_name_it_shares_with_levees_is_kept_as_the_apps()
    {
        var (app, _, owner) = await DatabaseAsync(oxbow: false);
        await using var host = await StartAsync(app, owner, services: s =>
        {
            s.AddHealthChecks().AddCheck("Levee: SampleDbContext, the app's role", () => HealthCheckResult.Unhealthy("the app's own"));
            // An app's own endpoint's options, set for every MapHealthChecks that names none: readiness names its own.
            s.Configure<Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions>(o =>
            {
                o.Predicate = _ => false;
                o.ResponseWriter = (http, report) => http.Response.WriteAsync(string.Join(", ", report.Entries.Keys));
            });
        });

        var report = await host.Checks.CheckHealthAsync(Ct);

        Assert.Equal("the app's own", report.Entries["Levee: SampleDbContext, the app's role"].Description);
        Assert.Equal(HealthStatus.Healthy, report.Entries["Levee: SampleDbContext, the app's role (2)"].Status);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "Unhealthy"), await GetAsync(host, "health/ready"));
        Assert.Equal((HttpStatusCode.OK, "Healthy"), await GetAsync(host, "health/live"));
    }

    [Fact]
    public async Task Probes_answer_anonymously_under_a_fallback_policy_and_a_host_that_protects_them_is_obeyed()
    {
        var (app, _, owner) = await DatabaseAsync(oxbow: false);
        foreach (var anonymous in new[] { true, false })
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            // Development validates every registration as it builds, and this assembly registers the probes of every test.
            builder.Host.UseDefaultServiceProvider(o => (o.ValidateOnBuild, o.ValidateScopes) = (false, false));
            builder.WebHost.UseTestServer();
            builder.Configuration["Sample:BannedWords"] = "none";
            builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
            builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<SampleDbContext>();
            builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
            builder.Services.AddAuthentication(LeveeDevelopmentAuthentication.Scheme).AddLeveeDevelopment();
            builder.Services.AddAuthorization(o => o.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
            await using var host = builder.Build();
            host.UseAuthentication();
            host.UseAuthorization();
            var health = host.MapLeveeHealth();
            if (anonymous)
            {
                health.AllowAnonymous();
            }
            await host.StartAsync(Ct);
            using var http = new HttpClient(host.GetTestServer().CreateHandler()) { BaseAddress = new Uri("https://localhost/") };

            using var answered = await http.GetAsync("health/ready", Ct);

            Assert.Equal(anonymous ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, answered.StatusCode);
            Assert.Equal(anonymous ? "Healthy" : "", await answered.Content.ReadAsStringAsync(Ct));
            if (anonymous)
            {
                Assert.True(answered.Headers.CacheControl?.NoStore, "A probe's answer is never cached.");
            }
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task Sign_ins_sweep_ending_no_turn_for_two_periods_past_the_start_is_degraded_a_skip_is_a_turn_and_only_a_sweep_clears_a_failure()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var started = new HostStarted();
        started.Mark(time.GetUtcNow());
        var turns = new Levee.Identity.SweepTurns();
        var check = new Levee.Identity.SweepCheck(turns, started, time);
        async Task<HealthStatus> Status() => (await check.CheckHealthAsync(new HealthCheckContext(), Ct)).Status;

        time.Advance(TimeSpan.FromMinutes(19));
        Assert.Equal(HealthStatus.Healthy, await Status());
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(HealthStatus.Degraded, await Status());
        turns.Returned(time.GetUtcNow(), swept: false);
        Assert.Equal(HealthStatus.Healthy, await Status());
        turns.Failed(time.GetUtcNow());
        Assert.Equal(HealthStatus.Degraded, await Status());
        turns.Returned(time.GetUtcNow(), swept: false);
        Assert.Equal(HealthStatus.Degraded, await Status());
        turns.Returned(time.GetUtcNow(), swept: true);
        Assert.Equal(HealthStatus.Healthy, await Status());
    }
}

/// <summary>
/// The database's port, forwarded: cut, every connection through it is dropped and every new one refused, as a network
/// partition would; restored, it forwards again. The TLS inside is the server's own, so nothing about verification changes.
/// </summary>
internal sealed class TcpForwarder : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    private readonly CancellationTokenSource _stopping = new();

    private readonly List<TcpClient> _open = [];

    private readonly Lock _gate = new();

    private readonly string _host;

    private readonly int _port;

    private volatile bool _cut;

    private TcpForwarder(string host, int port)
    {
        (_host, _port) = (host, port);
        _listener.Start();
        _ = AcceptAsync();
    }

    public static TcpForwarder To(string connectionString)
    {
        var target = new NpgsqlConnectionStringBuilder(connectionString);
        return new(target.Host!, target.Port);
    }

    /// <summary><paramref name="connectionString"/> through this forwarder: its host's name kept, which its certificate is verified against.</summary>
    public string Through(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Port = ((IPEndPoint)_listener.LocalEndpoint).Port, Host = "localhost" }.ConnectionString;

    public void Cut()
    {
        _cut = true;
        lock (_gate)
        {
            foreach (var client in _open)
            {
                client.Client?.Close(0);
            }
            _open.Clear();
        }
    }

    public void Restore() => _cut = false;

    private async Task AcceptAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            TcpClient inbound;
            try
            {
                inbound = await _listener.AcceptTcpClientAsync(_stopping.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }
            if (_cut)
            {
                inbound.Client.Close(0);
                continue;
            }
            _ = PipeAsync(inbound);
        }
    }

    private async Task PipeAsync(TcpClient inbound)
    {
        using var outbound = new TcpClient();
        try
        {
            await outbound.ConnectAsync(_host, _port, _stopping.Token);
            lock (_gate)
            {
                _open.Add(inbound);
                _open.Add(outbound);
            }
            await using var a = inbound.GetStream();
            await using var b = outbound.GetStream();
            await Task.WhenAny(a.CopyToAsync(b, _stopping.Token), b.CopyToAsync(a, _stopping.Token));
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            lock (_gate)
            {
                _open.Remove(inbound);
                _open.Remove(outbound);
            }
            inbound.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _listener.Stop();
        Cut();
        _stopping.Dispose();
    }
}
