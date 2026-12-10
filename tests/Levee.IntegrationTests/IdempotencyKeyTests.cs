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

public sealed class IdempotencyKeyTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(string bannedWords = "none", TimeSpan? slowSave = null, NoteRead? admissionReadsTheNote = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = bannedWords;
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) =>
        {
            o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>());
            if (slowSave is { } takes)
            {
                o.AddInterceptors(new SlowSave(takes));
            }
        });
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        if (admissionReadsTheNote is { } read)
        {
            builder.Services.AddScoped<IAdmission>(sp => new ReadsTheNoteItEdits(sp.GetRequiredService<SampleDbContext>(), read));
        }
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private Task<long> Notes(string tenant) => postgres.CountAsync("select count(*) from notes where tenant = $1", tenant);

    private Task<long> Audited(string tenant) =>
        postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'notes.create'", tenant);

    [Theory]
    [InlineData(NoteRead.Tracked)]
    [InlineData(NoteRead.Untracked)]
    [InlineData(NoteRead.Attached)]
    [InlineData(NoteRead.AttachedThenCleared)]
    [InlineData(NoteRead.AttachedThenDetached)]
    public async Task A_versioned_edits_keyed_retry_answers_what_it_did_though_its_admission_reads_the_root_it_moved(NoteRead read)
    {
        using var host = Build(admissionReadsTheNote: read);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "first"), ada, Ct)).Value;
        var edit = new EditNote(note.Id, tenant, "second", note.Version);

        var first = await dispatcher.SendAsync(edit, ada, "edit-1", Ct);
        var again = await dispatcher.SendAsync(edit, ada, "edit-1", Ct);
        var stale = await dispatcher.SendAsync(new EditNote(note.Id, tenant, "third", note.Version), ada, "edit-2", Ct);

        Assert.True(first.IsSuccess, first.Error?.Code);
        Assert.Equal(first.Value, again.Value);
        Assert.Equal(LeveeErrors.Stale, stale.Error!.Code);
    }

    [Theory]
    [InlineData(NoteRead.Tracked)]
    [InlineData(NoteRead.Untracked)]
    [InlineData(NoteRead.Attached)]
    [InlineData(NoteRead.AttachedThenCleared)]
    [InlineData(NoteRead.AttachedThenDetached)]
    public async Task A_fresh_versioned_request_on_a_root_its_admission_read_since_it_moved_is_stale_before_its_handler_acts(NoteRead read)
    {
        using var host = Build(admissionReadsTheNote: read);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "first"), ada, Ct)).Value;
        Assert.True((await dispatcher.SendAsync(new EditNote(note.Id, tenant, "second", note.Version), ada, Ct)).IsSuccess);

        var touched = await dispatcher.SendAsync(new TouchNote(note.Id, tenant, note.Version), ada, "touch-1", Ct);

        Assert.Equal(LeveeErrors.Stale, touched.Error!.Code);
        Assert.False(TouchNoteHandler.Acted.ContainsKey(note.Id));
    }

    [Theory]
    [InlineData(NoteRead.Attached)]
    [InlineData(NoteRead.AttachedThenCleared)]
    [InlineData(NoteRead.AttachedThenDetached)]
    public async Task A_root_its_handler_attaches_after_it_moved_fails_the_call_as_stale_though_nothing_writes_it(NoteRead read)
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "first"), ada, Ct)).Value;
        Assert.True((await dispatcher.SendAsync(new EditNote(note.Id, tenant, "second", note.Version), ada, Ct)).IsSuccess);

        var attached = await dispatcher.SendAsync(new AttachNote(note.Id, tenant, note.Version, read), ada, Ct);

        Assert.Equal(LeveeErrors.Stale, attached.Error!.Code);
    }

    [Fact]
    public void A_context_hears_only_the_unit_of_work_running_on_it_now_whatever_ran_before()
    {
        var options = new DbContextOptionsBuilder<SampleDbContext>().UseNpgsql(postgres.App).Options;
        using var db = new SampleDbContext(options);
        var note = Sample.Domain.Note.Create(Guid.CreateVersion7(), "t", Sample.Domain.NoteText.From("first").Value, DateTimeOffset.UtcNow);
        Aggregates.Begin(db);
        Aggregates.Name(db, new EditNote(note.Id, "t", "second", 1));
        Aggregates.Expect(db);
        Aggregates.End(db);

        var entry = db.Attach(note);
        entry.Property(n => n.Version).OriginalValue = 5;
        entry.State = EntityState.Detached;

        Assert.Equal(EntityState.Detached, entry.State);
    }

    [Fact]
    public async Task Equal_requests_at_once_make_one_write_and_both_answer_it()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var create = new CreateNote(Guid.CreateVersion7(), tenant, "once");

        var sent = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => dispatcher.SendAsync(create, ada, "retry-1", Ct)));

        Assert.All(sent, s => Assert.Equal(sent[0].Value, s.Value));
        Assert.Equal((1, 1), (await Notes(tenant), await Audited(tenant)));
    }

    [Fact]
    public async Task A_key_is_kept_only_once_its_write_commits()
    {
        var (tenant, ada) = NewTenant();
        var create = new CreateNote(Guid.CreateVersion7(), tenant, "spam, then not");
        using (var strict = Build(bannedWords: "list"))
        {
            Assert.Equal("note.banned", (await strict.Services.GetRequiredService<Dispatcher>().SendAsync(create, ada, "retry-1", Ct)).Error!.Code);
        }
        using var host = Build();

        var retried = await host.Services.GetRequiredService<Dispatcher>().SendAsync(create, ada, "retry-1", Ct);

        Assert.True(retried.IsSuccess);
        Assert.Equal(1, await Notes(tenant));
    }

    [Fact]
    public async Task A_key_reused_with_other_input_is_refused_and_writes_nothing()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "first"), ada, "retry-1", Ct);

        var reused = await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), tenant, "second"), ada, "retry-1", Ct);

        Assert.Equal(LeveeErrors.IdempotencyMismatch, reused.Error!.Code);
        Assert.Equal(1, await Notes(tenant));
    }

    [Fact]
    public async Task A_key_past_its_lifetime_is_a_new_request()
    {
        using var host = Build();
        host.Services.GetRequiredService<LeveeOptions>().IdempotencyKeyLifetime = TimeSpan.Zero;
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var create = new CreateNote(Guid.CreateVersion7(), tenant, "once");
        Assert.True((await dispatcher.SendAsync(create, ada, "retry-1", Ct)).IsSuccess);

        var later = await dispatcher.SendAsync(create, ada, "retry-1", Ct);

        // Run again, so the note's own id refuses it.
        Assert.Equal(LeveeErrors.Conflict, later.Error!.Code);
        await postgres.ExecuteAsync(LeveeSchema.SweepExpiredKeys());
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_idempotency where expires_at <= now()"));
    }

    [Fact]
    public async Task A_fresh_install_with_both_migrations_creates_the_keys_once()
    {
        // An app's alpha.2 migration (AddLeveeSchema, now with alpha.3's objects) and its alpha.3 one (UpgradeLeveeSchema), on an empty database.
        await postgres.ExecuteAsync($"""
            create schema fresh_keys;
            {LeveeSchema.Create("fresh_keys")}
            {LeveeSchema.Upgrade("fresh_keys")}
            """);

        Assert.Equal(1, await postgres.CountAsync("select count(*) from pg_policy where polrelid = 'fresh_keys.levee_idempotency'::regclass"));
    }

    [Fact]
    public async Task A_keyed_write_whose_result_carries_a_secret_commits_and_is_never_shown_again()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        var issued = await dispatcher.SendAsync(new IssueKey(tenant), ada, "retry-1", Ct);
        var again = await dispatcher.SendAsync(new IssueKey(tenant), ada, "retry-1", Ct);

        Assert.True(issued.IsSuccess, issued.Error?.Message);
        Assert.Equal(LeveeErrors.IdempotencyReplayed, again.Error!.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_idempotency where scope = $1 and result is not null", tenant));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'probe.issue_key'", tenant));
    }

    [Fact]
    public async Task A_kept_result_that_may_not_be_replayed_is_answered_without_it()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new SayNul(tenant), ada, "retry-1", Ct)).IsSuccess);
        var hash = await postgres.TextAsync("select encode(input_hash, 'hex') from levee_idempotency where scope = $1", tenant);
        await using var app = NpgsqlDataSource.Create(postgres.App);

        // As the runtime role, in a transaction of the scope's own, rolled back: what the unit of work does.
        async Task<string> Claim(string scope, bool replayable)
        {
            await using var connection = await app.OpenConnectionAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using (var scoped = new NpgsqlCommand("select set_config('levee.scope', $1, true)", connection, tx) { Parameters = { new() { Value = scope } } })
            {
                await scoped.ExecuteScalarAsync(Ct);
            }
            await using var claim = new NpgsqlCommand("select levee_idempotency_claim($1, 'probe.say_nul', 'retry-1', decode($2, 'hex'), $3)::text", connection, tx)
            {
                Parameters = { new() { Value = ada.Subject }, new() { Value = hash }, new() { Value = replayable } },
            };
            return (string)(await claim.ExecuteScalarAsync(Ct))!;
        }

        Assert.Contains("\"kept\"", await Claim(tenant, replayable: true), StringComparison.Ordinal);
        Assert.Equal("""{"state": "replayed"}""", await Claim(tenant, replayable: false));
        // The same subject and key in another scope is another key.
        Assert.Equal("""{"state": "claimed"}""", await Claim($"t{Guid.CreateVersion7():N}", replayable: true));
    }

    [Fact]
    public async Task A_result_the_wire_writes_is_kept_as_it_was_written()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        // jsonb refuses \u0000; the wire writes it.
        var first = await dispatcher.SendAsync(new SayNul(tenant), ada, "retry-1", Ct);
        var again = await dispatcher.SendAsync(new SayNul(tenant), ada, "retry-1", Ct);

        Assert.Equal("a\u0000b", first.Value);
        Assert.Equal(first.Value, again.Value);
    }

    [Theory]
    [InlineData(800, 0)]
    [InlineData(0, 800)]
    public async Task A_keys_lifetime_counts_from_its_commit_not_its_start(int handler, int save)
    {
        using var host = Build(slowSave: TimeSpan.FromMilliseconds(save));
        host.Services.GetRequiredService<LeveeOptions>().IdempotencyKeyLifetime = TimeSpan.FromMilliseconds(500);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        // Slow before its handler returns, or after: either way the key holds from its commit.
        Assert.True((await dispatcher.SendAsync(new SlowIssue(tenant, TimeSpan.FromMilliseconds(handler)), ada, "retry-1", Ct)).IsSuccess);
        var again = await dispatcher.SendAsync(new SlowIssue(tenant, TimeSpan.FromMilliseconds(handler)), ada, "retry-1", Ct);

        Assert.True(again.IsSuccess);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'probe.slow_issue'", tenant));
    }

    /// <summary>A save that takes its time: the last writes before the commit, after the handler has returned.</summary>
    private sealed class SlowSave(TimeSpan takes) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(takes, cancellationToken);
            return result;
        }
    }

    [Fact]
    public async Task An_installation_from_before_keys_gets_them_from_its_owner()
    {
        await postgres.ExecuteAsync($"""
            create role legacy_app login password 'legacy' nosuperuser nobypassrls;
            create schema legacy_keys;
            {LeveeSchema.Create("legacy_keys")}
            drop function legacy_keys.levee_idempotency_claim(text, text, text, bytea, boolean);
            drop function legacy_keys.levee_idempotency_complete(text, text, text, text, interval);
            drop table legacy_keys.levee_idempotency;
            {LeveeSchema.Grants("legacy_app", "legacy_keys")}
            """);

        await postgres.ExecuteAsync(LeveeSchema.Upgrade("legacy_keys"));

        Assert.Equal("True", await postgres.TextAsync(
            "select has_function_privilege('legacy_app', 'legacy_keys.levee_idempotency_claim(text, text, text, bytea, boolean)', 'execute')"));
        Assert.Equal("False", await postgres.TextAsync("select has_table_privilege('legacy_app', 'legacy_keys.levee_idempotency', 'select')"));
    }
}

