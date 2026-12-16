using System.Collections.Concurrent;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>
/// A dev trace against Postgres, as the app's role: the statements Npgsql runs for EF and for Levee itself, read from its own
/// spans, each naming the role it ran as; a job's enqueuer named in its row (<c>levee:call</c>) and each attempt linked to it.
/// </summary>
public sealed class DevTraceTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_writes_statements_are_its_own_EFs_and_Levees_alike_every_literal_stripped()
    {
        var tenant = $"t{Guid.NewGuid():N}";
        using var sink = new TraceSink();
        using var host = Build(sink, work: false);
        var note = new CreateNote(Guid.CreateVersion7(), tenant, "private_sentinel");

        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(note, new Member($"ada@{tenant}", tenant), Ct)).IsSuccess);

        var trace = Assert.Single(sink.Traces, t => t.Operation == "notes.create");
        Assert.NotEmpty(trace.Sql);
        Assert.All(trace.Sql, s => Assert.DoesNotContain("private_sentinel", s.Text ?? "", StringComparison.Ordinal));
        Assert.All(trace.Sql, s => Assert.DoesNotContain(tenant, s.Text ?? "", StringComparison.Ordinal));
        Assert.Contains(trace.Sql, s => s.Text?.Contains("insert", StringComparison.OrdinalIgnoreCase) == true);
        Assert.Contains(trace.Sql, s => s.Text?.Contains("commit", StringComparison.OrdinalIgnoreCase) == true);
        // The commit is the transaction's, from its opening, so it's ordered where the transaction began.
        Assert.Contains(trace.Steps, s => s.Name == DevStepName.Commit && s.Detail == "committed");
    }

    [Fact]
    public async Task Each_statement_names_the_login_it_ran_as_whatever_name_the_app_gives_its_data_source_and_from_any_host_of_a_list()
    {
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner);
        // A host list: Npgsql keeps a pool for each host, each named for its own.
        var settings = Settings(("Postgres:Logins:jobs:Host", $"{owner.Host},{owner.Host}"));
        // A name that reads as another login's connection string: the login is the one the connection signs in as.
        await using var app = LeveeDataSource.Create(settings, Development, "app", o => o.Builder = b => b.Name = "Host=db;Username=reporting");
        await using var jobs = LeveeDataSource.Create(settings, Development, "jobs");
        using var sink = new TraceSink();

        var capture = DevCapture.Run(sink, DevCallKind.Operation, "probe.roles", "app", null, null, DateTimeOffset.UtcNow)!;
        using (DevCapture.Enter(capture))
        {
            foreach (var source in new[] { app, jobs, app })
            {
                await using var command = source.CreateCommand("select 1");
                await command.ExecuteScalarAsync(Ct);
            }
        }
        capture.EndRun(DevRunEnding.Completed);

        Assert.Equal(["app", "jobs", "app"], Assert.Single(sink.Traces).Sql.Select(s => s.Role));
    }

    [Fact]
    public async Task Only_a_data_source_built_in_Development_and_held_to_its_checks_names_its_login()
    {
        var (production, refused) = ($"production-{Guid.NewGuid():N}", $"refused-{Guid.NewGuid():N}");
        var unpooled = Settings(("Postgres:Logins:jobs:MaxConnections", "5"));

        await using (LeveeDataSource.Create(Settings(), new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Production }, "app",
            o => o.Builder = b => b.Name = production))
        {
        }
        await using (LeveeDataSource.Create(Settings(), Development, "app", o => o.Builder = b => b.Name = refused))
        {
        }
        // The same name for another login, refused as it's built (its ceiling unheld with pooling off): the first's login stands.
        Assert.Throws<InvalidOperationException>(() => LeveeDataSource.Create(unpooled, Development, "jobs", o => o.Builder = b =>
        {
            b.Name = refused;
            b.ConnectionStringBuilder.Pooling = false;
        }));

        Assert.Equal((null, "app"), (DevStatements.RoleOf(production), DevStatements.RoleOf(refused)));
    }

    private static readonly Microsoft.Extensions.Hosting.Internal.HostingEnvironment Development = new() { EnvironmentName = Environments.Development };

    private IConfiguration Settings(params (string Key, string? Value)[] more)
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
            ["Postgres:Logins:jobs:Username"] = "jobs",
            ["Postgres:Logins:jobs:Password"] = "jobs",
        };
        foreach (var (key, value) in more)
        {
            settings[key] = value;
        }
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    [Fact]
    public async Task A_jobs_attempt_is_a_call_of_its_own_linked_to_the_call_that_enqueued_it()
    {
        var tenant = $"t{Guid.NewGuid():N}";
        using var sink = new TraceSink();
        using var host = Build(sink, work: true);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var id = Guid.CreateVersion7();
        await host.StartAsync(Ct);

        Assert.False((await dispatcher.SendAsync(new EnqueueNoteOnce(id, tenant, "queued"), new Member($"ada@{tenant}", tenant), Ct)).Value);

        var enqueuer = Assert.Single(sink.Traces, t => t.Operation == "probe.enqueue_note_once");
        Assert.Equal([new DevEnqueued("job", "notes.create")], enqueuer.Enqueued);
        Assert.Contains(enqueuer.Steps, s => s.Name == DevStepName.Enqueue && s.Detail == "notes.create");
        Assert.Equal(enqueuer.CallId, await postgres.TextAsync($"select metadata ->> '{OxbowSql.Call}' from oxbow_job where args ->> 'operation' = 'notes.create' and args -> 'input' ->> 'id' = $1",
            id.ToString()));
        // The tenant's own: a job another test left queued in the shared database may run here too.
        var attempt = await Eventually(() => sink.Traces.FirstOrDefault(t => t.Operation == "notes.create" && t.Kind == DevCallKind.Job && t.Principal.Scope == tenant));
        Assert.Equal(("job", enqueuer.CallId), (attempt.Entry, attempt.LinkedCallId));
        Assert.NotEqual(enqueuer.CallId, attempt.CallId);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task An_attempt_that_fails_after_its_call_succeeded_is_recorded_as_its_worker_told_the_queue()
    {
        var tenant = $"t{Guid.NewGuid():N}";
        using var sink = new TraceSink();
        using var host = Build(sink, work: false);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var enqueuer = DevShapes.NewId();
        using var metadata = System.Text.Json.JsonDocument.Parse($$"""{"{{OxbowSql.Call}}":"{{enqueuer}}"}""");
        var input = System.Text.Json.JsonSerializer.SerializeToElement(new CreateNote(Guid.CreateVersion7(), tenant, "after"), LeveeJson.Options);

        // As a discard's path runs it: who it runs as told only to the call it dispatches, and a failure after that call.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run.TracedAsync(dispatcher, host.Services.GetRequiredKeyedService<Npgsql.NpgsqlDataSource>(LeveeOxbow.JobsDataSource), metadata.RootElement, 1, 1, "notes.create", process: false, tenant,
            async (dev, _) =>
            {
                Assert.True((await dispatcher.SendJsonAsync(Entry.Job, "notes.create", input, new Member($"ada@{tenant}", tenant), tenant, default,
                    new JobRun { Attempt = dev }, Ct)).IsSuccess);
                throw new InvalidOperationException("Its end couldn't be kept.");
            }, Ct));

        var attempt = Assert.Single(sink.Traces, t => t.Operation == "notes.create");
        Assert.Equal((DevCallKind.Job, enqueuer, DevStatus.Failed), (attempt.Kind, attempt.LinkedCallId, attempt.Outcome.Status));
        Assert.Equal(new DevPrincipal($"ada@{tenant}", DevPrincipalKind.Member, tenant), attempt.Principal);
        Assert.Contains(attempt.Steps, s => s.Name == DevStepName.Commit && s.Detail == "committed");
    }

    [Fact]
    public async Task A_duplicate_skipped_keeps_its_first_enqueuers_link_and_isnt_said_to_be_enqueued_again()
    {
        var tenant = $"t{Guid.NewGuid():N}";
        using var sink = new TraceSink();
        using var host = Build(sink, work: false);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var id = Guid.CreateVersion7();
        var ada = new Member($"ada@{tenant}", tenant);

        Assert.False((await dispatcher.SendAsync(new EnqueueNoteOnce(id, tenant, "once"), ada, Ct)).Value);
        Assert.True((await dispatcher.SendAsync(new EnqueueNoteOnce(id, tenant, "once"), ada, Ct)).Value);

        var (first, second) = (sink.Traces.First(), sink.Traces.Last());
        Assert.Empty(second.Enqueued);
        Assert.Contains(second.Steps, s => s.Name == DevStepName.Enqueue && s.Detail!.Contains("a live job already", StringComparison.Ordinal));
        Assert.Equal(first.CallId, await postgres.TextAsync($"select metadata ->> '{OxbowSql.Call}' from oxbow_job where args ->> 'operation' = 'notes.create' and args -> 'input' ->> 'id' = $1",
            id.ToString()));
    }

    [Fact]
    public async Task Without_a_sink_a_job_names_no_enqueuing_call()
    {
        var tenant = $"t{Guid.NewGuid():N}";
        using var host = Build(sink: null, work: false);
        var id = Guid.CreateVersion7();

        Assert.False((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new EnqueueNoteOnce(id, tenant, "quiet"), new Member($"ada@{tenant}", tenant), Ct)).Value);

        Assert.Equal("", await postgres.TextAsync($"select metadata ->> '{OxbowSql.Call}' from oxbow_job where args ->> 'operation' = 'notes.create' and args -> 'input' ->> 'id' = $1",
            id.ToString()));
    }

    private static async Task<DevTrace> Eventually(Func<DevTrace?> found)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (found() is not { } trace)
        {
            Assert.True(DateTime.UtcNow < deadline, "The job's attempt was never traced.");
            await Task.Delay(100, Ct);
        }
        return found()!;
    }

    private IHost Build(TraceSink? sink, bool work)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        if (sink is not null)
        {
            // Where dev's environment would turn the Host's own on: the test's, so what's offered is read back.
            builder.Services.AddSingleton<DevSink>(sink);
        }
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
            {
                if (work)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 2 };
                }
            })
            .AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }
}

internal sealed class TraceSink : DevSink, IDisposable
{
    public ConcurrentQueue<DevTrace> Traces { get; } = new();

    public override void Offer(DevTrace trace) => Traces.Enqueue(trace);

    public ConcurrentQueue<DevSend> Sends { get; } = new();

    public override void Offer(DevSend send) => Sends.Enqueue(send);

    public void Dispose() => Release();
}
