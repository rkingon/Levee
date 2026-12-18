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
        // Through a connection: kept under its holds, or nothing kept for a connection no one can call through again.
        if (StaffDelegation.Of(asked.Principal) is { } connection)
        {
            return await unit.KeepAsync(call, connection, asked.SentBy, ct) is { } kept
                ? new ApprovalPending.Kept(kept.ToString("N")) : new ApprovalPending.CallerEnded();
        }
        // Sent from inside a call, matched as it signed in, never anew: matching may wait on a grant its sender holds.
        return (asked.SentBy is not null || await served.ServesAsync(call.Subject, ct)) && await unit.AskAsync(call, nowait: asked.SentBy is not null, ct) is { } receipt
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
/// matches staff. A call is kept with what its caller stands on held to the unit's commit (<see cref="StaffStanding"/>), the
/// unit opened first, as a call's is.
/// </summary>
internal sealed class StaffApprovalUnit(Dispatcher dispatcher)
{
    private static readonly SystemPrincipal Matcher = new(StaffText.Matcher);

    /// <summary>
    /// A session's call kept while one live grant of its staff member's is held; null where none is live. Taken without waiting
    /// on a lock where <paramref name="nowait"/> (asked from a call another sent).
    /// </summary>
    public async Task<Guid?> AskAsync(StaffApproval asked, bool nowait, CancellationToken ct)
    {
        try
        {
            return await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Matcher, "an approval's asking", (unit, token) => Locked(unit, nowait, async () =>
            {
                var approvals = unit.GetRequiredService<IStaffApprovals>();
                return await approvals.HeldAsync(asked.Subject, token) ? await approvals.AskAsync(asked, token) : throw new NotKept();
            }, token), ct);
        }
        catch (NotKept)
        {
            return null;
        }
    }

    /// <summary>
    /// A connection's call kept while its consent and grant are held, before its deadline once both are held and it's kept, for
    /// the call <paramref name="sender"/> sent (null for none; otherwise its grant and key taken without waiting); null, nothing
    /// kept, where it no longer holds.
    /// </summary>
    public async Task<Guid?> KeepAsync(StaffApproval asked, StaffConsent connection, OperationContext? sender, CancellationToken ct)
    {
        try
        {
            return await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Matcher, "an approval's asking", async (unit, token) =>
            {
                var standing = unit.GetRequiredService<StaffStanding>();
                return await standing.ConsentHeldAsync(asked.Subject, connection, sender, token)
                    && await Locked(unit, sender is not null, () => unit.GetRequiredService<IStaffApprovals>().AskAsync(asked, token), token) is { } kept
                    && standing.Still(asked.Subject, connection)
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

    private static Task<T> Locked<T>(IServiceProvider unit, bool nowait, Func<Task<T>> run, CancellationToken ct) =>
        nowait ? StaffLocks.NoWaitAsync(unit.GetRequiredService<IAmbientTransaction>(), run, ct) : run();

    // Thrown out of the unit so it rolls back: nothing kept.
    private sealed class NotKept() : Exception("Nothing kept.");
}
