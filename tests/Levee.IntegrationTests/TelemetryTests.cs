using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Application;
using Sample.Contracts;
using Sample.Domain;

namespace Levee.IntegrationTests;

public sealed class TelemetryTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>, IDisposable
{
    private readonly Traced _traced = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _traced.Dispose();

    private void Compose(IHostApplicationBuilder builder, bool work = false)
    {
        builder.Configuration["Sample:BannedWords"] = "list";
        var services = builder.Services;
        services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddLeveeOperations(builder.Configuration);
        services.AddLeveePostgres<SampleDbContext>();
        services.AddLeveeOxbow(postgres.JobsSource, o =>
            {
                if (work)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 2 };
                }
            })
            .AddLeveeJobs();
        services.AddSingleton<IAccessPolicy, TenantAccess>();
    }

    private IHost Build(bool work = false)
    {
        var builder = Host.CreateApplicationBuilder();
        Compose(builder, work);
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.NewGuid():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static object? Tag(Activity span, string name) => span.GetTagItem(name);

    /// <summary>A deferred trigger on the notes a test names by their text: it holds COMMIT open, or refuses it.</summary>
    private Task AtCommitAsync() => postgres.ExecuteAsync("""
        create or replace function telemetry_at_commit() returns trigger language plpgsql as $$
        begin
          if new.text = 'hold the commit' then perform pg_sleep(60); end if;
          if new.text = 'refuse the commit' then raise exception 'refused at commit'; end if;
          return null;
        end $$;
        drop trigger if exists telemetry_at_commit on notes;
        create constraint trigger telemetry_at_commit after insert on notes deferrable initially deferred
          for each row execute function telemetry_at_commit();
        """);

    [Fact]
    public async Task A_commit_the_store_confirms_is_committed_and_one_it_refuses_at_COMMIT_is_rolled_back()
    {
        await AtCommitAsync();
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        using var root = Traced.Root();

        var written = await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "fine"), ada, Ct);
        var refused = await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "refuse the commit"), ada, Ct);

        Assert.True(written.IsSuccess);
        Assert.Equal(LeveeErrors.ConstraintViolation, refused.Error!.Code);
        var spans = _traced.InTrace(root.TraceId);
        Assert.Equal(["committed", "rolled_back"], spans.Select(s => Tag(s, "levee.transaction.outcome")));
        Assert.All(spans, s => Assert.Equal(true, Tag(s, "levee.handler.ran")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_call_whose_handler_carried_on_past_its_stores_refusal_is_answered_a_bug_and_told_rolled_back(bool writes)
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        using var root = Traced.Root();

        var swallowed = writes
            ? await dispatcher.SendAsync(new WriteSwallowingRefusal(id, acme), ada, Ct)
            : await dispatcher.SendAsync(new ReadSwallowingRefusal(acme), ada, Ct);

        // Postgres answers COMMIT in an aborted transaction with ROLLBACK, and no error: it isn't the answer the handler gave.
        Assert.Equal(LeveeErrors.Internal, swallowed.Error?.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where id = $1", id));
        Assert.Equal("rolled_back", Tag(Assert.Single(_traced.InTrace(root.TraceId)), "levee.transaction.outcome"));
    }

    [Fact]
    public async Task A_commit_the_store_acknowledged_is_committed_whatever_would_run_after_its_answer()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        using var afterCommit = ThrowingAfterCommit.Subscribe();
        using var root = Traced.Root();

        var written = await dispatcher.SendAsync(new CreateNote(id, acme, "acknowledged"), ada, Ct);

        Assert.True(written.IsSuccess, written.Error?.Code);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where id = $1", id));
        Assert.Equal("committed", Tag(Assert.Single(_traced.InTrace(root.TraceId)), "levee.transaction.outcome"));
    }

    [Fact]
    public async Task A_commit_whose_answer_never_came_is_unknown_even_when_it_in_fact_rolled_back()
    {
        await AtCommitAsync();
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        using var root = Traced.Root();

        var sending = dispatcher.SendAsync(new CreateNote(id, acme, "hold the commit"), ada, Ct);
        // The session ends while COMMIT runs: the store sends no answer to it, only the FATAL that ends the session.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync("select count(*) from pg_stat_activity where usename = 'app' and state = 'active' and query = 'COMMIT'") == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "COMMIT never started.");
            await Task.Delay(50, Ct);
        }
        await postgres.ExecuteAsync("select pg_terminate_backend(pid) from pg_stat_activity where usename = 'app' and state = 'active' and query = 'COMMIT'");
        var lost = await sending;

        Assert.True(lost.Error!.Transient, lost.Error.Code);
        var span = Assert.Single(_traced.InTrace(root.TraceId));
        Assert.Equal("unknown", Tag(span, "levee.transaction.outcome"));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        // What the trace couldn't know: this one rolled back. Another, terminated after its commit was durable, wouldn't have.
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where id = $1", id));
    }

    [Fact]
    public async Task A_jobs_span_links_to_the_operation_that_enqueued_it_and_is_no_child_of_it()
    {
        using var host = Build(work: true);
        // Started outside the test's trace, as a worker is: its loop never runs under a request.
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();
        using var root = Traced.Root();

        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNoteLater(acme, "later"), ada, Ct)).IsSuccess);

        await Until(() => postgres.CountAsync("select count(*) from notes where tenant = $1", acme), 1);
        var enqueuer = Assert.Single(_traced.InTrace(root.TraceId), s => s.DisplayName == "notes.create_later");
        var job = await Eventually(() => _traced.LinkedTo(root.TraceId).SingleOrDefault(s => s.DisplayName == "notes.create"));
        Assert.Equal((enqueuer.TraceId, enqueuer.SpanId), (Assert.Single(job.Links).Context.TraceId, job.Links.Single().Context.SpanId));
        Assert.NotEqual(enqueuer.TraceId, job.TraceId);
        Assert.Equal((true, "committed"), (Tag(job, "levee.handler.ran"), Tag(job, "levee.transaction.outcome")));
        // Kept beside the job's input, never in it: the operation's input is the domain's language.
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where args::text like '%' || $1 || '%' and args->'input' ? 'traceParent'", acme));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from oxbow_job where args::text like '%' || $1 || '%' and args->>'traceParent' like '00-' || $2 || '-%'",
            acme, enqueuer.TraceId.ToHexString()));
        await host.StopAsync(Ct);
    }

    /// <summary>A caller's baggage and <c>tracestate</c> stay with the request: the job keeps its trace's id alone, and runs under neither.</summary>
    [Fact]
    public async Task A_job_carries_none_of_its_enqueuers_baggage_or_tracestate()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();
        var caller = $"ada-{Guid.NewGuid():N}";
        using var root = Traced.Root().AddBaggage("user.id", caller);
        root.TraceStateString = $"vendorx={caller}";

        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNoteLater(acme, "later"), ada, Ct)).IsSuccess);

        await Until(() => postgres.CountAsync("select count(*) from notes where tenant = $1", acme), 1);
        var job = await Eventually(() => _traced.LinkedTo(root.TraceId).SingleOrDefault(s => s.DisplayName == "notes.create"));
        Assert.Null(Assert.Single(job.Links).Context.TraceState);
        Assert.Empty(job.Baggage);
        Assert.Null(job.TraceStateString);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from oxbow_job j where j::text like '%' || $1 || '%'", acme));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job j where j::text like '%' || $1 || '%'", caller));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_process_run_links_to_the_operation_that_started_it_and_holds_its_steps()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();
        using var root = Traced.Root();

        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartNoteProcess(acme, "step", Refuse: false), ada, Ct)).IsSuccess);

        await Until(() => postgres.CountAsync("select count(*) from notes where tenant = $1", acme), 2);
        var starter = Assert.Single(_traced.InTrace(root.TraceId), s => s.DisplayName == "probe.start_process");
        var runs = await Eventually(() => _traced.LinkedTo(root.TraceId).Where(s => s.DisplayName == nameof(NoteProcessInput)).ToList() is { Count: >= 2 } r ? r : null);
        Assert.All(runs, run => Assert.Equal(starter.SpanId, Assert.Single(run.Links).Context.SpanId));
        var steps = runs.SelectMany(run => _traced.InTrace(run.TraceId).Where(s => s.ParentSpanId == run.SpanId)).Select(s => s.DisplayName).ToList();
        Assert.Contains("notes.list", steps);
        Assert.Contains("notes.create", steps);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Every_attempt_of_a_retried_job_links_to_the_one_operation_that_enqueued_it()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();
        var id = Guid.CreateVersion7();
        using var root = Traced.Root();

        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new EnqueueFlaky(id, acme), ada, Ct)).IsSuccess);

        var enqueuer = Assert.Single(_traced.InTrace(root.TraceId), s => s.DisplayName == "probe.enqueue_flaky");
        var attempts = await Eventually(() => _traced.LinkedTo(root.TraceId).Where(s => s.DisplayName == "probe.flaky_once").OrderBy(s => s.StartTimeUtc).ToList()
            is { Count: 2 } both ? both : null);
        Assert.All(attempts, a => Assert.Equal((enqueuer.TraceId, enqueuer.SpanId), (Assert.Single(a.Links).Context.TraceId, a.Links.Single().Context.SpanId)));
        Assert.NotEqual(attempts[0].TraceId, attempts[1].TraceId);
        // The first attempt's failure is transient, an outcome the job retries on: not an error.
        Assert.Equal(("probe.flaky", ActivityStatusCode.Unset), (Tag(attempts[0], "levee.error.code"), attempts[0].Status));
        Assert.Null(Tag(attempts[1], "levee.error.code"));
        // What an operator reads of it: the operation's calls a job sent, its failure and then its recovery.
        var measured = attempts.Select(a => Assert.Single(_traced.MeasuredUnder(a, "levee.operation.duration")).Tags).ToList();
        Assert.All(measured, m => Assert.Equal(("probe.flaky_once", "job"), (m["levee.operation"], m["levee.entry"])));
        Assert.Equal([("probe.flaky", "rolled_back"), (null, "committed")],
            measured.Select(m => (m.GetValueOrDefault("levee.error.code"), m.GetValueOrDefault("levee.transaction.outcome"))));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task The_same_work_enqueued_from_two_traces_is_still_one_unique_job()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var id = Guid.CreateVersion7();

        bool duplicate;
        using (Traced.Root())
        {
            Assert.False((await dispatcher.SendAsync(new EnqueueNoteOnce(id, acme, "once"), ada, Ct)).Value);
        }
        using (Traced.Root())
        {
            duplicate = (await dispatcher.SendAsync(new EnqueueNoteOnce(id, acme, "once"), ada, Ct)).Value;
        }

        Assert.True(duplicate);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from oxbow_job where args::text like '%' || $1 || '%'", id.ToString()));
    }

    /// <summary>
    /// The demo: a write the sample refuses by an admission over HTTP. The caller has nothing but the problem's trace; an
    /// agent reading that trace's spans, and nothing else, can say which admission refused it, with what, and that the handler
    /// never ran and nothing committed.
    /// </summary>
    [Fact]
    public async Task The_trace_a_problem_quotes_says_on_its_own_why_the_handler_never_ran()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        Compose(builder);
        builder.Services.AddScoped<IAdmission, NotesQuota>();
        await using var app = builder.Build();
        app.MapLeveeOperations(http => http.Request.Headers.Authorization.ToString() is ['B', 'e', 'a', 'r', 'e', 'r', ' ', .. var tenant]
            ? new Member($"ada@{tenant}", tenant)
            : null);
        await app.StartAsync(Ct);
        using var http = app.GetTestClient();
        var (acme, _) = NewTenant();
        http.DefaultRequestHeaders.Authorization = new("Bearer", acme);
        Task<HttpResponseMessage> Create(string text) =>
            http.PostAsJsonAsync("/ops/notes.create", new { id = Guid.CreateVersion7(), tenant = acme, text }, Ct);

        using var first = await Create("the one the plan allows");
        using var refused = await Create("one too many");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.Equal("notes.quota", problem.GetProperty("code").GetString());
        var trace = ActivityTraceId.CreateFromString(problem.GetProperty("trace").GetString());

        // From here, only the trace: what a collector holds for it.
        // The request's span ends as the server finishes, which may be after the client has its response.
        var spans = await Eventually(() => _traced.InTrace(trace) is { Count: 2 } ended ? ended : null);
        TestContext.Current.TestOutputHelper?.WriteLine(Traced.Json(spans));
        var request = Assert.Single(spans, s => s.Source.Name == "Microsoft.AspNetCore");
        var operation = Assert.Single(spans, s => s.Source.Name == LeveeTelemetry.ActivitySourceName);
        Assert.Equal(request.SpanId, operation.ParentSpanId);
        Assert.Equal("notes.create", operation.DisplayName);
        Assert.Equal(("admission", typeof(NotesQuota).FullName, "notes.quota", "forbidden"),
            (Tag(operation, "levee.refused_by"), Tag(operation, "levee.admission"), Tag(operation, "levee.error.code"), Tag(operation, "levee.error.kind")));
        Assert.Equal(false, Tag(operation, "levee.handler.ran"));
        Assert.Equal("rolled_back", Tag(operation, "levee.transaction.outcome"));
        // A refusal is the pipeline working, not a failure of it.
        Assert.Equal(ActivityStatusCode.Unset, operation.Status);
        Assert.Equal("levee.admission.refused", Assert.Single(operation.Events).Name);
        await app.StopAsync(Ct);
    }

    private static async Task Until(Func<Task<long>> count, long expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        long seen;
        while ((seen = await count()) < expected)
        {
            Assert.True(DateTime.UtcNow < deadline, $"Waited 30s for {expected}, saw {seen}.");
            await Task.Delay(100, Ct);
        }
    }

    /// <summary>A span ends a moment after its work is visible in the database.</summary>
    private static async Task<T> Eventually<T>(Func<T?> found)
        where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        T? value;
        while ((value = found()) is null)
        {
            Assert.True(DateTime.UtcNow < deadline, "The span never ended.");
            await Task.Delay(50, Ct);
        }
        return value;
    }
}