public sealed record IssuedKey([property: Secret] string Token);

[Operation("probe.issue_key", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record IssueKey(string Tenant) : IOperation<IssuedKey>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class IssueKeyHandler : IOperationHandler<IssueKey, IssuedKey>
{
    public Task<Result<IssuedKey>> HandleAsync(IssueKey operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<IssuedKey>>(new IssuedKey($"key-{context.NewId():N}"));
}

/// <summary>A write that takes its time before it commits.</summary>
[Operation("probe.slow_issue", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record SlowIssue(string Tenant, TimeSpan Takes) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class SlowIssueHandler : IOperationHandler<SlowIssue, int>
{
    public async Task<Result<int>> HandleAsync(SlowIssue operation, OperationContext context, CancellationToken ct)
    {
        await Task.Delay(operation.Takes, ct);
        return 42;
    }
}

[Operation("probe.say_nul", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SayNul(string Tenant) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class SayNulHandler : IOperationHandler<SayNul, string>
{
    public Task<Result<string>> HandleAsync(SayNul operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>("a\u0000b");
}

public enum NoteRead
{
    Tracked,
    Untracked,

    /// <summary>Projected and attached by hand, so the root is never materialized: only the tracker holds its version.</summary>
    Attached,

    /// <summary>Attached, then the tracker cleared, which raises no event: the root leaves without a word.</summary>
    AttachedThenCleared,

    /// <summary>Attached, then detached by its entry.</summary>
    AttachedThenDetached,
}

/// <summary>Reads the note an edit names, as an admission deciding by its state would.</summary>
internal sealed class ReadsTheNoteItEdits(SampleDbContext db, NoteRead read) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        var id = operation switch
        {
            EditNote edit => edit.Id,
            TouchNote touch => touch.Id,
            _ => (Guid?)null,
        };
        if (id is null)
        {
            return null;
        }
        if (read is NoteRead.Attached or NoteRead.AttachedThenCleared or NoteRead.AttachedThenDetached)
        {
            await NoteAttaching.AttachAsync(db, id.Value, read, ct);
            return null;
        }
        var notes = read == NoteRead.Untracked ? db.Set<Sample.Domain.Note>().AsNoTracking() : db.Set<Sample.Domain.Note>();
        _ = await notes.SingleOrDefaultAsync(n => n.Id == id, ct);
        return null;
    }
}

internal static class NoteAttaching
{
    /// <summary>The note rebuilt from a projection and attached at its own version, so it's never materialized.</summary>
    public static async Task AttachAsync(SampleDbContext db, Guid id, NoteRead then, CancellationToken ct)
    {
        var row = await db.Set<Sample.Domain.Note>().Where(n => n.Id == id)
            .Select(n => new { n.Id, n.Tenant, n.Text, n.CreatedAt, n.Version }).SingleAsync(ct);
        var note = Sample.Domain.Note.Create(row.Id, row.Tenant, row.Text, row.CreatedAt);
        var entry = db.Attach(note);
        entry.Property(n => n.Version).OriginalValue = row.Version;
        entry.Property(n => n.Version).CurrentValue = row.Version;
        if (then == NoteRead.AttachedThenCleared)
        {
            db.ChangeTracker.Clear();
        }
        else if (then == NoteRead.AttachedThenDetached)
        {
            entry.State = EntityState.Detached;
        }
    }
}

/// <summary>Held to the version its caller saw, and attaches the note rebuilt from a projection, writing nothing.</summary>
[Operation("probe.attach_note", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AttachNote(Guid Id, string Tenant, uint Version, NoteRead Then) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Id;
}

internal sealed class AttachNoteHandler(SampleDbContext db) : IOperationHandler<AttachNote, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AttachNote operation, OperationContext context, CancellationToken ct)
    {
        await NoteAttaching.AttachAsync(db, operation.Id, operation.Then, ct);
        return Unit.Value;
    }
}

/// <summary>Held to the note's version its caller saw, and acts on it (a vendor's call, say) without writing it.</summary>
[Operation("probe.touch_note", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record TouchNote(Guid Id, string Tenant, uint Version) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Id;
}

internal sealed class TouchNoteHandler : IOperationHandler<TouchNote, Unit>
{
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> Acted = new();

    public Task<Result<Unit>> HandleAsync(TouchNote operation, OperationContext context, CancellationToken ct)
    {
        Acted[operation.Id] = true;
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}
