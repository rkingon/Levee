using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// An adapter's usage reports as the app's own role: a recorded meter's committed beside its operation, whatever that comes
/// to, and read back held to the scope and the holder that reported it; a step's held to its run; each observed under its call.
/// </summary>
public sealed class UsageTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // One per database, never disposed with a Host: EF builds a service provider per data source, and a process holds twenty.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, NpgsqlDataSource> Sources = new();

    private IHost Build(bool work = false, (string Name, IEventDrain Drain)? drain = null, bool recorded = true)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(Sources.GetOrAdd(postgres.App, NpgsqlDataSource.Create));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, drain is { } d ? o => o.Events(e => e.Drain(d.Name, EventsFrom.Now, _ => d.Drain, x => x.ConnectionString = postgres.Drain)) : null);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddSingleton(new MeterDeclaration("probe.usage.tokens", "{token}", false, nameof(UsageMeter)));
        if (recorded)
        {
            builder.Services.AddSingleton(new MeterDeclaration("probe.usage.cost", "USD", true, nameof(UsageMeter)));
        }
        builder.Services.AddDataProtection();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
        {
            if (work)
            {
                o.Queues["default"] = new QueueOptions { MaxWorkers = 2 };
            }
        }).AddLeveeJobs();
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreOrRefuse>();
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private Task<string> RowsAsync(string tenant) => postgres.TextAsync(
        "select coalesce(string_agg(concat_ws('|', meter, unit, quantity::text, operation, subject, coalesce(holder, '-')), ';' order by at, id), '') from levee_usage where scope = $1",
        tenant);

    [Fact]
    public async Task A_recorded_report_commits_beside_its_operation_and_stays_when_the_operation_rolls_back()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var note = Guid.CreateVersion7();

        var refused = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReportUsageThenRefuse(tenant, note, 0.041m), ada, Ct);

        Assert.Equal("probe.refused", refused.Error?.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where id = $1", note));
        Assert.Equal($"probe.usage.cost|USD|0.041|probe.usage_then_refuse|{ada.Subject}|-", await RowsAsync(tenant));
    }

    [Fact]
    public async Task An_observed_meter_writes_nothing()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();

        var reported = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReportProbeUsage(tenant, "probe.usage.tokens", 12_400m), ada, Ct);

        Assert.True(reported.IsSuccess, reported.Error?.Code);
        Assert.Equal("", await RowsAsync(tenant));
    }

    [Fact]
    public async Task Each_tenant_reads_its_own_reports_an_unscoped_operation_its_own_and_the_platform_every_one()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var (globex, bob) = NewTenant();
        var system = new SystemPrincipal("usage-reader");
        await dispatcher.SendAsync(new ReportProbeUsage(acme, "probe.usage.cost", 1.5m), ada, Ct);
        await dispatcher.SendAsync(new ReportProbeUsage(acme, "probe.usage.cost", 2.25m), ada, Ct);
        await dispatcher.SendAsync(new ReportProbeUsage(globex, "probe.usage.cost", 7m), bob, Ct);
        await dispatcher.SendAsync(new ReportUnscopedUsage(3m), system, Ct);
        await dispatcher.SendAsync(new ReportUsageAcross(4m), system, Ct);

        var acmes = (await dispatcher.SendAsync(new ListUsage(acme), ada, Ct)).Value;
        var globexs = (await dispatcher.SendAsync(new ListUsage(globex), bob, Ct)).Value;
        var unscoped = (await dispatcher.SendAsync(new ListUnscopedUsage(), system, Ct)).Value;
        var every = (await dispatcher.SendAsync(new ListEveryUsage(), system, Ct)).Value;

        Assert.Equal([(acme, 1.5m), (acme, 2.25m)], acmes.Records.Select(r => (r.Scope!, r.Quantity)));
        Assert.Equal([new UsageSum(acme, null, "probe.usage.cost", "USD", 3.75m, 2)], acmes.Totals);
        Assert.Equal([new UsageSum(globex, null, "probe.usage.cost", "USD", 7m, 1)], globexs.Totals);
        Assert.All(unscoped.Records, r => Assert.Equal("", r.Scope));
        Assert.Contains(unscoped.Records, r => r.Quantity == 3m && r.Operation == "probe.usage_report_unscoped");
        Assert.Contains(every.Totals, t => t == new UsageSum(acme, null, "probe.usage.cost", "USD", 3.75m, 2));
        Assert.Contains(every.Totals, t => t == new UsageSum(globex, null, "probe.usage.cost", "USD", 7m, 1));
        Assert.Contains(every.Records, r => r.Scope is null && r.Quantity == 4m);
        Assert.Contains(every.Records, r => r.Scope == "" && r.Quantity == 3m);
    }

    /// <summary>
    /// A held call reads its holder's reports and those no holder's call made, a read reaching every holder reads all; each says
    /// whose it is, and summed by holder they're a line per holder, those no holder held on one line.
    /// </summary>
    [Fact]
    public async Task A_holders_reports_are_its_own_and_a_sibling_holder_never_reads_them()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var one = new TenantAgent($"agent-1@{tenant}", tenant, "agent:1");
        var two = new TenantAgent($"agent-2@{tenant}", tenant, "agent:2");
        await dispatcher.SendAsync(new ReportProbeUsage(tenant, "probe.usage.cost", 1m), one, Ct);
        await dispatcher.SendAsync(new ReportProbeUsage(tenant, "probe.usage.cost", 2m), two, Ct);
        await dispatcher.SendAsync(new ReportProbeUsage(tenant, "probe.usage.cost", 4m), ada, Ct);
        var acrossHolders = await dispatcher.SendAsync(new ReportEveryHoldersUsage(tenant, 8m), ada, Ct);

        var ones = (await dispatcher.SendAsync(new ListUsage(tenant), one, Ct)).Value;
        var twos = (await dispatcher.SendAsync(new ListUsage(tenant), two, Ct)).Value;
        var unheld = (await dispatcher.SendAsync(new ListUsage(tenant), ada, Ct)).Value;
        var everyHolder = (await dispatcher.SendAsync(new ListEveryHoldersUsage(tenant), ada, Ct)).Value;

        Assert.True(acrossHolders.IsSuccess, acrossHolders.Error?.Code);
        Assert.Equal([1m, 4m], ones.Records.Select(r => r.Quantity));
        Assert.Equal(5m, Assert.Single(ones.Totals).Quantity);
        Assert.Equal([2m, 4m], twos.Records.Select(r => r.Quantity));
        Assert.Equal([4m], unheld.Records.Select(r => r.Quantity));
        Assert.Equal(15m, Assert.Single(everyHolder.Totals).Quantity);
        Assert.Equal(("agent:1", "app", one.Subject, "user"), ones.Records[0] is var own ? (own.Holder, own.Entry, own.Subject, own.SubjectKind) : default);
        Assert.Equal([("agent:1", 1m), ("agent:2", 2m), (null, 4m), (null, 8m)], everyHolder.Records.Select(r => (r.Holder, r.Quantity)).OrderBy(r => r.Quantity));
        Assert.Equal([new UsageSum(tenant, null, "probe.usage.cost", "USD", 12m, 2), new UsageSum(tenant, "agent:1", "probe.usage.cost", "USD", 1m, 1),
            new UsageSum(tenant, "agent:2", "probe.usage.cost", "USD", 2m, 1)], everyHolder.ByHolder);
        Assert.Equal([new UsageSum(tenant, null, "probe.usage.cost", "USD", 4m, 1), new UsageSum(tenant, "agent:1", "probe.usage.cost", "USD", 1m, 1)], ones.ByHolder);
        Assert.All(ones.Totals, t => Assert.Null(t.Holder));
    }

    [Fact]
    public async Task A_kept_read_of_the_reports_is_answered_afresh_once_another_report_commits()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        await dispatcher.SendAsync(new ReportProbeUsage(tenant, "probe.usage.cost", 1m), ada, Ct);

        var first = (await dispatcher.SendAsync(new ListUsageKept(tenant), ada, Ct)).Value;
        await dispatcher.SendAsync(new ReportProbeUsage(tenant, "probe.usage.cost", 2m), ada, Ct);
        var second = (await dispatcher.SendAsync(new ListUsageKept(tenant), ada, Ct)).Value;

        Assert.Equal((1, 2), (first.Records.Count, second.Records.Count));
    }

    [Fact]
    public async Task A_total_a_decimal_cant_hold_exactly_is_refused_never_rounded()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        await postgres.ExecuteAsync($"""
            begin;
            select set_config('levee.platform', 'on', true);
            insert into levee_usage (id, at, scope, subject, subject_kind, operation, entry, meter, unit, quantity) values
              (gen_random_uuid(), now(), '{tenant}', 'ada', 'user', 'probe.usage_report', 'app', 'probe.usage.cost', 'USD', 10),
              (gen_random_uuid(), now(), '{tenant}', 'ada', 'user', 'probe.usage_report', 'app', 'probe.usage.cost', 'USD', 0.0000000000000000000000000001);
            commit;
            """);

        try
        {
            var read = await dispatcher.SendAsync(new ListUsage(tenant), ada, Ct);

            Assert.Equal(LeveeErrors.Internal, read.Error?.Code);
        }
        finally
        {
            // The platform's reads in this class sum every tenant's.
            await postgres.ExecuteAsync($"delete from levee_usage where scope = '{tenant}'");
        }
    }

    [Fact]
    public async Task A_process_steps_and_long_steps_reports_are_its_own_recorded_under_its_run()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        await dispatcher.SendAsync(new StartUsageRun(Guid.CreateVersion7(), tenant, UsageWork.Step, 0.5m), ada, Ct);
        await dispatcher.SendAsync(new StartUsageRun(Guid.CreateVersion7(), tenant, UsageWork.LongStep, 0.25m), ada, Ct);
        await StepHosts.EventuallyAsync(async () => await postgres.CountAsync("select count(*) from levee_usage where scope = $1", tenant) == 2);

        Assert.Equal($"probe.usage.cost|USD|0.25|{nameof(UsageRun)}|{ada.Subject}|-;probe.usage.cost|USD|0.5|{nameof(UsageRun)}|{ada.Subject}|-",
            string.Join(';', (await RowsAsync(tenant)).Split(';').Order(StringComparer.Ordinal)));
        await host.StopAsync(Ct);
    }

    /// <summary>A rescuer took the run while its long step was about to report: nothing is recorded.</summary>
    [Fact]
    public async Task A_long_steps_report_from_a_superseded_attempt_is_never_recorded()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (tenant, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        var held = UsageCli.Held[id] = (new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously));

        var job = (await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartUsageRun(id, tenant, UsageWork.LongStep, 1m), ada, Ct)).Value;
        await held.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await postgres.ExecuteAsync($"update oxbow_job set attempted_at = attempted_at + interval '1 second' where id = {job}");
        held.Go.TrySetResult();

        await StepHosts.EventuallyAsync(() => Task.FromResult(UsageCli.Thrown.ContainsKey(id)));
        Assert.IsType<AttemptSuperseded>(UsageCli.Thrown[id]);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_usage where scope = $1", tenant));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task An_observed_report_reaches_a_drain_under_the_call_that_made_it()
    {
        var drain = new RecordingDrain();
        var name = $"d{Guid.CreateVersion7():N}";
        using var host = Build(drain: (name, drain));
        var (tenant, ada) = NewTenant();

        await host.Services.GetRequiredService<Dispatcher>().SendFromClientAsync(Entry.Http, "probe.usage_report",
            System.Text.Json.JsonSerializer.SerializeToElement(new ReportProbeUsage(tenant, "probe.usage.tokens", 900m), LeveeJson.Options), ada, Ct);
        await host.Services.GetServices<IHostedService>().OfType<ObservedDelivery>().Single(d => d.Drain == name)
            .PassAsync(host.Services.GetRequiredService<ObservedEvents>().Of(name), Ct);

        var report = Assert.Single(drain.Events, e => e.Kind == "usage" && e.Scope == tenant);
        Assert.Equal(("probe.usage.tokens", "observed", "probe.usage_report", ada.Subject, "user", "http"),
            (report.Event, report.Source, report.Operation, report.Subject, report.SubjectKind, report.Entry));
        Assert.Equal(new ProductEventUsage("probe.usage.tokens", "{token}", 900m), report.Usage);
    }

    /// <summary>Readiness says the store isn't recording a recorded meter's reports until one is recorded again; Degraded, never Unhealthy.</summary>
    [Fact]
    public async Task A_recorded_meters_store_failing_degrades_readiness_until_a_report_is_recorded()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var health = host.Services.GetRequiredService<HealthCheckService>();
        async Task<HealthReportEntry> CheckAsync() => (await health.CheckHealthAsync(r => r.Name == "Levee: recorded usage", Ct)).Entries.Single().Value;

        var before = await CheckAsync();
        host.Services.GetRequiredService<UsageRecording>().Failed(DateTimeOffset.UtcNow.AddSeconds(-1), "probe.usage.cost", LeveeErrors.StoreUnavailable);
        var failing = await CheckAsync();
        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReportProbeUsage(tenant, "probe.usage.cost", 1m), ada, Ct);
        var after = await CheckAsync();

        Assert.Equal((HealthStatus.Healthy, HealthStatus.Degraded, HealthStatus.Healthy), (before.Status, failing.Status, after.Status));
        Assert.StartsWith("The meter probe.usage.cost's report couldn't be recorded at", failing.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_declaring_only_observed_meters_has_no_readiness_check_of_them()
    {
        using var host = Build(recorded: false);

        var report = await host.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(r => r.Name.StartsWith("Levee:", StringComparison.Ordinal), Ct);

        Assert.DoesNotContain("Levee: recorded usage", report.Entries.Keys);
        Assert.NotEmpty(report.Entries);
    }

    [Fact]
    public async Task A_usage_report_alone_keeps_its_partition_from_being_founded_again()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReportProbeUsage(tenant, "probe.usage.cost", 1m), ada, Ct);

        Assert.Equal("true", await postgres.TextAsync("select levee_partition_written($1)::text", tenant));
        Assert.Equal("false", await postgres.TextAsync("select levee_partition_written($1)::text", $"t{Guid.CreateVersion7():N}"));
    }

    /// <summary>
    /// The runtime role reads the reports and adds one only through Levee's writer, in its own scope; written again under its id,
    /// it's answered as the same report, and refused as any other.
    /// </summary>
    [Fact]
    public async Task The_runtime_role_adds_a_report_only_through_its_writer_once_under_its_id()
    {
        foreach (var privilege in new[] { "insert", "update", "delete", "truncate" })
        {
            Assert.Equal("False", await postgres.TextAsync("select has_table_privilege('app', 'public.levee_usage', $1)", privilege));
        }
        Assert.Equal("True", await postgres.TextAsync("select has_table_privilege('app', 'public.levee_usage', 'select')"));
        var (tenant, _) = NewTenant();
        var id = Guid.CreateVersion7();
        async Task<object?> AsAppAsync(string sql)
        {
            await using var app = new NpgsqlConnection(postgres.App);
            await app.OpenAsync(Ct);
            await using var tx = await app.BeginTransactionAsync(Ct);
            await using var scoped = new NpgsqlCommand($"select set_config('levee.scope', '{tenant}', true)", app, tx);
            await scoped.ExecuteNonQueryAsync(Ct);
            await using var command = new NpgsqlCommand(sql, app, tx);
            var answered = await command.ExecuteScalarAsync(Ct);
            await tx.CommitAsync(Ct);
            return answered;
        }
        var write = $"select levee_usage_record('{id}', '{tenant}', 'ada', 'user', 'probe.usage_report', 'app', 'probe.usage.cost', 'USD', 1.5)";

        Assert.Equal(id, await AsAppAsync(write));
        Assert.Equal(id, await AsAppAsync(write));
        var other = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(write.Replace("1.5)", "2)", StringComparison.Ordinal)));
        var otherEntry = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(write.Replace("'app'", "'job'", StringComparison.Ordinal)));
        var otherKind = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(write.Replace("'user'", "'system'", StringComparison.Ordinal)));
        var elsewhere = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(write.Replace($"', '{tenant}', 'ada'", "', 'someone-else', 'ada'", StringComparison.Ordinal)));
        var direct = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(
            $"insert into levee_usage (id, at, scope, subject, subject_kind, operation, entry, meter, unit, quantity) values (gen_random_uuid(), now(), '{tenant}', 'ada', 'user', 'x', 'app', 'probe.usage.cost', 'USD', 1)"));

        Assert.All([other, otherEntry, otherKind, elsewhere, direct], e => Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, e.SqlState));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_usage where scope = $1", tenant));
    }
}
