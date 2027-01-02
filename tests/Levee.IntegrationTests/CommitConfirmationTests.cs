using System.Diagnostics;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>
/// A commit made durable and never answered: what `unknown` is for. Its own database, since it changes how the cluster
/// commits.
/// </summary>
public sealed class CommitConfirmationTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>, IDisposable
{
    private readonly Traced _traced = new();

    private readonly Told _told = new();

    /// <summary>What a drain woken on commit is told: an unknown commit may have committed, so it's told too.</summary>
    private sealed class Told : IAuditCommitted
    {
        public int Count;

        public void Committed(AuditEntry entry) => Interlocked.Increment(ref Count);
    }

    private readonly AfterCommitProbe _after = new();

    /// <summary>A step left to run after each write's commit (as an account's finisher is): counted where it runs.</summary>
    private sealed class AfterCommitProbe : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public int Ran;

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            SubjectEndings.AfterCommit(eventData.Context!, () =>
            {
                Interlocked.Increment(ref Ran);
                return Task.CompletedTask;
            });
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _traced.Dispose();

    [Fact]
    public async Task A_commit_durable_before_its_answer_was_lost_is_unknown_and_its_key_answers_the_retry_with_one_write()
    {
        // COMMIT waits for a synchronous replica no one runs: durable here, and never answered. Only the note this test names
        // waits for it; every other session commits locally.
        await postgres.ExecuteAsync("""
            create function wait_for_replica() returns trigger language plpgsql as $$
            begin perform set_config('synchronous_commit', 'on', true); return null; end $$;
            create trigger wait_for_replica after insert on notes for each row when (new.text = 'durable, unanswered') execute function wait_for_replica();
            do $$ begin execute format('alter database %I set synchronous_commit = local', current_database()); end $$;
            """);
        await postgres.ExecuteAsync("alter system set synchronous_standby_names = 'nobody'");
        await postgres.ExecuteAsync("select pg_reload_conf()");
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = $"t{Guid.NewGuid():N}";
        var ada = new Member($"ada@{tenant}", tenant);
        var note = new CreateNote(Guid.CreateVersion7(), tenant, "durable, unanswered");
        Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "answered"), ada, Ct)).IsSuccess);
        var afterAnswered = _after.Ran;
        using var root = Traced.Root();

        var sending = dispatcher.SendAsync(note, ada, "create-once", Ct);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync("select count(*) from pg_stat_activity where usename = 'app' and wait_event = 'SyncRep'") == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "COMMIT never waited for the replica.");
            await Task.Delay(50, Ct);
        }
        await postgres.ExecuteAsync("select pg_terminate_backend(pid) from pg_stat_activity where usename = 'app' and wait_event = 'SyncRep'");
        var lost = await sending;

        Assert.True(lost.Error!.Transient, lost.Error.Code);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where id = $1", note.Id));
        var span = Assert.Single(_traced.InTrace(root.TraceId));
        Assert.Equal(("unknown", true), (Tag(span, "levee.transaction.outcome"), Tag(span, "levee.handler.ran")));
        Assert.Equal(2, _told.Count);
        // What's left to run after a commit runs once it's confirmed, never where its answer was lost.
        Assert.True(afterAnswered > 0);
        Assert.Equal(afterAnswered, _after.Ran);

        // The caller retries as transient tells it to, under the same key: the first result, and nothing written again.
        var retried = await dispatcher.SendAsync(note, ada, "create-once", Ct);

        Assert.Equal(note.Id, retried.Value.Id);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where id = $1", note.Id));
        var again = _traced.InTrace(root.TraceId).Single(s => s != span);
        Assert.Equal(("kept", false), (Tag(again, "levee.idempotency.claim"), Tag(again, "levee.handler.ran")));
        Assert.Equal(2, _told.Count);
    }

    private static object? Tag(Activity span, string name) => span.GetTagItem(name);

    private IHost Build()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()).AddInterceptors(_after));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        // Oxbow's tables are in the database, and the isolation check leaves alone only what an installed package owns.
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddSingleton<IAuditCommitted>(_told);
        return builder.Build();
    }
}
