using System.Collections.Concurrent;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Application;
using Sample.Domain;

namespace Levee.IntegrationTests;

internal static class BackfillHosts
{
    /// <param name="recomputeWorkers">How many of the per-note jobs this node runs at once; null works no "recompute" queue, so they stay queued.</param>
    public static IHost Build(PostgresFixture postgres, int? recomputeWorkers)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
        {
            o.Queues["default"] = new QueueOptions { MaxWorkers = 4 };
            if (recomputeWorkers is { } workers)
            {
                o.Queues["recompute"] = new QueueOptions { MaxWorkers = workers };
            }
        }).AddLeveeJobs();
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreMembers>();
        return builder.Build();
    }
}

public enum BackfillWork
{
    Walk,
    RefusePageTwo,
    DieAfterPageTwo,
    Stuck,
    StuckBytes,
}

/// <summary>What a run's backfills did: each copy's answer, each page sent, each note recomputed, and how many ran at once.</summary>
internal sealed class Backfill
{
    private static readonly ConcurrentDictionary<string, Backfill> All = new();

    private int _running;
    private int _mostAtOnce;

    public static Backfill For(string run) => All.GetOrAdd(run, _ => new Backfill());

    public ConcurrentDictionary<int, TaskCompletionSource<Result<int>>> Answers { get; } = new();

    public ConcurrentDictionary<int, int> Runs { get; } = new();

    /// <summary>Each page's cursor, in the order its handler ran.</summary>
    public ConcurrentQueue<Guid> Pages { get; } = new();

    public ConcurrentDictionary<Guid, int> Recomputed { get; } = new();

    public TaskCompletionSource Died { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int MostAtOnce => Volatile.Read(ref _mostAtOnce);

    public TaskCompletionSource<Result<int>> Answer(int copy) => Answers.GetOrAdd(copy, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

    public void Enter()
    {
        var now = Interlocked.Increment(ref _running);
        for (var most = Volatile.Read(ref _mostAtOnce); now > most && Interlocked.CompareExchange(ref _mostAtOnce, now, most) != most; most = Volatile.Read(ref _mostAtOnce))
        {
        }
    }

    public void Leave() => Interlocked.Decrement(ref _running);
}

/// <summary>Starts, as the platform, a backfill over every note of the run's tenants.</summary>
[Operation("probe.start_note_backfill", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true)]
public sealed record StartNoteBackfill(string Run, int Copy, int Take, BackfillWork Work) : IOperation<Unit>;

/// <summary>Starts, as a tenant's member, a backfill over the tenant's own notes.</summary>
[Operation("probe.start_tenant_note_backfill", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartTenantNoteBackfill(string Run, string Tenant, int Take) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record NoteBackfillInput(string Run, int Copy, string? Tenant, int Take, BackfillWork Work);

internal sealed class StartNoteBackfillHandler(IJobs jobs) : IOperationHandler<StartNoteBackfill, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartNoteBackfill operation, OperationContext context, CancellationToken ct)
    {
        await jobs.StartAsync(new NoteBackfillInput(operation.Run, operation.Copy, null, operation.Take, operation.Work), new JobOptions(MaxAttempts: 3), ct);
        return Unit.Value;
    }
}

internal sealed class StartTenantNoteBackfillHandler(IJobs jobs) : IOperationHandler<StartTenantNoteBackfill, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartTenantNoteBackfill operation, OperationContext context, CancellationToken ct)
    {
        await jobs.StartAsync(new NoteBackfillInput(operation.Run, 0, operation.Tenant, operation.Take, BackfillWork.Walk), new JobOptions(MaxAttempts: 3), ct);
        return Unit.Value;
    }
}

internal sealed class NoteBackfill : IProcess<NoteBackfillInput>
{
    public async Task RunAsync(NoteBackfillInput input, ProcessContext context, CancellationToken ct)
    {
        var run = Backfill.For(input.Run);
        var first = run.Runs.AddOrUpdate(input.Copy, 1, (_, n) => n + 1) == 1;
        if (input.Work == BackfillWork.StuckBytes)
        {
            // A cursor whose type compares by reference: answered back as a copy of the one sent.
            run.Answer(input.Copy).TrySetResult(await context.EachPageAsync("bytes", "a secret cursor"u8.ToArray(), after => new QueueBytesPage(input.Run, after), ct));
            return;
        }
        var sent = 0;
        var queued = await context.EachPageAsync("notes", Guid.Empty, after =>
        {
            // On its first run, it dies as it would send its third page: the second committed, its step's record (the test
            // deletes it) or not.
            if (++sent == 3 && first && input.Work == BackfillWork.DieAfterPageTwo)
            {
                run.Died.TrySetResult();
                run.Resume.Task.Wait(TimeSpan.FromSeconds(30));
                throw new InvalidOperationException("The run died between pages.");
            }
            return input.Tenant is null
                ? new QueueNotesPage(input.Run, after, input.Take, input.Work)
                : (IOperation<NotesQueued>)new QueueTenantNotesPage(input.Run, input.Tenant, after, input.Take);
        }, ct);
        run.Answer(input.Copy).TrySetResult(queued);
    }
}

