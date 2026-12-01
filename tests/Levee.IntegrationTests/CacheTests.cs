using System.Collections.Concurrent;
using Levee.Caching;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Application;
using Sample.Contracts;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>How many notes the tenant's scope reads, which row-level security decides.</summary>
internal sealed record NoteCountOf : ICacheKey<int>;

[Operation("probe.cached_note_count", "member")]
public sealed record CachedNoteCount(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.counted_note_add", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record CountedNoteAdd(string Tenant, string Text) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A note's text, as a read projects it.</summary>
internal sealed record NoteTextOf(Guid Id) : ICacheKey<string>;

/// <summary>
/// A read that changes the note it loaded and caches what it changed it to: the projection of a write its contract doesn't
/// declare, which Postgres refuses as the read commits. <c>Tamper</c> off, it reads the note as it is.
/// </summary>
[Operation("probe.cached_note_text", "member")]
public sealed record CachedNoteText(string Tenant, Guid Id, bool Tamper) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class CachedNoteTextHandler(INotes notes, ICache cache) : IOperationHandler<CachedNoteText, string>
{
    public async Task<Result<string>> HandleAsync(CachedNoteText operation, OperationContext context, CancellationToken ct)
    {
        var note = (await notes.FindAsync(operation.Id, ct))!;
        if (operation.Tamper)
        {
            note.Edit(NoteText.From("tampered").Value);
        }
        return await cache.GetOrCreateAsync(new NoteTextOf(operation.Id), _ => Task.FromResult(note.Text.Value), ct);
    }
}

/// <summary>Every count read from the database, by tenant: what a cached read saves.</summary>
internal static class NoteCounts
{
    public static ConcurrentDictionary<string, int> Read { get; } = new();
}

internal sealed class CachedNoteCountHandler(INotes notes, ICache cache) : IOperationHandler<CachedNoteCount, int>
{
    public async Task<Result<int>> HandleAsync(CachedNoteCount operation, OperationContext context, CancellationToken ct) =>
        await cache.GetOrCreateAsync(new NoteCountOf(), async c =>
        {
            NoteCounts.Read.AddOrUpdate(operation.Tenant, 1, (_, n) => n + 1);
            return (await notes.ListAsync(c)).Count;
        }, ct);
}

internal sealed class CountedNoteAddHandler(INotes notes, ICache cache) : IOperationHandler<CountedNoteAdd, Unit>
{
    public Task<Result<Unit>> HandleAsync(CountedNoteAdd operation, OperationContext context, CancellationToken ct)
    {
        notes.Add(Note.Create(context.NewId(), operation.Tenant, NoteText.From(operation.Text).Value, context.Now));
        cache.Invalidate(new NoteCountOf());
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>
/// ICache over Postgres as production has it, the app connected as a role row-level security holds: what a tenant's read
/// kept is its own, and a write's invalidation lands as the store confirms its commit, never when COMMIT is refused.
/// </summary>
public sealed class CacheTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        var services = builder.Services;
        services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddLeveeOperations(builder.Configuration);
        services.AddLeveePostgres<SampleDbContext>();
        services.AddLeveeCaching();
        services.AddLeveeOxbow(postgres.JobsSource).AddLeveeJobs();
        services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    [Fact]
    public async Task What_one_tenants_read_kept_is_never_another_tenants()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var (globex, hank) = NewTenant();
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "one"), ada, Ct);
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "two"), ada, Ct);

        var acmes = await dispatcher.SendAsync(new CachedNoteCount(acme), ada, Ct);
        var globexes = await dispatcher.SendAsync(new CachedNoteCount(globex), hank, Ct);
        var again = await dispatcher.SendAsync(new CachedNoteCount(acme), ada, Ct);

        Assert.Equal((2, 0, 2), (acmes.Value, globexes.Value, again.Value));
        Assert.Equal((1, 1), (NoteCounts.Read[acme], NoteCounts.Read[globex]));
    }

    [Fact]
    public async Task A_read_that_changed_what_it_loaded_keeps_nothing_once_Postgres_refuses_its_COMMIT()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "as written"), ada, Ct)).Value;

        var refused = await dispatcher.SendAsync(new CachedNoteText(acme, note.Id, Tamper: true), ada, Ct);
        var read = await dispatcher.SendAsync(new CachedNoteText(acme, note.Id, Tamper: false), ada, Ct);

        Assert.Equal(LeveeErrors.UndeclaredWrite, refused.Error!.Code);
        Assert.Equal("as written", read.Value);
    }

    [Fact]
    public async Task A_writes_invalidation_lands_as_it_commits_and_not_when_COMMIT_is_refused()
    {
        await postgres.ExecuteAsync("""
            create or replace function cache_refused_at_commit() returns trigger language plpgsql as $$
            begin
              if new.text = 'refuse the commit' then raise exception 'refused at commit'; end if;
              return null;
            end $$;
            drop trigger if exists cache_refused_at_commit on notes;
            create constraint trigger cache_refused_at_commit after insert on notes deferrable initially deferred
              for each row execute function cache_refused_at_commit();
            """);
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        Assert.Equal(0, (await dispatcher.SendAsync(new CachedNoteCount(acme), ada, Ct)).Value);

        var refused = await dispatcher.SendAsync(new CountedNoteAdd(acme, "refuse the commit"), ada, Ct);
        Assert.False(refused.IsSuccess);
        Assert.Equal(0, (await dispatcher.SendAsync(new CachedNoteCount(acme), ada, Ct)).Value);
        Assert.Equal(1, NoteCounts.Read[acme]);

        Assert.True((await dispatcher.SendAsync(new CountedNoteAdd(acme, "kept"), ada, Ct)).IsSuccess);
        Assert.Equal(1, (await dispatcher.SendAsync(new CachedNoteCount(acme), ada, Ct)).Value);
        Assert.Equal(2, NoteCounts.Read[acme]);
    }
}
