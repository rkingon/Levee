using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Levee.LoadTests;

/// <summary>A tenant's member, as the load sends each operation: scoped, so a job it enqueues carries its tenant.</summary>
public sealed record LoadMember(string Subject, string Tenant) : Principal(Subject), IScopedPrincipal
{
    public string ScopeKey => Tenant;

    public static LoadMember Of(string tenant) => new($"load-{tenant}", tenant);
}

/// <summary>A caller is let into its own scope; sign-in's own sends, into what sign-in asks.</summary>
[Refuses("load.tenant")]
internal sealed class LoadAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult((request.Operation.Access, request.Principal) switch
    {
        ("sign-in", SystemPrincipal { Subject: IdentitySender.Subject }) => null,
        (_, IScopedPrincipal scoped) when request.Scope.Key == scoped.ScopeKey => null,
        _ => Error.Forbidden("load.tenant", "Not this tenant."),
    });
}

/// <summary>
/// A job's caller made again: a member of the load's, in the tenant it enqueued in; the system as itself. Anything else
/// throws, so a job that lost its tenant fails the sentinel instead of running as no one.
/// </summary>
internal sealed class LoadRestore : IJobPrincipals
{
    public ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct) => job switch
    {
        { System: true } => ValueTask.FromResult<Principal>(job),
        { Subject: var subject, Scope: { Length: > 0 } scope } when subject.StartsWith("load-", StringComparison.Ordinal) => ValueTask.FromResult<Principal>(new LoadMember(subject, scope)),
        _ => throw new InvalidOperationException($"A job enqueued by {job.Subject} in scope '{job.Scope}' isn't one the load sent."),
    };
}

/// <summary>
/// Which server backend, and as whom, the dispatcher's read of the notes ran on: asked on the command's own connection and
/// transaction, so the isolation proof sees the transaction that returned the rows, not a probe beside it.
/// </summary>
internal sealed class BackendProbe : DbCommandInterceptor
{
    public (int Pid, string User)? Last { get; private set; }

    public void Reset() => Last = null;

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains("notes", StringComparison.Ordinal) && command.Connection is { } connection)
        {
            await using var probe = connection.CreateCommand();
            probe.Transaction = command.Transaction;
            probe.CommandText = "select pg_backend_pid(), current_user::text";
            await using var read = await probe.ExecuteReaderAsync(cancellationToken);
            await read.ReadAsync(cancellationToken);
            Last = (read.GetInt32(0), read.GetString(1));
        }
        return result;
    }
}

/// <summary>Each address's last sign-in code, as the code's send delivered it: what a person reads from their mail.</summary>
internal static class SentCodes
{
    public static readonly ConcurrentDictionary<string, string> Last = new(StringComparer.OrdinalIgnoreCase);
}

[Operation("load.send_sign_in_code", "sign-in", Summary = "Delivers a sign-in code to the load's outbox.", Internal = true, Unscoped = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SendLoadCode(string To, [property: Secret] string Code) : IOperation<Unit>;

internal sealed class SendLoadCodeHandler : IOperationHandler<SendLoadCode, Unit>
{
    public Task<Result<Unit>> HandleAsync(SendLoadCode operation, OperationContext context, CancellationToken ct)
    {
        SentCodes.Last[operation.To] = operation.Code;
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

[Operation("load.keep_guest_work", "sign-in", Summary = "Makes the member a guest became its partition's owner.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record KeepLoadGuestWork(string Partition, string Member) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

internal sealed class KeepLoadGuestWorkHandler(IMemberships memberships) : IOperationHandler<KeepLoadGuestWork, Unit>
{
    public async Task<Result<Unit>> HandleAsync(KeepLoadGuestWork operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Member, ["owner"], ct);
        return Unit.Value;
    }
}

[SignedIn(Caller.Person)]
internal sealed record LoadPerson(string Subject) : Principal(Subject), IMemberPrincipal;

[SignedIn(Caller.Guest)]
internal sealed record LoadGuest(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;

[SignedIn(Caller.Client)]
internal sealed record LoadClient(string Subject, string ScopeKey, IReadOnlySet<string> Access) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal;
