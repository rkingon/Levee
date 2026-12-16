using Levee.EntityFrameworkCore;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;

namespace Levee.Modules.Tests;

/// <summary>A tenant's line, kept in the tally's notes under Levee's isolation, as the app's write would keep one.</summary>
[Operation("tally.note", "member", Summary = "Notes a line in the caller's tenant.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record NoteTally(Guid Id, string Tenant, string Body) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A tenant's line, noted later: a job enqueued with this write, as the caller, for whichever process works the queue.</summary>
[Operation("tally.note_later", "member", Summary = "Queues a line to note in the caller's tenant.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record NoteTallyLater(Guid Id, string Tenant, string Body) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>The tenant's tally, read through the function the tally grants the runtime role.</summary>
[Operation("tally.count", "member", Summary = "How many lines the caller's tenant noted.")]
public sealed record CountTally(string Tenant) : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>What a tally's line tracks: an event of the app's own, kept in the audit whether or not the app drains.</summary>
[ProductEvent]
public sealed record TallyNoted(string Body);

internal sealed class NoteTallyHandler(TallyDb db) : IOperationHandler<NoteTally, Unit>
{
    public async Task<Result<Unit>> HandleAsync(NoteTally operation, OperationContext context, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"insert into levee_tally_note (id, partition, body) values ({operation.Id}, {operation.Tenant}, {operation.Body})", ct);
        context.Track(new TallyNoted(operation.Body));
        return Unit.Value;
    }
}

internal sealed class NoteTallyLaterHandler(IJobs jobs) : IOperationHandler<NoteTallyLater, Unit>
{
    public async Task<Result<Unit>> HandleAsync(NoteTallyLater operation, OperationContext context, CancellationToken ct) =>
        await jobs.EnqueueAsync(new NoteTally(operation.Id, operation.Tenant, operation.Body), null, ct) is { IsSuccess: false, Error: { } refused }
            ? refused
            : Unit.Value;
}

internal sealed class CountTallyHandler(TallyDb db) : IOperationHandler<CountTally, long>
{
    public async Task<Result<long>> HandleAsync(CountTally operation, OperationContext context, CancellationToken ct) =>
        await db.Database.SqlQuery<long>($"select levee_tally_count() as \"Value\"").SingleAsync(ct);
}

/// <summary>The app's context: it maps nothing of the tally's, whose tables are its own schema's.</summary>
public sealed class TallyDb(DbContextOptions<TallyDb> options) : DbContext(options);

public sealed record Member(string Subject, string Tenant) : Principal(Subject);

/// <summary>A job runs as the member who enqueued it, found as the tests that enqueue name members: <c>ada@&lt;tenant&gt;</c>.</summary>
internal sealed class RestoreMembers : IJobPrincipals
{
    public ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct) =>
        ValueTask.FromResult<Principal>(new Member(job.Subject, job.Subject[(job.Subject.IndexOf('@', StringComparison.Ordinal) + 1)..]));
}

[Refuses("access.tenant")]
internal sealed class TenantAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(
        request.Principal is Member m && request.Scope.Key == m.Tenant ? null : Error.Forbidden("access.tenant", "Not your tenant."));
}
