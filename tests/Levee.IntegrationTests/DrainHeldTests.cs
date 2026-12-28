using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>A job's handler waiting on a vendor, and a drain of what committed elsewhere meanwhile; and a drain whose installation isn't upgraded yet.</summary>
public sealed class DrainHeldTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly MeterWire _wire = new();

    public void Dispose() => _wire.Dispose();

    private IHost Build(string drain, RecordingDrain sink)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Events(e => e.Drain(drain, EventsFrom.Now, _ => sink, d => d.ConnectionString = postgres.Drain)));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddDataProtection();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o => o.Queues["default"] = new QueueOptions { MaxWorkers = 4 })
            .AddLeveeJobs().AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret);
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreOrRefuse>();
        builder.Services.AddLeveeProvider<MeterApi>(http => http.BaseAddress = new Uri("https://meter.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _wire);
        return builder.Build();
    }

    /// <summary>A run of the drain: the Host's periodic one may hold it, so this one waits its turn.</summary>
    private static async Task DrainAsync(IHost host, string name)
    {
        var drains = host.Services.GetRequiredService<DrainEventsWorker>();
        await StepHosts.EventuallyAsync(async () => await drains.RunAsync(name, Ct) is not null);
    }

    [Fact]
    public async Task A_drain_isnt_held_back_while_a_jobs_handler_waits_on_a_vendor_and_gets_the_jobs_write_once_it_commits()
    {
        var (sink, name) = (new RecordingDrain(), $"d{Guid.CreateVersion7():N}");
        using var host = Build(name, sink);
        await DrainAsync(host, name);
        var tenant = $"t{Guid.CreateVersion7():N}";
        var ada = new Member($"ada@{tenant}", tenant);
        var id = Guid.CreateVersion7();
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vendor = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Ends.InHandler[id] = async _ =>
        {
            waiting.TrySetResult();
            await vendor.Task.WaitAsync(Ct);
        };
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var job = await dispatcher.SendAsync(new EnqueueMessage(id, tenant, EndWork.Succeeds, 3, null), ada, Ct);
        Assert.True(job.IsSuccess);
        await host.StartAsync(Ct);
        try
        {
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            // The job's unit holds its attempt's lock, so it has a transaction id, older than anything committed from here.
            Assert.Equal(1, await postgres.CountAsync("select count(*) from pg_stat_activity where state = 'idle in transaction' and backend_xid is not null and usename = 'app'"));
            var other = $"t{Guid.CreateVersion7():N}";
            var note = Guid.CreateVersion7();
            Assert.True((await dispatcher.SendAsync(new CreateNote(note, other, "elsewhere"), new Member($"bo@{other}", other), Ct)).IsSuccess);

            await DrainAsync(host, name);

            var created = Assert.Single(sink.Events, e => e.Scope == other && e.Kind == "operation");
            Assert.Equal("notes.create", created.Operation);
            Assert.DoesNotContain(sink.Events, e => e.Scope == tenant && e.Operation == "probe.send_message");
            Assert.False(DrainLag.Of(name, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance).Held);

            vendor.TrySetResult();
            await StepHosts.EventuallyAsync(async () =>
                await postgres.CountAsync("select count(*) from oxbow_job where id = $1 and state = 'completed'", job.Value) == 1);
            await DrainAsync(host, name);

            // Read once it committed, though its transaction began before the note's: never skipped, and nothing sent twice.
            Assert.Single(sink.Events, e => e.Scope == tenant && e.Operation == "probe.send_message");
            Assert.Single(sink.Events, e => e.Scope == other && e.Kind == "operation");
        }
        finally
        {
            vendor.TrySetResult();
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task An_installation_not_yet_upgraded_drains_below_the_oldest_running_transaction_and_by_passes_once_it_is_without_granting_again()
    {
        var database = $"passes_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(database);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = database }.ConnectionString;
        // As 0.10.0 left it: no pass, and the drain's role granted then.
        await OwnerSetup.ExecuteAsync(owner, $"""
            drop trigger levee_event_cursor_passes on levee_event_cursor;
            drop function levee_event_cursor_passes();
            alter table levee_event_cursor drop column pass, drop column pass_txid, drop column pass_id, drop column pass_pending_txid, drop column pass_pending_id;
            {LeveeSchema.DrainGrants("drain")}
            """, Ct);
        var (sink, name) = (new RecordingDrain(), $"d{Guid.CreateVersion7():N}");
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Events(e => e.Drain(name, EventsFrom.Now, _ => sink,
            d => d.ConnectionString = new NpgsqlConnectionStringBuilder(postgres.Drain) { Database = database }.ConnectionString)));
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(null).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        using var host = builder.Build();
        var drains = host.Services.GetRequiredService<DrainEventsWorker>();
        await drains.RunAsync(name, Ct);

        async Task<string> HeldBackAsync()
        {
            var tenant = $"t{Guid.CreateVersion7():N}";
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync(Ct);
            await using var slow = await connection.BeginTransactionAsync(Ct);
            await using (var hold = new NpgsqlCommand("select pg_current_xact_id()", connection, slow))
            {
                await hold.ExecuteNonQueryAsync(Ct);
            }
            await OwnerSetup.ExecuteAsync(owner, $"begin; select set_config('levee.scope', '{tenant}', true); "
                + $"select levee_audit_write('{Guid.CreateVersion7()}', '{tenant}', 'ada@{tenant}', 'probe.fast', '{{}}'::jsonb); commit;", Ct);
            await drains.RunAsync(name, Ct);
            await slow.RollbackAsync(Ct);
            return tenant;
        }

        var before = await HeldBackAsync();
        Assert.DoesNotContain(sink.Events, e => e.Scope == before);
        Assert.True(DrainLag.Of(name, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance).Held);
        await drains.RunAsync(name, Ct);
        Assert.Single(sink.Events, e => e.Scope == before);

        await OwnerSetup.ExecuteAsync(owner, $"{PostgresFixture.SchemaUpgrade}\n{LeveeSchema.Modules(LeveeComposition.Modules)}", Ct);
        var after = await HeldBackAsync();

        Assert.Single(sink.Events, e => e.Scope == after);
        Assert.False(DrainLag.Of(name, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance).Held);
    }
}