/// <summary>Fails once, transiently, with a short wait, then succeeds: a job its worker retries.</summary>
[Operation("probe.flaky_once", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["probe.flaky"])]
public sealed record FlakyOnce(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class FlakyOnceHandler : IOperationHandler<FlakyOnce, Unit>
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> Attempts = new();

    public Task<Result<Unit>> HandleAsync(FlakyOnce operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Unit>>(Attempts.AddOrUpdate(operation.Id, 1, (_, n) => n + 1) == 1
            ? Error.Unavailable("probe.flaky", "Not yet.", TimeSpan.FromMilliseconds(100))
            : Unit.Value);
}

[Operation("probe.enqueue_flaky", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EnqueueFlaky(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class EnqueueFlakyHandler(IJobs jobs) : IOperationHandler<EnqueueFlaky, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EnqueueFlaky operation, OperationContext context, CancellationToken ct)
    {
        var queued = await jobs.EnqueueAsync(new FlakyOnce(operation.Id, operation.Tenant), null, ct);
        return queued.IsSuccess ? Unit.Value : queued.Error;
    }
}

/// <summary>Enqueues a note's creation once: the same id, while one is still to run, is the same job.</summary>
[Operation("probe.enqueue_note_once", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EnqueueNoteOnce(Guid Id, string Tenant, string Text) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class EnqueueNoteOnceHandler(IJobs jobs) : IOperationHandler<EnqueueNoteOnce, bool>
{
    public async Task<Result<bool>> HandleAsync(EnqueueNoteOnce operation, OperationContext context, CancellationToken ct)
    {
        var queued = await jobs.EnqueueAsync(new CreateNote(operation.Id, operation.Tenant, operation.Text), new JobOptions(Unique: true), ct);
        return queued.IsSuccess ? queued.Value.Duplicate : queued.Error;
    }
}

/// <summary>
/// The sample's plan holds one note per tenant: a check that reads the tenant's notes in the operation's own transaction,
/// so an admission, where the access policy couldn't see them.
/// </summary>
[Refuses("notes.quota")]
internal sealed class NotesQuota(SampleDbContext db) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) =>
        operation is CreateNote && await db.Set<Note>().AnyAsync(ct)
            ? Error.Forbidden("notes.quota", "The plan holds one note: delete one, or upgrade.")
            : null;
}

/// <summary>
/// EF's own word that a transaction committed, made to throw: what runs after the store answered COMMIT, in the same call.
/// Only for the flow that subscribed, since every context in the process speaks through the same listener.
/// </summary>
internal sealed class ThrowingAfterCommit : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private static readonly AsyncLocal<bool> Armed = new();
    private readonly List<IDisposable> _subscriptions = [];

    public static ThrowingAfterCommit Subscribe()
    {
        Armed.Value = true;
        var throwing = new ThrowingAfterCommit();
        throwing._subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(throwing));
        return throwing;
    }

    public void OnNext(DiagnosticListener value)
    {
        if (value.Name == DbLoggerCategory.Name)
        {
            lock (_subscriptions)
            {
                _subscriptions.Add(value.Subscribe(this));
            }
        }
    }

    public void OnNext(KeyValuePair<string, object?> value)
    {
        if (Armed.Value && value.Key == RelationalEventId.TransactionCommitted.Name)
        {
            throw new InvalidOperationException("a callback after the commit, failing");
        }
    }

    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }

    public void Dispose()
    {
        Armed.Value = false;
        lock (_subscriptions)
        {
            _subscriptions.ForEach(s => s.Dispose());
        }
    }
}

