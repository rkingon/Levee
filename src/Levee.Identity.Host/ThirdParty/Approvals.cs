using Microsoft.Extensions.DependencyInjection;

namespace Levee.Identity;

/// <summary>
/// A person's approval of a destructive call, as Levee.Identity keeps it: the call recorded for the staff member whose caller
/// asked for it (they, through a session of theirs, or a client they connected), approved by them on the provider's Approvals
/// page, and spent once by the very call (its operation, scope and whole input, and the client and connection that asked) in
/// that call's own transaction. Anyone the Approvals page doesn't serve as staff (<see cref="StaffServed"/>) is kept none, and
/// answered no receipt: no one approves it. A client staff connected whose connection no longer holds is kept none either, and
/// answered as its revoked credential is.
/// </summary>
internal sealed class StaffApprovals(IServiceProvider services, StaffApprovalUnit unit, StaffServed served, TimeProvider time) : IApprovals
{
    public async Task<ApprovalSpend> ConsumeAsync(ApprovalAsked asked, CancellationToken ct)
    {
        if (Call(asked, Guid.Empty) is not { } call || services.GetService<IStaffApprovals>() is not { } approvals)
        {
            return ApprovalSpend.Unapproved;
        }
        // A client staff connected spends one only while the connection it was asked through holds, however it's sent: its consent
        // and its grant held until the call's write commits, as a credential's receipt is redeemed. One that no longer holds is
        // answered as its revoked credential is, and nothing is kept for anyone to approve.
        var connection = StaffDelegation.Of(asked.Principal);
        var standing = connection is null ? null : services.GetService<IStaffStanding>();
        if (connection is not null && (standing is null || !await standing.HoldsAsync(asked.Principal.Subject, connection, ct)))
        {
            return ApprovalSpend.CallerEnded;
        }
        return await approvals.SpendAsync(call, ct) ? ApprovalSpend.Spent : ApprovalSpend.Unapproved;
    }

    public bool Stands(ApprovalAsked asked) =>
        StaffDelegation.Of(asked.Principal) is not { } connection
        || services.GetService<IStaffStanding>() is { } standing && standing.Still(asked.Principal.Subject, connection);

    public async Task<ApprovalPending> PendingAsync(ApprovalAsked asked, CancellationToken ct)
    {
        if (Call(asked, Guid.CreateVersion7(time.GetUtcNow())) is not { } call || services.GetService<IStaffApprovals>() is null || !served.Kept)
        {
            return new ApprovalPending.NoApprover();
        }
        // Kept in a unit of Levee's own: from inside a call, its waits are bounded, since what they wait on may be waiting on that call.
        var bounded = asked.SentBy is not null;
        // Through a connection: kept under its holds, or nothing kept for a connection no one can call through again.
        if (StaffDelegation.Of(asked.Principal) is { } connection)
        {
            return await unit.KeepAsync(call, connection, bounded, ct) is { } kept ? new ApprovalPending.Kept(kept.ToString("N")) : new ApprovalPending.CallerEnded();
        }
        return await served.ServesAsync(call.Subject, ct, bounded) && await unit.AskAsync(call, bounded, ct) is { } receipt
            ? new ApprovalPending.Kept(receipt.ToString("N"))
            : new ApprovalPending.NoApprover();
    }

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

/// <summary>
/// Levee's staff unit's approvals: each asked for, listed and approved in a platform unit of its own as the system subject that
/// matches staff. A call is kept with what its caller stands on held to the unit's commit (<see cref="StaffStanding"/>).
/// </summary>
internal sealed class StaffApprovalUnit(Dispatcher dispatcher)
{
    private static readonly SystemPrincipal Matcher = new(StaffText.Matcher);

    /// <summary>
    /// A session's call kept while one live grant of its staff member's is held; null where none is live. Its waits bounded
    /// where <paramref name="bounded"/>.
    /// </summary>
    public async Task<Guid?> AskAsync(StaffApproval asked, bool bounded, CancellationToken ct)
    {
        try
        {
            return await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Matcher, "an approval's asking", async (unit, token) =>
            {
                await BoundAsync(unit, bounded, token);
                var approvals = unit.GetRequiredService<IStaffApprovals>();
                return await approvals.HeldAsync(asked.Subject, token) ? await approvals.AskAsync(asked, token) : throw new NotKept();
            }, ct);
        }
        catch (NotKept)
        {
            return null;
        }
    }

    /// <summary>
    /// A connection's call kept while it and its grant are held, before its deadline once it's kept; null, nothing kept, where it
    /// no longer holds. Its waits bounded where <paramref name="bounded"/>.
    /// </summary>
    public async Task<Guid?> KeepAsync(StaffApproval asked, StaffConsent connection, bool bounded, CancellationToken ct)
    {
        try
        {
            return await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Matcher, "an approval's asking", async (unit, token) =>
            {
                await BoundAsync(unit, bounded, token);
                var standing = unit.GetRequiredService<StaffStanding>();
                return await standing.HoldsAsync(asked.Subject, connection, token)
                    && await unit.GetRequiredService<IStaffApprovals>().AskAsync(asked, token) is { } kept && standing.Still(asked.Subject, connection)
                    ? kept : throw new NotKept();
            }, ct);
        }
        catch (NotKept)
        {
            return null;
        }
    }

    public Task<IReadOnlyList<StaffApproval>> PendingAsync(string subject, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true), Matcher, "approvals waiting",
            (unit, token) => unit.GetRequiredService<IStaffApprovals>().PendingAsync(subject, token), ct);

    public Task<bool> ApproveAsync(Guid id, string subject, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Matcher, "an approval",
            (unit, token) => unit.GetRequiredService<IStaffApprovals>().ApproveAsync(id, subject, token), ct);

    private static Task BoundAsync(IServiceProvider unit, bool bounded, CancellationToken ct) =>
        bounded ? StaffLocks.BoundAsync(unit.GetRequiredService<IAmbientTransaction>(), ct) : Task.CompletedTask;

    // Thrown out of the unit so it rolls back: nothing kept.
    private sealed class NotKept() : Exception("Nothing kept.");
}