public sealed record NotesQueued(int Queued, Guid Next, bool Done) : IPageQueued<Guid>;

/// <summary>A page of the run's notes not yet recomputed, past a cursor, across every tenant: one job per note.</summary>
[Operation("probe.queue_notes_page", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true, Internal = true,
    Errors = ["probe.page_refused"])]
public sealed record QueueNotesPage(string Run, Guid After, int Take, BackfillWork Work) : IOperation<NotesQueued>;

/// <summary>The same, in one tenant's scope: which notes it reads is row-level security's to say.</summary>
[Operation("probe.queue_tenant_notes_page", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record QueueTenantNotesPage(string Run, string Tenant, Guid After, int Take) : IOperation<NotesQueued>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record BytesQueued(int Queued, byte[] Next, bool Done) : IPageQueued<byte[]>;

/// <summary>A page that reads nothing and answers the cursor it was sent, not done.</summary>
[Operation("probe.queue_bytes_page", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true, Internal = true)]
public sealed record QueueBytesPage(string Run, byte[] After) : IOperation<BytesQueued>;

internal sealed class QueueBytesPageHandler : IOperationHandler<QueueBytesPage, BytesQueued>
{
    public Task<Result<BytesQueued>> HandleAsync(QueueBytesPage operation, OperationContext context, CancellationToken ct)
    {
        Backfill.For(operation.Run).Pages.Enqueue(Guid.Empty);
        return Task.FromResult<Result<BytesQueued>>(new BytesQueued(0, [.. operation.After], false));
    }
}

internal sealed record NoteRow(Guid Id, string Tenant);

internal sealed class QueueNotesPageHandler(SampleDbContext db, IJobs jobs) : IOperationHandler<QueueNotesPage, NotesQueued>
{
    public Task<Result<NotesQueued>> HandleAsync(QueueNotesPage operation, OperationContext context, CancellationToken ct)
    {
        Backfill.For(operation.Run).Pages.Enqueue(operation.After);
        return operation.Work switch
        {
            BackfillWork.RefusePageTwo when operation.After != Guid.Empty =>
                Task.FromResult<Result<NotesQueued>>(Error.Conflict("probe.page_refused", "Not this page.")),
            BackfillWork.Stuck => Task.FromResult<Result<NotesQueued>>(new NotesQueued(0, operation.After, false)),
            _ => NotePages.QueueAsync(db, jobs, operation.Run, operation.Run, operation.After, operation.Take, ct),
        };
    }
}

internal sealed class QueueTenantNotesPageHandler(SampleDbContext db, IJobs jobs) : IOperationHandler<QueueTenantNotesPage, NotesQueued>
{
    public Task<Result<NotesQueued>> HandleAsync(QueueTenantNotesPage operation, OperationContext context, CancellationToken ct)
    {
        Backfill.For(operation.Run).Pages.Enqueue(operation.After);
        return NotePages.QueueAsync(db, jobs, operation.Run, prefix: "", operation.After, operation.Take, ct);
    }
}

internal static class NotePages
{
    public static async Task<Result<NotesQueued>> QueueAsync(SampleDbContext db, IJobs jobs, string run, string prefix, Guid after, int take, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<NoteRow>($"""
            select id as "Id", tenant as "Tenant" from notes
            where starts_with(tenant, {prefix}) and text <> 'recomputed' and id > {after}
            order by id limit {take}
            """).ToListAsync(ct);
        var queued = 0;
        foreach (var row in rows)
        {
            var enqueued = await jobs.EnqueueAsync(new RecomputeNote(run, row.Tenant, row.Id), new JobOptions(Queue: "recompute", Unique: true), ct);
            if (!enqueued.IsSuccess)
            {
                return enqueued.Error;
            }
            queued += enqueued.Value.Duplicate ? 0 : 1;
        }
        return new NotesQueued(queued, rows.Count == 0 ? after : rows[^1].Id, rows.Count < take);
    }
}

/// <summary>One note's recompute, in its tenant's scope: it finds the note only there.</summary>
[Operation("probe.recompute_note", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Errors = ["probe.note_missing"])]
public sealed record RecomputeNote(string Run, string Tenant, Guid Note) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class RecomputeNoteHandler(INotes notes) : IOperationHandler<RecomputeNote, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RecomputeNote operation, OperationContext context, CancellationToken ct)
    {
        var run = Backfill.For(operation.Run);
        run.Enter();
        try
        {
            await Task.Delay(50, ct);
            if (await notes.FindAsync(operation.Note, ct) is not { } note)
            {
                return Error.NotFound("probe.note_missing", "No such note in this scope.");
            }
            note.Edit(NoteText.From("recomputed").Value);
            run.Recomputed.AddOrUpdate(operation.Note, 1, (_, n) => n + 1);
            return Unit.Value;
        }
        finally
        {
            run.Leave();
        }
    }
}