/// <summary>Reads, then catches its store's refusal of the next statement and answers as if nothing failed.</summary>
[Operation("probe.read_swallowing_refusal", "member")]
public sealed record ReadSwallowingRefusal(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Writes a note, then the same.</summary>
[Operation("probe.write_swallowing_refusal", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record WriteSwallowingRefusal(Guid Id, string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ReadSwallowingRefusalHandler(INotes notes, SampleDbContext db) : IOperationHandler<ReadSwallowingRefusal, int>
{
    public async Task<Result<int>> HandleAsync(ReadSwallowingRefusal operation, OperationContext context, CancellationToken ct)
    {
        var read = (await notes.ListAsync(ct)).Count;
        await Swallowing.RefusalAsync(db, ct);
        return read;
    }
}

internal sealed class WriteSwallowingRefusalHandler(INotes notes, IFlush flush, SampleDbContext db) : IOperationHandler<WriteSwallowingRefusal, int>
{
    public async Task<Result<int>> HandleAsync(WriteSwallowingRefusal operation, OperationContext context, CancellationToken ct)
    {
        notes.Add(Note.Create(operation.Id, operation.Tenant, NoteText.From("swallowed").Value, context.Now));
        await flush.FlushAsync(ct);
        await Swallowing.RefusalAsync(db, ct);
        return 1;
    }
}

internal static class Swallowing
{
    /// <summary>The bug under test: the store refuses a statement, and the handler carries on.</summary>
    public static async Task RefusalAsync(SampleDbContext db, CancellationToken ct)
    {
        try
        {
            await db.Database.ExecuteSqlRawAsync("select 1 / 0", ct);
        }
        catch (PostgresException)
        {
        }
    }
}
