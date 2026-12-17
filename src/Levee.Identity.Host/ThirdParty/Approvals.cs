using Microsoft.Extensions.DependencyInjection;

namespace Levee.Identity;

/// <summary>
/// A person's approval of a destructive call, as Levee.Identity keeps it: the call recorded for the staff member whose caller
/// asked for it (they, through a session of theirs, or a client they connected), approved by them on the provider's Approvals
/// page, and spent once by the very call (its operation, scope and whole input, and the client and connection that asked) in
/// that call's own transaction. Anyone the Approvals page doesn't serve as staff (<see cref="StaffServed"/>) is kept none, and
/// answered no receipt: no one approves it.
/// </summary>
internal sealed class StaffApprovals(IServiceProvider services, StaffApprovalUnit unit, StaffServed served, TimeProvider time) : IApprovals
{
    public async Task<bool> ConsumeAsync(ApprovalAsked asked, CancellationToken ct)
    {
        if (Call(asked, Guid.Empty) is not { } call || services.GetService<IStaffApprovals>() is not { } approvals)
        {
            return false;
        }
        // A client staff connected spends one only while the connection it was asked through holds, however it's sent, its consent
        // held valid until the call's write commits; its grant is read and held by the spend itself, on the call's own connection,
        // so this asks the identity provider's store alone.
        if (StaffDelegation.Of(asked.Principal) is { } connection
            && (services.GetService<StaffStanding>() is not { } standing || services.GetService<ConsentHolds>() is not { } holds
                || !await holds.HoldAsync(connection.Consent, ct) || !await standing.HoldsAsync(asked.Principal.Subject, connection, grant: false, issued: null, ct)))
        {
            return false;
        }
        return await approvals.SpendAsync(call, ct);
    }

    public async Task<string?> PendingAsync(ApprovalAsked asked, CancellationToken ct) =>
        Call(asked, Guid.CreateVersion7(time.GetUtcNow())) is { } call && services.GetService<IStaffApprovals>() is not null
        && await served.ServesAsync(call.Subject, ct)
            ? (await unit.AskAsync(call, ct)).ToString("N")
            : null;

    // The call as an approval binds it: which staff member asked, through which connection, where, and what. Anyone else's
    // call is no staff member's to approve.
    private static StaffApproval? Call(ApprovalAsked asked, Guid id)
    {
        if (!StaffCallers.Are(asked.Principal))
        {
            return null;
        }
        var connection = StaffDelegation.Of(asked.Principal);
        return new StaffApproval(id, asked.Principal.Subject, connection?.Client, connection?.Consent, connection?.Grant, asked.Operation.Name,
            Scope(asked.Scope), asked.Hash, asked.Input, default);
    }

    // Where it runs, by kind: one partition's key, a parent's, no one's, or the platform's.
    private static string Scope(WorkScope scope) =>
        scope.Key is { } key ? "scope:" + key : scope.Parent is { } parent ? "parent:" + parent : scope.Unscoped ? "unscoped" : "platform";
}

/// <summary>Levee's staff unit's approvals: each asked for, listed and approved in a platform unit of its own as the system subject that matches staff.</summary>
internal sealed class StaffApprovalUnit(Dispatcher dispatcher)
{
    private static readonly SystemPrincipal Matcher = new(StaffText.Matcher);

    public Task<Guid> AskAsync(StaffApproval asked, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Matcher, "an approval's asking",
            (unit, token) => unit.GetRequiredService<IStaffApprovals>().AskAsync(asked, token), ct);

    public Task<IReadOnlyList<StaffApproval>> PendingAsync(string subject, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true), Matcher, "approvals waiting",
            (unit, token) => unit.GetRequiredService<IStaffApprovals>().PendingAsync(subject, token), ct);

    public Task<bool> ApproveAsync(Guid id, string subject, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Matcher, "an approval",
            (unit, token) => unit.GetRequiredService<IStaffApprovals>().ApproveAsync(id, subject, token), ct);
}
