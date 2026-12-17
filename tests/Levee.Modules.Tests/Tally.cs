using Levee.Fixtures.Tally;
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

/// <summary>The app's own write sending the tally's destructive operation from inside it: approved as its own call, or refused with it.</summary>
[Operation("tally.forget_from", "member", Summary = "Forgets a line from inside a write of the app's.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ForgetFrom(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>The app's own write enqueueing the tally's destructive operation as a job: refused, since no one approves a job.</summary>
[Operation("tally.forget_later", "member", Summary = "Queues forgetting a line.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ForgetLater(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ForgetFromHandler(Dispatcher dispatcher) : IOperationHandler<ForgetFrom, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ForgetFrom operation, OperationContext context, CancellationToken ct) =>
        await dispatcher.SendAsync(new ForgetTally(operation.Id, operation.Tenant), context.Principal, ct) is { IsSuccess: false, Error: { } refused } ? refused : Unit.Value;
}

internal sealed class ForgetLaterHandler(IJobs jobs) : IOperationHandler<ForgetLater, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ForgetLater operation, OperationContext context, CancellationToken ct) =>
        await jobs.EnqueueAsync(new ForgetTally(operation.Id, operation.Tenant), null, ct) is { IsSuccess: false, Error: { } refused } ? refused : Unit.Value;
}

/// <summary>The platform's staff, as the Host's sign-in mapping makes them.</summary>
[SignedIn(Caller.Staff)]
public sealed record Staff(string Subject) : Principal(Subject)
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

/// <summary>A third-party client staff connected: staff, held to the words they selected, while bound to its connection.</summary>
[SignedIn(Caller.StaffDelegate)]
public sealed record StaffConnection(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

/// <summary>The platform's own client, holding the tally's words: a machine, never staff.</summary>
[SignedIn(Caller.Platform)]
public sealed record PlatformClient(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal;

/// <summary>A caller that says it's an operator, made by no sign-in: what it says of itself is no evidence.</summary>
public sealed record SaysOperator(string Subject) : Principal(Subject)
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

/// <summary>
/// The app's policy over the tally's operations: what it refuses everyone (a vetoed tenant), then what a module grants, then a
/// member's own tenant. It answers nothing of listing.
/// </summary>
[Refuses("access.vetoed", "access.tenant")]
internal sealed class StaffAccess : IAccessPolicy
{
    public const string Vetoed = "vetoed";

    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(request switch
    {
        { Scope.Key: Vetoed } => Error.Forbidden("access.vetoed", "This tenant is closed to everyone."),
        _ when request.ModuleGranted => null,
        { Principal: Member m } when request.Scope.Key == m.Tenant => null,
        { Principal: SystemPrincipal or PlatformClient } => null,
        _ => Error.Forbidden("access.tenant", "Not your tenant."),
    });
}
